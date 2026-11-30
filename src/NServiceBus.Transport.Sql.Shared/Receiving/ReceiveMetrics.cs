namespace NServiceBus.Transport.Sql.Shared
{
    using System;
    using System.Diagnostics;
    using System.Diagnostics.Metrics;

    /// <summary>
    /// Counts how the <see cref="ReceiveCursor"/> anchors receives and sweeps for rows behind the highest received row version.
    /// </summary>
    /// <remarks>
    /// Each transport assembly supplies <see cref="MeterName"/> and the instrument prefix, so the names match its package.
    /// </remarks>
    sealed partial class ReceiveMetrics : IDisposable
    {
        /// <summary>
        /// Uses the endpoint's <see cref="IMeterFactory"/>. A raw transport without a service provider gets a meter that this instance owns.
        /// </summary>
        public static ReceiveMetrics Create(HostSettings hostSettings) =>
            new(hostSettings.ServiceProvider?.GetService(typeof(IMeterFactory)) as IMeterFactory);

        public ReceiveMetrics(IMeterFactory meterFactory)
        {
            if (meterFactory is null)
            {
                meter = new Meter(MeterName, MeterVersion);
                ownsMeter = true;
            }
            else
            {
                meter = meterFactory.Create(MeterName, MeterVersion);
            }

            receiveAttempts = meter.CreateCounter<long>(ReceiveAttemptsName, "{attempt}",
                "Number of receive attempts, by whether they belonged to the current sweep and whether they received a message.");
            sweepRequests = meter.CreateCounter<long>(SweepRequestsName, "{request}",
                "Number of times a receiver requested a sweep for rows behind the highest received row version.");
            strandedMessages = meter.CreateCounter<long>(StrandedMessagesName, "{message}",
                "Number of messages that sweep receives found behind the highest received row version.");
        }

        public void MessageReceived(string queue, bool sweepReceive) => ReceiveAttempted(queue, sweepReceive, ResultMessage);

        public void NoMessageReceived(string queue, bool sweepReceive) => ReceiveAttempted(queue, sweepReceive, ResultEmpty);

        public void StrandedMessageReceived(string queue)
        {
            if (!strandedMessages.Enabled)
            {
                return;
            }

            TagList tags;
            tags.Add(QueueTag, queue);
            strandedMessages.Add(1, tags);
        }

        /// <param name="queue">The receive address.</param>
        /// <param name="trigger">One of the <see cref="SweepTrigger"/> values.</param>
        public void SweepRequested(string queue, string trigger)
        {
            if (!sweepRequests.Enabled)
            {
                return;
            }

            TagList tags;
            tags.Add(QueueTag, queue);
            tags.Add(SweepTriggerTag, trigger);
            sweepRequests.Add(1, tags);
        }

        public void Dispose()
        {
            if (ownsMeter)
            {
                meter.Dispose();
            }
        }

        void ReceiveAttempted(string queue, bool sweepReceive, string result)
        {
            if (!receiveAttempts.Enabled)
            {
                return;
            }

            TagList tags;
            tags.Add(QueueTag, queue);
            tags.Add(ReceiveAnchorTag, sweepReceive ? "sweep" : "highest_received");
            tags.Add(ReceiveResultTag, result);
            receiveAttempts.Add(1, tags);
        }

        public const string MeterVersion = "0.1.0";
        public const string ReceiveAttemptsName = InstrumentPrefix + "receive.attempts";
        public const string SweepRequestsName = InstrumentPrefix + "sweep.requests";
        public const string StrandedMessagesName = InstrumentPrefix + "sweep.stranded_messages";
        public const string QueueTag = "messaging.destination.name";
        public const string ReceiveAnchorTag = InstrumentPrefix + "receive.anchor";
        public const string ReceiveResultTag = InstrumentPrefix + "receive.result";
        public const string SweepTriggerTag = InstrumentPrefix + "sweep.trigger";

        const string ResultMessage = "message";
        const string ResultEmpty = "empty";

        readonly Meter meter;
        readonly bool ownsMeter;
        readonly Counter<long> receiveAttempts;
        readonly Counter<long> sweepRequests;
        readonly Counter<long> strandedMessages;
    }

    static class SweepTrigger
    {
        public const string Rollback = "rollback";
        public const string Peek = "peek";
        public const string HeadSweepInterval = "head_sweep_interval";
    }
}
