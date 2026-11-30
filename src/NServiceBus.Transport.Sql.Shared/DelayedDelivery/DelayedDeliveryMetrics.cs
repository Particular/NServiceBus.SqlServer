namespace NServiceBus.Transport.Sql.Shared
{
    using System;
    using System.Diagnostics;
    using System.Diagnostics.Metrics;

    /// <summary>
    /// Records how long moves of due delayed messages take, whether they filled the batch or this instance held the mover lock,
    /// how many messages they moved, and how far behind the mover is.
    /// </summary>
    sealed class DelayedDeliveryMetrics
    {
        /// <param name="meter">The transport's meter.</param>
        /// <param name="destination">The input queue that due delayed messages move to.</param>
        /// <param name="batchSize">The most messages one move takes. A move that takes this many is recorded as <see cref="MoveResult.BatchFull"/>.</param>
        /// <param name="seedCounters">Records 0 for every counter series now, so the series exist before the first move.</param>
        public DelayedDeliveryMetrics(Meter meter, string destination, int batchSize, bool seedCounters = false)
        {
            this.destination = destination;
            this.batchSize = batchSize;

            moveDuration = meter.CreateHistogram(MoveDurationName, "s",
                "Duration of attempts to move due delayed messages to the input queue.",
                advice: new InstrumentAdvice<double> { HistogramBucketBoundaries = MoveDurationBuckets });
            lag = meter.CreateHistogram(LagName, "s",
                "Time that the earliest due delayed message the move query observed had been due when the move completed. Zero when the query observed none.",
                advice: new InstrumentAdvice<double> { HistogramBucketBoundaries = LagBuckets });
            movedMessages = meter.CreateCounter<long>(MovedMessagesName, "{message}",
                "Number of due delayed messages moved to the input queue.");

            if (seedCounters)
            {
                movedMessages.Add(0, new TagList { { TransportMeter.DestinationTag, destination } });
            }
        }

        public void MoveCompleted(TimeSpan duration, int moved, TimeSpan lagAfterMove)
        {
            if (moveDuration.Enabled)
            {
                var tags = new TagList
                {
                    { TransportMeter.DestinationTag, destination },
                    { MoveResultTag, moved >= batchSize ? MoveResult.BatchFull : MoveResult.Drained }
                };
                moveDuration.Record(duration.TotalSeconds, tags);
            }

            if (lag.Enabled)
            {
                lag.Record(lagAfterMove.TotalSeconds, new TagList { { TransportMeter.DestinationTag, destination } });
            }

            if (moved > 0 && movedMessages.Enabled)
            {
                movedMessages.Add(moved, new TagList { { TransportMeter.DestinationTag, destination } });
            }
        }

        public void MoverLockNotAcquired(TimeSpan duration)
        {
            if (!moveDuration.Enabled)
            {
                return;
            }

            var tags = new TagList
            {
                { TransportMeter.DestinationTag, destination },
                { MoveResultTag, MoveResult.LockNotAcquired }
            };
            moveDuration.Record(duration.TotalSeconds, tags);
        }

        public void MoveFailed(TimeSpan duration, Exception exception)
        {
            if (!moveDuration.Enabled)
            {
                return;
            }

            var tags = new TagList
            {
                { TransportMeter.DestinationTag, destination },
                { TransportMeter.ErrorTypeTag, exception.GetType().FullName }
            };
            moveDuration.Record(duration.TotalSeconds, tags);
        }

        public const string MoveDurationName = TransportMeter.InstrumentPrefix + "delayed_delivery.move.duration";
        public const string LagName = TransportMeter.InstrumentPrefix + "delayed_delivery.lag";
        public const string MovedMessagesName = TransportMeter.InstrumentPrefix + "delayed_delivery.moved_messages";
        public const string MoveResultTag = TransportMeter.TagPrefix + "delayed_delivery.move.result";

        public static readonly double[] MoveDurationBuckets = [0.005, 0.01, 0.025, 0.05, 0.075, 0.1, 0.25, 0.5, 0.75, 1, 2.5, 5, 7.5, 10];

        // The zero boundary separates moves that left no due message from moves that fell behind
        public static readonly double[] LagBuckets = [0, 0.01, 0.05, 0.1, 0.25, 0.5, 1, 2.5, 5, 10, 30, 60, 120, 300, 600, 1800, 3600];

        readonly string destination;
        readonly int batchSize;
        readonly Histogram<double> moveDuration;
        readonly Histogram<double> lag;
        readonly Counter<long> movedMessages;
    }

    static class MoveResult
    {
        public const string Drained = "drained";
        public const string BatchFull = "batch_full";
        public const string LockNotAcquired = "lock_not_acquired";
    }
}
