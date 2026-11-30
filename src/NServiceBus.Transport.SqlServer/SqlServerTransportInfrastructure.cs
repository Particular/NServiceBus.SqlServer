namespace NServiceBus.Transport.SqlServer
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Threading;
    using System.Threading.Tasks;
    using System.Transactions;
    using Logging;
    using NServiceBus.Transport.Sql.Shared;
    using Transport;

    class SqlServerTransportInfrastructure(SqlServerTransport transport, HostSettings hostSettings, ReceiveSettings[] receiveSettings, string[] sendingAddresses)
        : TransportInfrastructure
    {
        public async Task Initialize(CancellationToken cancellationToken = default)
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

            var connectionString = transport.ConnectionString;

            if (transport.ConnectionFactory != null)
            {
                var connection = await transport.ConnectionFactory(cancellationToken).ConfigureAwait(false);
                await using var connectionDisposer = connection.ConfigureAwait(false);
                connectionString = connection.ConnectionString;
            }

            var result = ConnectionPoolValidator.Validate(connectionString);

            if (!result.IsValid)
            {
                Logger.Warn(result.Message);
            }

            connectionAttributes = ConnectionAttributesParser.Parse(connectionString, transport.DefaultCatalog);

            addressTranslator = new QueueAddressTranslator(connectionAttributes.Catalog, "dbo", transport.DefaultSchema, transport.SchemaAndCatalog);
            tableBasedQueueCache = new TableBasedQueueCache(
                (address, isStreamSupported) =>
                {
                    var canonicalAddress = addressTranslator.Parse(address);
                    return new SqlTableBasedQueue(sqlConstants, canonicalAddress, canonicalAddress.Address, isStreamSupported);
                },
                s => addressTranslator.Parse(s).Address,
                !connectionAttributes.IsEncrypted);

            await ConfigureSubscriptions(cancellationToken).ConfigureAwait(false);

            await ConfigureReceiveInfrastructure(cancellationToken).ConfigureAwait(false);

            ConfigureSendInfrastructure();

            diagnostics.Add("Dialect", "SQL Server");

            hostSettings.StartupDiagnostic.Add("NServiceBus.Transport.SqlServer", diagnostics);
        }

        async Task ConfigureSubscriptions(CancellationToken cancellationToken)
        {
            var pubSubSettings = transport.Subscriptions;
            var subscriptionStoreSchema = string.IsNullOrWhiteSpace(transport.DefaultSchema) ? "dbo" : transport.DefaultSchema;
            var subscriptionTableName = pubSubSettings.SubscriptionTableName.Qualify(subscriptionStoreSchema, connectionAttributes.Catalog);

            subscriptionStore = new PolymorphicSubscriptionStore(new SubscriptionTable(sqlConstants, subscriptionTableName.QuotedQualifiedName, connectionFactory));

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
                await new SubscriptionTableCreator(sqlConstants, subscriptionTableName, connectionFactory).CreateIfNecessary(cancellationToken).ConfigureAwait(false);
            }

            transport.Testing.SubscriptionTable = subscriptionTableName.QuotedQualifiedName;
        }

        async Task ConfigureReceiveInfrastructure(CancellationToken cancellationToken)
        {
            if (receiveSettings.Length == 0)
            {
                Receivers = new Dictionary<string, IMessageReceiver>();
                return;
            }

            var transactionOptions = transport.TransactionScope.TransactionOptions;

            diagnostics.Add("Transactions", new
            {
                TransactionMode = transport.TransportTransactionMode,
                transactionOptions.IsolationLevel,
                transactionOptions.Timeout
            });

            diagnostics.Add("CircuitBreaker", new
            {
                TimeToWaitBeforeTriggering = transport.TimeToWaitBeforeTriggeringCircuitBreaker
            });

            diagnostics.Add("FailureInfoCache", new
            {
                transport.FailureInfoCache.MaxEntries,
                transport.FailureInfoCache.ExpirationPeriod
            });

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

            IExpiredMessagesPurger expiredMessagesPurger;
            bool validateExpiredIndex;
            if (transport.ExpiredMessagesPurger.PurgeOnStartup == false)
            {
                diagnostics.Add("ExpiredMessagesPurger", new
                {
                    Enabled = false,
                });
                expiredMessagesPurger = new NoOpExpiredMessagesPurger();
                validateExpiredIndex = false;
            }
            else
            {
                var purgeBatchSize = transport.ExpiredMessagesPurger.PurgeBatchSize;

                diagnostics.Add("ExpiredMessagesPurger", new
                {
                    Enabled = true,
                    BatchSize = purgeBatchSize
                });

                expiredMessagesPurger = new ExpiredMessagesPurger((_, token) => connectionFactory.OpenNewConnection(token), purgeBatchSize, exceptionClassifier);
                validateExpiredIndex = true;
            }

            var schemaVerification = new SchemaInspector((queue, token) => connectionFactory.OpenNewConnection(token), validateExpiredIndex);

            var queueFactory = transport.Testing.QueueFactoryOverride ?? (queueName => new SqlTableBasedQueue(sqlConstants, addressTranslator.Parse(queueName), queueName, !connectionAttributes.IsEncrypted));

            //Create delayed delivery infrastructure
            CanonicalQueueAddress delayedQueueCanonicalAddress = null;
            if (transport.DisableDelayedDelivery == false)
            {
                var delayedDelivery = transport.DelayedDelivery;

                var queueAddress = new Transport.QueueAddress(hostSettings.Name, null, new Dictionary<string, string>(), delayedDelivery.TableSuffix);

                delayedQueueCanonicalAddress = addressTranslator.GetCanonicalForm(addressTranslator.Generate(queueAddress));

                //For backwards-compatibility with previous version of the seam and endpoints that have delayed
                //delivery infrastructure, we assume that the first receiver address matches main input queue address
                //from version 7 of Core. For raw usages this will still work but delayed-delivery messages
                //might be moved to arbitrary picked receiver
                var mainReceiverInputQueueAddress = ToTransportAddress(receiveSettings[0].ReceiveAddress);

                var inputQueueTable = addressTranslator.Parse(mainReceiverInputQueueAddress).QualifiedTableName;
                var delayedQueueTableName = delayedQueueCanonicalAddress.QualifiedTableName;

                MoveDueDelayedMessagesWithLockCommand moveDueWithLockCommand = null;
                IMoveDueDelayedMessagesCommand moveDueCommand;
                if (independentMovers)
                {
                    Logger.Warn($"The '{AppContextSwitches.UseIndependentDelayedMessageMoversSwitchName}' switch is set. Every endpoint instance moves due delayed messages independently. This fallback will be removed in the next major version. If you depend on it, report why at https://github.com/Particular/NServiceBus.SqlServer/issues/1831.");
                    moveDueCommand = new MoveDueDelayedMessagesCommand(sqlConstants, delayedQueueTableName, inputQueueTable);
                }
                else
                {
                    moveDueCommand = moveDueWithLockCommand = new MoveDueDelayedMessagesWithLockCommand(sqlConstants, delayedQueueCanonicalAddress, inputQueueTable);
                }

                var batchSize = delayedDeliveryBatchSize.Value;

                diagnostics.Add("DelayedDelivery", new
                {
                    Native = true,
                    Suffix = delayedDelivery.TableSuffix,
                    BatchSize = batchSize,
                    SingleMover = moveDueWithLockCommand != null,
                    MoverLockResource = moveDueWithLockCommand?.LockResource,
                });

                var delayedMessageTable = new DelayedMessageTable(sqlConstants, delayedQueueTableName, moveDueCommand);

                //Allows dispatcher to store messages in the delayed store
                delayedMessageStore = delayedMessageTable;
                dueDelayedMessageProcessor = new DueDelayedMessageProcessor(delayedMessageTable, connectionFactory, exceptionClassifier, batchSize, transport.TimeToWaitBeforeTriggeringCircuitBreaker, hostSettings,
                    new DelayedDeliveryMetrics(transportMeter.Meter, mainReceiverInputQueueAddress, batchSize, seedCounters));
            }

            Receivers = receiveSettings.Select(receiveSetting =>
            {
                var receiveAddress = ToTransportAddress(receiveSetting.ReceiveAddress);
                receiveMetrics.ReceiverCreated(receiveAddress);
                ISubscriptionManager subscriptionManager = transport.SupportsPublishSubscribe
                    ? new SubscriptionManager(subscriptionStore, hostSettings.Name, receiveAddress)
                    : new NoOpSubscriptionManager();

                return new SqlServerMessageReceiver(transport, receiveSetting.Id, receiveAddress, receiveSetting.ErrorQueue, hostSettings.CriticalErrorAction, processStrategyFactory, queueFactory, queuePurger,
                    expiredMessagesPurger,
                    queuePeeker, anchoringEnabled, queuePeekerOptions.HeadSweepInterval, receiveMetrics, schemaVerification, transport.TimeToWaitBeforeTriggeringCircuitBreaker, subscriptionManager, receiveSetting.PurgeOnStartup, exceptionClassifier, TimeProvider.System);

            }).ToDictionary<MessageReceiver, string, IMessageReceiver>(receiver => receiver.Id, receiver => receiver);

            await ValidateDatabaseAccess(transactionOptions, cancellationToken).ConfigureAwait(false);

            var receiveAddresses = Receivers.Values.Select(r => r.ReceiveAddress).ToList();

            if (hostSettings.SetupInfrastructure)
            {
                var queuesToCreate = new List<string>();
                queuesToCreate.AddRange(sendingAddresses);
                queuesToCreate.AddRange(receiveAddresses);

                var queueCreator = new QueueCreator(sqlConstants, connectionFactory, addressTranslator.Parse, createMessageBodyComputedColumn);

                await queueCreator.CreateQueueIfNecessary(queuesToCreate.ToArray(), delayedQueueCanonicalAddress, cancellationToken)
                    .ConfigureAwait(false);
            }

            dueDelayedMessageProcessor?.Start(cancellationToken);

            transport.Testing.SendingAddresses = sendingAddresses.Select(s => addressTranslator.Parse(s).QualifiedTableName).ToArray();
            transport.Testing.ReceiveAddresses = receiveAddresses.Select(r => addressTranslator.Parse(r).QualifiedTableName).ToArray();
            transport.Testing.DelayedDeliveryQueue = delayedQueueCanonicalAddress?.QualifiedTableName;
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

        DbConnectionFactory CreateConnectionFactory()
        {
            if (transport.ConnectionFactory != null)
            {
                return new SqlServerDbConnectionFactory(async (ct) => await transport.ConnectionFactory(ct).ConfigureAwait(false));
            }

            return new SqlServerDbConnectionFactory(transport.ConnectionString);
        }

        ProcessStrategy SelectProcessStrategy(TransportTransactionMode minimumConsistencyGuarantee, TransactionOptions options, DbConnectionFactory connectionFactory)
        {
            var failureInfoStorage = new FailureInfoStorage(transport.FailureInfoCache.MaxEntries, transport.FailureInfoCache.ExpirationPeriod);

            if (minimumConsistencyGuarantee == TransportTransactionMode.TransactionScope)
            {
                return new ProcessWithTransactionScope(options, connectionFactory, failureInfoStorage, tableBasedQueueCache, exceptionClassifier);
            }

            if (minimumConsistencyGuarantee == TransportTransactionMode.SendsAtomicWithReceive)
            {
                return new ProcessWithNativeTransaction(options, connectionFactory, failureInfoStorage, tableBasedQueueCache, exceptionClassifier);
            }

            if (minimumConsistencyGuarantee == TransportTransactionMode.ReceiveOnly)
            {
                return new ProcessWithNativeTransaction(options, connectionFactory, failureInfoStorage, tableBasedQueueCache, exceptionClassifier, transactionForReceiveOnly: true);
            }

            return new ProcessWithNoTransaction(connectionFactory, failureInfoStorage, tableBasedQueueCache, exceptionClassifier);
        }

        async Task ValidateDatabaseAccess(TransactionOptions transactionOptions, CancellationToken cancellationToken)
        {
            await TryOpenDatabaseConnection(cancellationToken).ConfigureAwait(false);

            await TryEscalateToDistributedTransactions(transactionOptions, cancellationToken).ConfigureAwait(false);
        }

        async Task TryOpenDatabaseConnection(CancellationToken cancellationToken)
        {
            try
            {
                var connection = await connectionFactory.OpenNewConnection(cancellationToken).ConfigureAwait(false);
                await using var connectionDisposer = connection.ConfigureAwait(false);
            }
            catch (Exception ex) when (!ex.IsCausedBy(cancellationToken))
            {
                var message = "Could not open connection to the SQL instance. Check the original error message for details. Original error message: " + ex.Message;

                throw new Exception(message, ex);
            }
        }

        async Task TryEscalateToDistributedTransactions(TransactionOptions transactionOptions, CancellationToken cancellationToken)
        {
            if (transport.TransportTransactionMode == TransportTransactionMode.TransactionScope)
            {
                var message = string.Empty;

                try
                {
                    using var scope = new TransactionScope(TransactionScopeOption.RequiresNew, transactionOptions, TransactionScopeAsyncFlowOption.Enabled);
                    FakePromotableResourceManager.ForceDtc();
                    var connection = await connectionFactory.OpenNewConnection(cancellationToken).ConfigureAwait(false);
                    await using var connectionDisposer = connection.ConfigureAwait(false);
                    scope.Complete();
                }
                catch (NotSupportedException exception)
                {
                    message = "The version of the SqlClient in use does not support enlisting SQL connections in distributed transactions."
                        + DtcErrorMessage + "Original error message: " + exception.Message;
                }
                catch (Exception exception) when (!exception.IsCausedBy(cancellationToken))
                {
                    message = "Distributed transactions are not available."
                        + DtcErrorMessage + "Original error message: " + exception.Message;
                }

                if (!string.IsNullOrWhiteSpace(message))
                {
                    Logger.Warn(message);
                }
            }
        }

        public void ConfigureSendInfrastructure() =>
            Dispatcher = new MessageDispatcher(
                s => addressTranslator.Parse(s).Address,
                new MulticastToUnicastConverter(subscriptionStore),
                tableBasedQueueCache,
                delayedMessageStore,
                connectionFactory);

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

        readonly SqlServerConstants sqlConstants = new();
        readonly SqlServerExceptionClassifier exceptionClassifier = new();

        ConnectionAttributes connectionAttributes;
        QueueAddressTranslator addressTranslator;
        DueDelayedMessageProcessor dueDelayedMessageProcessor;
        TransportMeter transportMeter;
        Dictionary<string, object> diagnostics = [];
        DbConnectionFactory connectionFactory;
        ISubscriptionStore subscriptionStore;
        IDelayedMessageStore delayedMessageStore = new SendOnlyDelayedMessageStore();
        TableBasedQueueCache tableBasedQueueCache;

        static string DtcErrorMessage = @"
Distributed transactions are not available on Linux. The other transaction modes can be used by setting the `SqlServerTransport.TransportTransactionMode` property when configuring the endpoint.
Be aware that different transaction modes affect consistency guarantees since distributed transactions won't be atomically updating the resources together with consuming the incoming message.";

        static ILog Logger = LogManager.GetLogger<SqlServerTransportInfrastructure>();
    }
}
