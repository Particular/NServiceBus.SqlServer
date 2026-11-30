namespace NServiceBus.Transport.SqlServer;

using System;
using System.Threading;
using System.Threading.Tasks;
using Logging;
using Microsoft.Data.SqlClient;
using NServiceBus.Transport.Sql.Shared;

class SqlServerMessageReceiver(
    SqlServerTransport transport,
    string receiverId,
    string receiveAddress,
    string errorQueueAddress,
    Action<string, Exception, CancellationToken> criticalErrorAction,
    Func<TransportTransactionMode, ProcessStrategy> processStrategyFactory,
    Func<string, TableBasedQueue> queueFactory,
    IPurgeQueues queuePurger,
    IExpiredMessagesPurger expiredMessagesPurger,
    IPeekMessagesInQueue queuePeeker,
    bool anchoringEnabled,
    TimeSpan headSweepInterval,
    ReceiveMetrics receiveMetrics,
    SchemaInspector schemaInspector,
    TimeSpan waitTimeCircuitBreaker,
    ISubscriptionManager subscriptionManager,
    bool purgeAllMessagesOnStartup,
    IExceptionClassifier exceptionClassifier,
    TimeProvider timeProvider)
    : MessageReceiver(transport, receiverId,
        receiveAddress, errorQueueAddress, criticalErrorAction, processStrategyFactory, queueFactory, queuePurger,
        queuePeeker, anchoringEnabled, headSweepInterval, receiveMetrics, waitTimeCircuitBreaker, subscriptionManager, purgeAllMessagesOnStartup, exceptionClassifier, timeProvider)
{
    public override async Task Initialize(PushRuntimeSettings limitations, OnMessage onMessage, OnError onError,
        CancellationToken cancellationToken = default)
    {
        await base.Initialize(limitations, onMessage, onError, cancellationToken).ConfigureAwait(false);

        await PurgeExpiredMessages(cancellationToken).ConfigureAwait(false);
        await PerformSchemaInspection(cancellationToken).ConfigureAwait(false);
    }

    async Task PerformSchemaInspection(CancellationToken cancellationToken) =>
        await schemaInspector.PerformInspection((SqlTableBasedQueue)inputQueue, cancellationToken).ConfigureAwait(false);

    async Task PurgeExpiredMessages(CancellationToken cancellationToken)
    {
        try
        {
            await expiredMessagesPurger.Purge((SqlTableBasedQueue)inputQueue, cancellationToken).ConfigureAwait(false);
        }
        catch (SqlException e) when (e.Number == 1205)
        {
            //Purge has been victim of a lock resolution
            Logger.Warn("Purger has been selected as a lock victim.", e);
        }
    }

    static readonly ILog Logger = LogManager.GetLogger<SqlServerMessageReceiver>();
}