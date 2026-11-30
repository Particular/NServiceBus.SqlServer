namespace NServiceBus.Transport.Sql.Shared
{
    using System;
    using System.Data.Common;
    using System.Diagnostics;
    using System.Threading;
    using System.Threading.Tasks;
    using Logging;

    class DueDelayedMessageProcessor
    {
        const long MaxLockRetryMilliseconds = 1000;

        public DueDelayedMessageProcessor(DelayedMessageTable table, DbConnectionFactory connectionFactory, IExceptionClassifier exceptionClassifier,
            int batchSize, TimeSpan waitTimeCircuitBreaker, HostSettings hostSettings, DelayedDeliveryMetrics metrics)
        {
            this.hostSettings = hostSettings;
            this.metrics = metrics;
            this.waitTimeCircuitBreaker = waitTimeCircuitBreaker;
            this.table = table;
            this.connectionFactory = connectionFactory;
            this.exceptionClassifier = exceptionClassifier;
            this.batchSize = batchSize;

            table.OnStoreDelayedMessage += OnDelayedMessageStored;
        }

        public void Start(CancellationToken cancellationToken = default)
        {
            moveDelayedMessagesCancellationTokenSource = new CancellationTokenSource();

            dueDelayedMessageProcessorCircuitBreaker = new RepeatedFailuresOverTimeCircuitBreaker(
                "due delayed message processing", waitTimeCircuitBreaker,
                ex => hostSettings.CriticalErrorAction("Failed to move matured delayed messages to input queue", ex,
                    moveDelayedMessagesCancellationTokenSource.Token));

            // Task.Run() so the call returns immediately instead of waiting for the first await or return down the call stack
            moveDelayedMessagesTask =
                Task.Run(
                    () => MoveMaturedDelayedMessagesAndSwallowExceptions(moveDelayedMessagesCancellationTokenSource
                        .Token), CancellationToken.None);
        }

        public async Task Stop(CancellationToken cancellationToken = default)
        {
            if (moveDelayedMessagesCancellationTokenSource != null)
            {
                await moveDelayedMessagesCancellationTokenSource.CancelAsync().ConfigureAwait(false);
            }

            await moveDelayedMessagesTask.ConfigureAwait(false);

            moveDelayedMessagesCancellationTokenSource?.Dispose();
        }

        /// <summary>
        /// Moves messages from delayed queue to incoming queue
        /// </summary>
        async Task MoveMaturedDelayedMessagesAndSwallowExceptions(
            CancellationToken moveDelayedMessagesCancellationToken)
        {
            while (!moveDelayedMessagesCancellationToken.IsCancellationRequested)
            {
                try
                {
                    try
                    {
                        var result = await ExecuteOnceAndRecordMetrics(moveDelayedMessagesCancellationToken).ConfigureAwait(false);

                        dueDelayedMessageProcessorCircuitBreaker.Success();

                        switch (result)
                        {
                            case MoveDueResult.LockNotAcquired:
                                await Task.Delay(NextLockRetryDelay(MaxLockRetryMilliseconds, Random.Shared), moveDelayedMessagesCancellationToken).ConfigureAwait(false);
                                break;
                            case MoveDueResult.Moved moved:
                                backOffStrategy.RegisterNewDueTime(moved.NextDue);
                                await backOffStrategy.WaitForNextExecution(moveDelayedMessagesCancellationToken)
                                    .ConfigureAwait(false);
                                break;
                            default:
                                throw new InvalidOperationException($"Unexpected {nameof(MoveDueResult)}: {result}");
                        }
                    }
                    catch (Exception ex) when (!exceptionClassifier.IsOperationCancelled(ex, moveDelayedMessagesCancellationToken))
                    {
                        Logger.Error("Exception thrown while moving matured delayed messages", ex);
                        await dueDelayedMessageProcessorCircuitBreaker.Failure(ex, moveDelayedMessagesCancellationToken)
                            .ConfigureAwait(false);
                        // since the circuit breaker might already delay a bit and we were supposed to move messages, let's try again
                        continue;
                    }
                }
                catch (Exception ex) when (exceptionClassifier.IsOperationCancelled(ex, moveDelayedMessagesCancellationToken))
                {
                    // private token, processor is being stopped, log the exception in case the stack trace is ever needed for debugging
                    Logger.Debug("Operation canceled while stopping the moving of matured delayed messages.", ex);
                    break;
                }
            }
        }

        async Task<MoveDueResult> ExecuteOnceAndRecordMetrics(CancellationToken moveDelayedMessagesCancellationToken)
        {
            MoveDueResult result;
            TimeSpan moveDuration;
            var connection = await connectionFactory.OpenNewConnection(moveDelayedMessagesCancellationToken)
                       .ConfigureAwait(false);
            await using (connection.ConfigureAwait(false))
            {
                // Started after the connection opens, so waiting for a pooled connection does not count as move time
                var moveStarted = Stopwatch.GetTimestamp();
                try
                {
                    result = await ExecuteOnce(connection, moveDelayedMessagesCancellationToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (!exceptionClassifier.IsOperationCancelled(ex, moveDelayedMessagesCancellationToken))
                {
                    metrics.MoveFailed(Stopwatch.GetElapsedTime(moveStarted), ex);
                    throw;
                }

                moveDuration = Stopwatch.GetElapsedTime(moveStarted);
            }

            // Recorded after the connection is returned, so a failed disposal is not reported as a completed move
            if (result is MoveDueResult.Moved moved)
            {
                metrics.MoveCompleted(moveDuration, moved.MovedMessages, moved.Lag);
            }
            else
            {
                metrics.MoverLockNotAcquired(moveDuration);
            }

            return result;
        }

        async Task<MoveDueResult> ExecuteOnce(DbConnection connection, CancellationToken moveDelayedMessagesCancellationToken)
        {
            if (table.MoveOwnsTransaction)
            {
                return await table
                    .MoveDueMessages(batchSize, connection, null, moveDelayedMessagesCancellationToken)
                    .ConfigureAwait(false);
            }

            var transaction = await connection.BeginTransactionAsync(moveDelayedMessagesCancellationToken).ConfigureAwait(false);
            await using var transactionDisposer = transaction.ConfigureAwait(false);
            var result = await table
                .MoveDueMessages(batchSize, connection, transaction, moveDelayedMessagesCancellationToken)
                .ConfigureAwait(false);
            await transaction.CommitAsync(CancellationToken.None).ConfigureAwait(false);

            return result;
        }

        // Jittered so instances that lost the lock at the same moment do not retry together.
        // Whole milliseconds, at least one, because Task.Delay truncates and zero would spin.
        internal static TimeSpan NextLockRetryDelay(long maxMilliseconds, Random random) =>
            TimeSpan.FromMilliseconds(random.NextInt64(Math.Max(1, maxMilliseconds / 2), maxMilliseconds + 1));

        /// <summary>
        /// If a delayed message is stored with a dueTime lower than nextExecution time, then reset nextExecutionTime
        /// </summary>
        void OnDelayedMessageStored(object sender, DateTime dueTime)
        {
            Logger.Debug($"Delayed messages stored which is due at {dueTime}");
            backOffStrategy.RegisterNewDueTime(dueTime);
        }

        readonly TimeSpan waitTimeCircuitBreaker;
        readonly HostSettings hostSettings;
        readonly DelayedDeliveryMetrics metrics;
        readonly DelayedMessageTable table;
        readonly DbConnectionFactory connectionFactory;
        readonly IExceptionClassifier exceptionClassifier;

        readonly int batchSize;
        // WhenToRunNext whenToRunNext = new();

        CancellationTokenSource moveDelayedMessagesCancellationTokenSource;
        Task moveDelayedMessagesTask;
        RepeatedFailuresOverTimeCircuitBreaker dueDelayedMessageProcessorCircuitBreaker;

        static readonly ILog Logger = LogManager.GetLogger<DueDelayedMessageProcessor>();
        BackOffStrategy backOffStrategy = new();
    }
}