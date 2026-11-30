namespace NServiceBus.Transport.SqlServer.UnitTests.Receiving;

using System;
using System.Collections.Generic;
using System.Diagnostics.Metrics;
using System.Linq;
using Sql.Shared;

/// <summary>
/// Records only the measurements of its own <see cref="ReceiveMetrics"/>, so tests that run in parallel do not see each other's.
/// </summary>
sealed class ReceiveMetricsRecorder : IMeterFactory
{
    public ReceiveMetricsRecorder()
    {
        Metrics = new ReceiveMetrics(this);

        listener.InstrumentPublished = (instrument, meterListener) =>
        {
            if (instrument.Meter.Scope == this)
            {
                meterListener.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback<long>((instrument, value, tags, _) =>
        {
            var recorded = new RecordedMeasurement(instrument.Meter.Name, instrument.Name, value, tags.ToArray().ToDictionary(tag => tag.Key, tag => tag.Value));
            lock (measurements)
            {
                measurements.Add(recorded);
            }
        });
        listener.Start();
    }

    public ReceiveMetrics Metrics { get; }

    public IReadOnlyList<RecordedMeasurement> Measurements
    {
        get
        {
            lock (measurements)
            {
                return [.. measurements];
            }
        }
    }

    public long Sum(string instrumentName, params (string Key, object Value)[] tags) =>
        Measurements
            .Where(measurement => measurement.Instrument == instrumentName && tags.All(tag => measurement.Tags.TryGetValue(tag.Key, out var value) && Equals(value, tag.Value)))
            .Sum(measurement => measurement.Value);

    public Meter Create(MeterOptions options)
    {
        options.Scope = this;
        meter = new Meter(options);
        return meter;
    }

    public void Dispose()
    {
        listener.Dispose();
        meter?.Dispose();
    }

    readonly MeterListener listener = new();
    readonly List<RecordedMeasurement> measurements = [];
    Meter meter;

    public record RecordedMeasurement(string Meter, string Instrument, long Value, IReadOnlyDictionary<string, object> Tags);
}
