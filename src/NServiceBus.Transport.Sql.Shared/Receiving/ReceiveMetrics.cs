namespace NServiceBus.Transport.Sql.Shared
{
    using System.Diagnostics;
    using System.Diagnostics.Metrics;

    /// <summary>
    /// Counts how the <see cref="ReceiveCursor"/> anchors receives and sweeps for rows behind the highest received row version.
    /// </summary>
    sealed class ReceiveMetrics
    {
        public ReceiveMetrics(Meter meter)
        {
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

            var tags = new TagList { { TransportMeter.DestinationTag, queue } };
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

            var tags = new TagList
            {
                { TransportMeter.DestinationTag, queue },
                { SweepTriggerTag, trigger }
            };
            sweepRequests.Add(1, tags);
        }

        void ReceiveAttempted(string queue, bool sweepReceive, string result)
        {
            if (!receiveAttempts.Enabled)
            {
                return;
            }

            var tags = new TagList
            {
                { TransportMeter.DestinationTag, queue },
                { ReceiveAnchorTag, sweepReceive ? "sweep" : "highest_received" },
                { ReceiveResultTag, result }
            };
            receiveAttempts.Add(1, tags);
        }

        public const string ReceiveAttemptsName = TransportMeter.InstrumentPrefix + "receive.attempts";
        public const string SweepRequestsName = TransportMeter.InstrumentPrefix + "sweep.requests";
        public const string StrandedMessagesName = TransportMeter.InstrumentPrefix + "sweep.stranded_messages";
        public const string ReceiveAnchorTag = TransportMeter.InstrumentPrefix + "receive.anchor";
        public const string ReceiveResultTag = TransportMeter.InstrumentPrefix + "receive.result";
        public const string SweepTriggerTag = TransportMeter.InstrumentPrefix + "sweep.trigger";

        const string ResultMessage = "message";
        const string ResultEmpty = "empty";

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
