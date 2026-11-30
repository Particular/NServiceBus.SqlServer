namespace NServiceBus.Transport.SqlServer.UnitTests;

using System;
using System.Collections.Generic;
using System.Diagnostics.Metrics;
using System.Linq;
using Sql.Shared;

/// <summary>
/// Records only the measurements of its own <see cref="TransportMeter"/>, so tests that run in parallel do not see each other's.
/// </summary>
sealed class MetricsRecorder : IMeterFactory
{
    public MetricsRecorder(IEnumerable<KeyValuePair<string, object>> meterTags = null)
    {
        transportMeter = new TransportMeter(this, meterTags);

        listener.InstrumentPublished = (instrument, meterListener) =>
        {
            if (instrument.Meter.Scope == this)
            {
                lock (instruments)
                {
                    instruments[instrument.Name] = instrument;
                }
                meterListener.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback<long>((instrument, value, tags, _) => Add(instrument, value, tags));
        listener.SetMeasurementEventCallback<double>((instrument, value, tags, _) => Add(instrument, value, tags));
        listener.Start();
    }

    public Meter Meter => transportMeter.Meter;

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

    public Instrument Instrument(string name)
    {
        lock (instruments)
        {
            return instruments[name];
        }
    }

    public IReadOnlyList<RecordedMeasurement> Recorded(string instrumentName, params (string Key, object Value)[] tags) =>
        [.. Measurements.Where(measurement => measurement.Instrument == instrumentName && tags.All(tag => measurement.Tags.TryGetValue(tag.Key, out var value) && Equals(value, tag.Value)))];

    public double Sum(string instrumentName, params (string Key, object Value)[] tags) =>
        Recorded(instrumentName, tags).Sum(measurement => measurement.Value);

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

    void Add(Instrument instrument, double value, ReadOnlySpan<KeyValuePair<string, object>> tags)
    {
        var recorded = new RecordedMeasurement(instrument.Meter.Name, instrument.Name, value, tags.ToArray().ToDictionary(tag => tag.Key, tag => tag.Value));
        lock (measurements)
        {
            measurements.Add(recorded);
        }
    }

    readonly TransportMeter transportMeter;
    readonly MeterListener listener = new();
    readonly List<RecordedMeasurement> measurements = [];
    readonly Dictionary<string, Instrument> instruments = [];
    Meter meter;

    public record RecordedMeasurement(string Meter, string Instrument, double Value, IReadOnlyDictionary<string, object> Tags);
}
