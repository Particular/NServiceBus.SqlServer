namespace NServiceBus.Transport.Sql.Shared
{
    using System;
    using System.Diagnostics;
    using System.Diagnostics.Metrics;

    /// <summary>
    /// Records how long receives take, how the <see cref="ReceiveCursor"/> anchors them, and how its sweeps find rows behind the highest received row version.
    /// </summary>
    sealed class ReceiveMetrics
    {
        /// <param name="meter">The transport's meter.</param>
        /// <param name="anchoringEnabled">Without anchoring there are no sweeps, so the sweep counters are not seeded.</param>
        public ReceiveMetrics(Meter meter, bool anchoringEnabled)
        {
            this.anchoringEnabled = anchoringEnabled;

            receiveDuration = meter.CreateHistogram(ReceiveDurationName, "s",
                "Duration of receive queries, by the anchor they seek from and whether they received a message.",
                advice: new InstrumentAdvice<double> { HistogramBucketBoundaries = ReceiveDurationBuckets });
            sweepRequests = meter.CreateCounter<long>(SweepRequestsName, "{request}",
                "Number of times a receiver requested a sweep for rows behind its highest received row version.");
            strandedMessages = meter.CreateCounter<long>(StrandedMessagesName, "{message}",
                "Number of messages that sweep receives found behind the receiver's highest received row version, by the trigger of the sweep.");
        }

        /// <summary>
        /// Records 0 for each sweep counter series of a receive address, so the series exist in a backend before the first sweep.
        /// </summary>
        public void ReceiverCreated(string queue)
        {
            if (!anchoringEnabled)
            {
                return;
            }

            foreach (var trigger in SweepTrigger.All)
            {
                var tags = new TagList
                {
                    { TransportMeter.DestinationTag, queue },
                    { SweepTriggerTag, trigger }
                };
                sweepRequests.Add(0, tags);
                strandedMessages.Add(0, tags);
            }
        }

        /// <param name="queue">The receive address.</param>
        /// <param name="anchor">One of the <see cref="ReceiveAnchorKind"/> values.</param>
        /// <param name="duration">Duration of the receive query.</param>
        public void MessageReceived(string queue, string anchor, TimeSpan duration) => ReceiveCompleted(queue, anchor, ResultMessage, duration);

        /// <param name="queue">The receive address.</param>
        /// <param name="anchor">One of the <see cref="ReceiveAnchorKind"/> values.</param>
        /// <param name="duration">Duration of the receive query.</param>
        public void NoMessageReceived(string queue, string anchor, TimeSpan duration) => ReceiveCompleted(queue, anchor, ResultEmpty, duration);

        /// <param name="queue">The receive address.</param>
        /// <param name="trigger">The <see cref="SweepTrigger"/> value of the request that set the sweep anchor.</param>
        public void StrandedMessageReceived(string queue, string trigger)
        {
            if (!strandedMessages.Enabled)
            {
                return;
            }

            var tags = new TagList
            {
                { TransportMeter.DestinationTag, queue },
                { SweepTriggerTag, trigger }
            };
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

        void ReceiveCompleted(string queue, string anchor, string result, TimeSpan duration)
        {
            if (!receiveDuration.Enabled)
            {
                return;
            }

            var tags = new TagList
            {
                { TransportMeter.DestinationTag, queue },
                { ReceiveAnchorTag, anchor },
                { ReceiveResultTag, result }
            };
            receiveDuration.Record(duration.TotalSeconds, tags);
        }

        public const string ReceiveDurationName = TransportMeter.InstrumentPrefix + "receive.duration";
        public const string SweepRequestsName = TransportMeter.InstrumentPrefix + "sweep.requests";
        public const string StrandedMessagesName = TransportMeter.InstrumentPrefix + "sweep.stranded_messages";
        public const string ReceiveAnchorTag = TransportMeter.TagPrefix + "receive.anchor";
        public const string ReceiveResultTag = TransportMeter.TagPrefix + "receive.result";
        public const string SweepTriggerTag = TransportMeter.TagPrefix + "sweep.trigger";

        public const string ResultMessage = "message";
        public const string ResultEmpty = "empty";

        // The semantic conventions' boundaries for database client operations; receives are single-row queries
        public static readonly double[] ReceiveDurationBuckets = [0.001, 0.005, 0.01, 0.05, 0.1, 0.5, 1, 5, 10];

        readonly bool anchoringEnabled;
        readonly Histogram<double> receiveDuration;
        readonly Counter<long> sweepRequests;
        readonly Counter<long> strandedMessages;
    }

    static class SweepTrigger
    {
        public const string Rollback = "rollback";
        public const string Peek = "peek";
        public const string HeadSweepInterval = "head_sweep_interval";

        public static readonly string[] All = [Rollback, Peek, HeadSweepInterval];
    }

    static class ReceiveAnchorKind
    {
        public const string Sweep = "sweep";
        public const string HighestReceived = "highest_received";
        public const string None = "none";
    }
}
