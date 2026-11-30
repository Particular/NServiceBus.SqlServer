namespace NServiceBus.Transport.Sql.Shared
{
    using System;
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
        public static TransportMeter Create(HostSettings hostSettings) =>
            new(hostSettings.ServiceProvider?.GetService(typeof(IMeterFactory)) as IMeterFactory);

        public TransportMeter(IMeterFactory meterFactory)
        {
            if (meterFactory is null)
            {
                Meter = new Meter(MeterName, MeterVersion);
                ownsMeter = true;
            }
            else
            {
                Meter = meterFactory.Create(MeterName, MeterVersion);
            }
        }

        public Meter Meter { get; }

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

        readonly bool ownsMeter;
    }
}
