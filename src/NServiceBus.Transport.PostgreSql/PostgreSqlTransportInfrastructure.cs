namespace NServiceBus.Transport.PostgreSql;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Transactions;
using Logging;
using Sql.Shared;

class PostgreSqlTransportInfrastructure(
    PostgreSqlTransport transport,
    HostSettings hostSettings,
    ReceiveSettings[] receiveSettings,
    string[] sendingAddresses)
    : TransportInfrastructure
{
    //The limit is 55=63-max(8,8). 63 is the built-in PostgreSQL limit and we also need to reserve space for:
    //  - "_Seq_seq" suffix (8 bytes) used in the auto-created sequence for the main queue table
    //  - ".delayed" suffix (8 bytes) that is used in the delayed messages table
    const int TableQueueNameLimit = 55;
    readonly PostgreSqlConstants sqlConstants = new();

    DueDelayedMessageProcessor dueDelayedMessageProcessor;
    TransportMeter transportMeter;
    QueueAddressTranslator addressTranslator;
    TableBasedQueueCache tableBasedQueueCache;
    ISubscriptionStore subscriptionStore;
    Dictionary<string, object> diagnostics = [];
    IDelayedMessageStore delayedMessageStore = new SendOnlyDelayedMessageStore();
    PostgreSqlDbConnectionFactory connectionFactory;

    static ILog Logger = LogManager.GetLogger<PostgreSqlTransportInfrastructure>();
    readonly PostgreSqlExceptionClassifier exceptionClassifier = new();

    public override async Task Shutdown(CancellationToken cancellationToken = default)
    {
        try
        {
            await Task.WhenAll(Receivers.Values.Select(pump => pump.StopReceive(cancellationToken)))
                .ConfigureAwait(false);

            if (dueDelayedMessageProcessor != null)
            {
                await dueDelayedMessageProcessor.Stop(cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            (subscriptionStore as IDisposable)?.Dispose();
            transportMeter?.Dispose();
        }
    }

    public override string ToTransportAddress(Transport.QueueAddress address)
    {
        if (addressTranslator == null)
        {
            throw new Exception("Initialize must be called before using ToTransportAddress");
        }

        var tableQueueAddress = addressTranslator.Generate(address);

        return addressTranslator.GetCanonicalForm(tableQueueAddress).Address;
    }

    public async Task Initialize(CancellationToken cancellationToken = new())
    {
        var initialized = false;
        try
        {
            await InitializeCore(cancellationToken).ConfigureAwait(false);
            initialized = true;
        }
        finally
        {
            // The caller never receives an infrastructure that failed to initialize, so Shutdown cannot dispose the meter
            if (!initialized)
            {
                transportMeter?.Dispose();
            }
        }
    }

    async Task InitializeCore(CancellationToken cancellationToken)
    {
        connectionFactory = CreateConnectionFactory();

        await ValidateDatabaseAccess(cancellationToken).ConfigureAwait(false);

        addressTranslator = new QueueAddressTranslator("public", transport.DefaultSchema, transport.Schema);

        tableBasedQueueCache = new TableBasedQueueCache(
            (address, isStreamSupported) =>
            {
                var canonicalAddress = addressTranslator.Parse(address);
                return new PostgreSqlTableBasedQueue(sqlConstants, canonicalAddress.QualifiedTableName, canonicalAddress.Address, isStreamSupported);
            },
            s => addressTranslator.Parse(s).Address,
            true);

        await ConfigureSubscriptions(cancellationToken).ConfigureAwait(false);

        await ConfigureReceiveInfrastructure(cancellationToken).ConfigureAwait(false);

        ConfigureSendInfrastructure();

        diagnostics.Add("Dialect", "PostgreSQL");

        hostSettings.StartupDiagnostic.Add("NServiceBus.Transport.SqlServer", diagnostics);
    }

    PostgreSqlDbConnectionFactory CreateConnectionFactory()
    {
        if (transport.ConnectionFactory != null)
        {
            return new PostgreSqlDbConnectionFactory(async (ct) => await transport.ConnectionFactory(ct).ConfigureAwait(false));
        }

        return new PostgreSqlDbConnectionFactory(transport.ConnectionString);
    }


    void ConfigureSendInfrastructure() =>
        Dispatcher = new MessageDispatcher(
            s => addressTranslator.Parse(s).Address,
            new MulticastToUnicastConverter(subscriptionStore),
            tableBasedQueueCache,
            delayedMessageStore,
            connectionFactory);

    async Task ConfigureReceiveInfrastructure(CancellationToken cancellationToken)
    {
        if (receiveSettings.Length == 0)
        {
            Receivers = new Dictionary<string, IMessageReceiver>();
            return;
        }

        var transactionOptions = transport.TransactionScope.TransactionOptions;

        diagnostics.Add("Transactions",
            new
            {
                TransactionMode = transport.TransportTransactionMode,
                transactionOptions.IsolationLevel,
                transactionOptions.Timeout
            });

        diagnostics.Add("CircuitBreaker",
            new { TimeToWaitBeforeTriggering = transport.TimeToWaitBeforeTriggeringCircuitBreaker });

        diagnostics.Add("FailureInfoCache",
            new { transport.FailureInfoCache.MaxEntries, transport.FailureInfoCache.ExpirationPeriod });

        var queuePeekerOptions = transport.QueuePeeker;

        var createMessageBodyComputedColumn = transport.CreateMessageBodyComputedColumn;

        Func<TransportTransactionMode, ProcessStrategy> processStrategyFactory =
            guarantee => SelectProcessStrategy(guarantee, transactionOptions, connectionFactory);

        var queuePurger = new QueuePurger(connectionFactory);
        var anchoringEnabled = !AppContextSwitches.DisableReceiveAnchoring;
        if (!anchoringEnabled)
        {
            Logger.Warn($"The '{AppContextSwitches.DisableReceiveAnchoringSwitchName}' switch is set. Receives and peeks read from the head of the queue. This fallback will be removed in the next major version. If you depend on it, report why at https://github.com/Particular/NServiceBus.SqlServer/issues/1856.");
        }

        var queuePeeker = new QueuePeeker(connectionFactory, exceptionClassifier, queuePeekerOptions.Delay);

        var independentMovers = AppContextSwitches.UseIndependentDelayedMessageMovers;
        int? delayedDeliveryBatchSize = transport.DisableDelayedDelivery ? null : transport.DelayedDelivery.GetBatchSize(independentMovers);
        transportMeter = TransportMeter.Create(hostSettings, TransportMeter.ConfigurationTags(anchoringEnabled,
            queuePeekerOptions.HeadSweepInterval, queuePeekerOptions.Delay, delayedDeliveryBatchSize, independentMovers));
        var seedCounters = AppContextSwitches.UseCoreOpenTelemetryV11Behavior;
        var receiveMetrics = new ReceiveMetrics(transportMeter.Meter, seedCounters && anchoringEnabled);

        var queueFactory = new Func<string, PostgreSqlTableBasedQueue>(queueName => new PostgreSqlTableBasedQueue(sqlConstants,
            addressTranslator.Parse(queueName).QualifiedTableName, queueName, true));

        //Create delayed delivery infrastructure
        CanonicalQueueAddress delayedQueueCanonicalAddress = null;
        if (!transport.DisableDelayedDelivery)
        {
            var delayedDelivery = transport.DelayedDelivery;

            var queueAddress = new Transport.QueueAddress(hostSettings.Name, null, new Dictionary<string, string>(),
                delayedDelivery.TableSuffix);

            delayedQueueCanonicalAddress = addressTranslator.GetCanonicalForm(addressTranslator.Generate(queueAddress));

            //For backwards-compatibility with previous version of the seam and endpoints that have delayed
            //delivery infrastructure, we assume that the first receiver address matches main input queue address
            //from version 7 of Core. For raw usages this will still work but delayed-delivery messages
            //might be moved to arbitrary picked receiver
            var mainReceiverInputQueueAddress = ToTransportAddress(receiveSettings[0].ReceiveAddress);

            var inputQueueTable = addressTranslator.Parse(mainReceiverInputQueueAddress).QualifiedTableName;
            var delayedQueueTable = delayedQueueCanonicalAddress.QualifiedTableName;

            MoveDueDelayedMessagesWithLockCommand moveDueWithLockCommand = null;
            IMoveDueDelayedMessagesCommand moveDueCommand;
            if (independentMovers)
            {
                Logger.Warn($"The '{AppContextSwitches.UseIndependentDelayedMessageMoversSwitchName}' switch is set. Every endpoint instance moves due delayed messages independently. This fallback will be removed in the next major version. If you depend on it, report why at https://github.com/Particular/NServiceBus.SqlServer/issues/1831.");
                moveDueCommand = new MoveDueDelayedMessagesCommand(sqlConstants, delayedQueueTable, inputQueueTable);
            }
            else
            {
                moveDueCommand = moveDueWithLockCommand = new MoveDueDelayedMessagesWithLockCommand(sqlConstants, delayedQueueTable, inputQueueTable);
            }

            var batchSize = delayedDeliveryBatchSize.Value;

            diagnostics.Add("DelayedDelivery", new
            {
                Native = true,
                Suffix = delayedDelivery.TableSuffix,
                BatchSize = batchSize,
                SingleMover = moveDueWithLockCommand != null,
                MoverLockKey = moveDueWithLockCommand?.LockKey,
            });

            var delayedMessageTable = new DelayedMessageTable(sqlConstants, delayedQueueTable, moveDueCommand);

            //Allows dispatcher to store messages in the delayed store
            delayedMessageStore = delayedMessageTable;
            dueDelayedMessageProcessor = new DueDelayedMessageProcessor(delayedMessageTable, connectionFactory, exceptionClassifier,
                batchSize, transport.TimeToWaitBeforeTriggeringCircuitBreaker, hostSettings,
                new DelayedDeliveryMetrics(transportMeter.Meter, mainReceiverInputQueueAddress, batchSize, seedCounters));
        }

        Receivers = receiveSettings.Select(receiveSetting =>
        {
            var receiveAddress = ToTransportAddress(receiveSetting.ReceiveAddress);
            receiveMetrics.ReceiverCreated(receiveAddress);
            ISubscriptionManager subscriptionManager = transport.SupportsPublishSubscribe
                ? new SubscriptionManager(subscriptionStore, hostSettings.Name, receiveAddress)
                : new NoOpSubscriptionManager();

            if (receiveSetting.PurgeOnStartup)
            {
                Logger.Warn($"The {receiveSetting.PurgeOnStartup} should only be used in the development environment.");
            }

            return new MessageReceiver(transport, receiveSetting.Id, receiveAddress, receiveSetting.ErrorQueue,
                hostSettings.CriticalErrorAction, processStrategyFactory, queueFactory, queuePurger,
                queuePeeker, anchoringEnabled, queuePeekerOptions.HeadSweepInterval, receiveMetrics, transport.TimeToWaitBeforeTriggeringCircuitBreaker,
                subscriptionManager, receiveSetting.PurgeOnStartup, exceptionClassifier, TimeProvider.System);
        }).ToDictionary<MessageReceiver, string, IMessageReceiver>(receiver => receiver.Id, receiver => receiver);

        var receiveAddresses = Receivers.Values.Select(r => r.ReceiveAddress).ToList();

        if (hostSettings.SetupInfrastructure)
        {
            List<string> queuesToCreate =
            [
                .. sendingAddresses,
                .. receiveAddresses
            ];

            var queueNameExceedsLimit = queuesToCreate.Any(q => Encoding.UTF8.GetBytes(QueueAddress.Parse(q).Table).Length > TableQueueNameLimit);

            var delayedQueueNameExceedsLimit = delayedQueueCanonicalAddress != null && Encoding.UTF8.GetBytes(delayedQueueCanonicalAddress.Table).Length > TableQueueNameLimit;

            if (queueNameExceedsLimit || delayedQueueNameExceedsLimit)
            {
                throw new Exception($"PostgreSQL table name exceeds {TableQueueNameLimit} in length, consider using shorter endpoint names");
            }

            var queueCreator = new QueueCreator(sqlConstants, connectionFactory, addressTranslator.Parse,
                createMessageBodyComputedColumn);

            await queueCreator.CreateQueueIfNecessary([.. queuesToCreate], delayedQueueCanonicalAddress,
                    cancellationToken)
                .ConfigureAwait(false);
        }

        dueDelayedMessageProcessor?.Start(cancellationToken);

        transport.Testing.SendingAddresses =
            [.. sendingAddresses.Select(s => addressTranslator.Parse(s).QualifiedTableName)];
        transport.Testing.ReceiveAddresses =
            [.. receiveAddresses.Select(r => addressTranslator.Parse(r).QualifiedTableName)];
        transport.Testing.DelayedDeliveryQueue = delayedQueueCanonicalAddress?.QualifiedTableName;
    }

    async Task ValidateDatabaseAccess(CancellationToken cancellationToken) => await TryOpenDatabaseConnection(cancellationToken).ConfigureAwait(false);

    async Task TryOpenDatabaseConnection(CancellationToken cancellationToken)
    {
        try
        {
            var connection = await connectionFactory.OpenNewConnection(cancellationToken).ConfigureAwait(false);
            await using var connectionDisposer = connection.ConfigureAwait(false);
            var result = ConnectionPoolValidator.Validate(connection.ConnectionString);

            if (!result.IsValid)
            {
                Logger.Warn(result.Message);
            }
        }
        catch (Exception ex) when (!ex.IsCausedBy(cancellationToken))
        {
            var message = $"Could not open connection to the PostgreSql instance. Check the original error message for details. Original error message: {ex.Message}";

            throw new Exception(message, ex);
        }
    }

    ProcessStrategy SelectProcessStrategy(TransportTransactionMode transactionMode, TransactionOptions options, DbConnectionFactory connectionFactory)
    {
        var failureInfoStorage = new FailureInfoStorage(transport.FailureInfoCache.MaxEntries, transport.FailureInfoCache.ExpirationPeriod);

        if (transactionMode == TransportTransactionMode.SendsAtomicWithReceive)
        {
            return new ProcessWithNativeTransaction(options, connectionFactory, failureInfoStorage,
                tableBasedQueueCache, exceptionClassifier);
        }

        if (transactionMode == TransportTransactionMode.ReceiveOnly)
        {
            return new ProcessWithNativeTransaction(options, connectionFactory, failureInfoStorage,
                tableBasedQueueCache, exceptionClassifier, transactionForReceiveOnly: true);
        }

        if (transactionMode == TransportTransactionMode.None)
        {
            return new ProcessWithNoTransaction(connectionFactory, failureInfoStorage, tableBasedQueueCache,
                exceptionClassifier);
        }

        throw new Exception($"Unsupported transport transaction mode: {transactionMode}.");
    }


    async Task ConfigureSubscriptions(CancellationToken cancellationToken)
    {
        var pubSubSettings = transport.Subscriptions;
        var subscriptionStoreSchema =
            string.IsNullOrWhiteSpace(transport.DefaultSchema) ? "public" : transport.DefaultSchema;
        var subscriptionTableName =
            pubSubSettings.SubscriptionTableName.Qualify(subscriptionStoreSchema);

        subscriptionStore = new PolymorphicSubscriptionStore(new SubscriptionTable(sqlConstants,
            subscriptionTableName.QuotedQualifiedName, connectionFactory));

        diagnostics.Add("SubscriptionStore", new
        {
            TableName = subscriptionTableName.QuotedQualifiedName,
            Caching = !pubSubSettings.DisableCaching,
            CacheInvalidtionPeriod = pubSubSettings.CacheInvalidationPeriod
        });

        if (pubSubSettings.DisableCaching == false)
        {
            subscriptionStore = new CachedSubscriptionStore(subscriptionStore, pubSubSettings.CacheInvalidationPeriod);
        }

        if (hostSettings.SetupInfrastructure)
        {
            await new SubscriptionTableCreator(sqlConstants, subscriptionTableName, connectionFactory)
                .CreateIfNecessary(cancellationToken).ConfigureAwait(false);
        }

        transport.Testing.SubscriptionTable = subscriptionTableName.QuotedQualifiedName;
    }
}