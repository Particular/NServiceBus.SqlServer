namespace NServiceBus.Transport.Sql.Shared
{
    using System;
    using System.Diagnostics;
    using System.Diagnostics.Metrics;

    /// <summary>
    /// Records how long moves of due delayed messages take, whether this instance held the mover lock, and how far behind the mover is.
    /// </summary>
    sealed class DelayedDeliveryMetrics
    {
        /// <param name="meter">The transport's meter.</param>
        /// <param name="destination">The input queue that due delayed messages move to.</param>
        public DelayedDeliveryMetrics(Meter meter, string destination)
        {
            this.destination = destination;

            moveDuration = meter.CreateHistogram(MoveDurationName, "s",
                "Duration of attempts to move due delayed messages to the input queue.",
                advice: new InstrumentAdvice<double> { HistogramBucketBoundaries = MoveDurationBuckets });
            lag = meter.CreateHistogram(LagName, "s",
                "Time that the earliest due delayed message left in the table had been due when a move completed. Zero when no due message is left.",
                advice: new InstrumentAdvice<double> { HistogramBucketBoundaries = LagBuckets });
        }

        public void MoveCompleted(TimeSpan duration, TimeSpan lagAfterMove)
        {
            if (moveDuration.Enabled)
            {
                var tags = new TagList
                {
                    { TransportMeter.DestinationTag, destination },
                    { MoveResultTag, "completed" }
                };
                moveDuration.Record(duration.TotalSeconds, tags);
            }

            if (lag.Enabled)
            {
                lag.Record(lagAfterMove.TotalSeconds, new TagList { { TransportMeter.DestinationTag, destination } });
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
                { MoveResultTag, "lock_not_acquired" }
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
                { ErrorTypeTag, exception.GetType().FullName }
            };
            moveDuration.Record(duration.TotalSeconds, tags);
        }

        public const string MoveDurationName = TransportMeter.InstrumentPrefix + "delayed_delivery.move.duration";
        public const string LagName = TransportMeter.InstrumentPrefix + "delayed_delivery.lag";
        public const string MoveResultTag = TransportMeter.InstrumentPrefix + "delayed_delivery.move.result";
        public const string ErrorTypeTag = "error.type";

        static readonly double[] MoveDurationBuckets = [0.005, 0.01, 0.025, 0.05, 0.075, 0.1, 0.25, 0.5, 0.75, 1, 2.5, 5, 7.5, 10];

        // The zero boundary separates moves that left no due message from moves that fell behind
        static readonly double[] LagBuckets = [0, 0.01, 0.05, 0.1, 0.25, 0.5, 1, 2.5, 5, 10, 30, 60, 120, 300];

        readonly string destination;
        readonly Histogram<double> moveDuration;
        readonly Histogram<double> lag;
    }
}
