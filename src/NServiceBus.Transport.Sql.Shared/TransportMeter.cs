namespace NServiceBus.Transport.Sql.Shared
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics.Metrics;

    /// <summary>
    /// The meter that the transport's metrics are recorded on.
    /// </summary>
    /// <remarks>
    /// Each transport assembly supplies <see cref="MeterName"/> and <see cref="InstrumentPrefix"/>, so the names match its package.
    /// Tag keys start with <see cref="TagPrefix"/> in both transports, so one query covers both.
    /// </remarks>
    sealed partial class TransportMeter : IDisposable
    {
        /// <summary>
        /// Uses the endpoint's <see cref="IMeterFactory"/>. A raw transport without a service provider gets a meter that this instance owns.
        /// </summary>
        public static TransportMeter Create(HostSettings hostSettings, IEnumerable<KeyValuePair<string, object>> tags) =>
            new(hostSettings.ServiceProvider?.GetService(typeof(IMeterFactory)) as IMeterFactory, tags);

        /// <param name="meterFactory">The endpoint's meter factory, or <c>null</c> for a raw transport.</param>
        /// <param name="tags">Meter tags, exported as instrumentation scope attributes. See <see cref="ConfigurationTags"/>.</param>
        public TransportMeter(IMeterFactory meterFactory, IEnumerable<KeyValuePair<string, object>> tags = null)
        {
            var options = new MeterOptions(MeterName) { Version = MeterVersion, Tags = tags };
            if (meterFactory is null)
            {
                Meter = new Meter(options);
                ownsMeter = true;
            }
            else
            {
                Meter = meterFactory.Create(options);
            }
        }

        public Meter Meter { get; }

        /// <summary>
        /// The settings that operators tune with these metrics. They are fixed for the lifetime of the meter, so they add no series to a measurement.
        /// </summary>
        /// <param name="anchoringEnabled"><c>false</c> when the <c>Receiving.DisableAnchoring</c> switch is set.</param>
        /// <param name="headSweepInterval">The interval after the 1 second minimum is applied.</param>
        /// <param name="peekDelay">The delay between peeks of an empty queue.</param>
        /// <param name="delayedDeliveryBatchSize">The batch size the mover uses, or <c>null</c> when native delayed delivery is disabled.</param>
        /// <param name="independentMovers"><c>true</c> when the <c>DelayedDelivery.UseIndependentMovers</c> switch is set.</param>
        public static KeyValuePair<string, object>[] ConfigurationTags(bool anchoringEnabled, TimeSpan headSweepInterval, TimeSpan peekDelay,
            int? delayedDeliveryBatchSize, bool independentMovers)
        {
            KeyValuePair<string, object>[] receiveTags =
            [
                new(ReceiveAnchoringTag, anchoringEnabled ? "enabled" : "disabled"),
                new(HeadSweepIntervalTag, headSweepInterval.TotalSeconds),
                new(PeekDelayTag, peekDelay.TotalSeconds)
            ];

            KeyValuePair<string, object>[] tags = delayedDeliveryBatchSize is { } batchSize
                ?
                [
                    .. receiveTags,
                    new(DelayedDeliveryMoverTag, independentMovers ? "independent" : "single"),
                    new(DelayedDeliveryBatchSizeTag, batchSize)
                ]
                : receiveTags;

            // Sorted, because the .NET 10 DefaultMeterFactory can reuse a meter for unsorted tags that differ in one value (dotnet/runtime#132178)
            Array.Sort(tags, static (left, right) => string.CompareOrdinal(left.Key, right.Key));
            return tags;
        }

        public void Dispose()
        {
            if (ownsMeter)
            {
                Meter.Dispose();
            }
        }

        public const string MeterVersion = "0.1.0";
        public const string DestinationTag = "messaging.destination.name";
        public const string ErrorTypeTag = "error.type";
        public const string TagPrefix = "nservicebus.transport.sql.";
        public const string ReceiveAnchoringTag = TagPrefix + "receive.anchoring";
        public const string HeadSweepIntervalTag = TagPrefix + "head_sweep_interval";
        public const string PeekDelayTag = TagPrefix + "peek_delay";
        public const string DelayedDeliveryMoverTag = TagPrefix + "delayed_delivery.mover";
        public const string DelayedDeliveryBatchSizeTag = TagPrefix + "delayed_delivery.batch_size";

        readonly bool ownsMeter;
    }
}
