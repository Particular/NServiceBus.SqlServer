namespace NServiceBus.Transport.SqlServer.UnitTests.DelayedDelivery;

using System;
using System.Diagnostics.Metrics;
using System.Linq;
using NUnit.Framework;
using Sql.Shared;

public class DelayedDeliveryMetricsTests
{
    [Test]
    public void WhenAMoveTakesFewerMessagesThanTheBatchSize_ThenItIsRecordedAsDrained()
    {
        metrics.MoveCompleted(TimeSpan.FromMilliseconds(40), 3, TimeSpan.FromSeconds(3));

        Assert.Multiple(() =>
        {
            Assert.That(recorder.Recorded(MoveDuration, (DestinationTag, "input"), (ResultTag, "drained")).Select(m => m.Value), Is.EqualTo(new[] { 0.04 }).Within(0.0001));
            Assert.That(recorder.Recorded(Lag, (DestinationTag, "input")).Select(m => m.Value), Is.EqualTo(new[] { 3.0 }));
            Assert.That(recorder.Recorded(MovedMessages, (DestinationTag, "input")).Select(m => m.Value), Is.EqualTo(new[] { 3.0 }));
        });
    }

    [Test]
    public void WhenAMoveTakesAFullBatch_ThenItIsRecordedAsBatchFull()
    {
        metrics.MoveCompleted(TimeSpan.FromMilliseconds(40), BatchSize, TimeSpan.FromSeconds(1));

        Assert.Multiple(() =>
        {
            Assert.That(recorder.Recorded(MoveDuration, (ResultTag, "batch_full")), Has.Count.EqualTo(1));
            Assert.That(recorder.Recorded(MoveDuration, (ResultTag, "drained")), Is.Empty);
            Assert.That(recorder.Sum(MovedMessages), Is.EqualTo(BatchSize));
        });
    }

    [Test]
    public void WhenAMoveTakesNoMessage_ThenNoMovedMessagesAreCounted()
    {
        metrics.MoveCompleted(TimeSpan.FromMilliseconds(40), 0, TimeSpan.Zero);

        Assert.Multiple(() =>
        {
            Assert.That(recorder.Recorded(MoveDuration, (ResultTag, "drained")), Has.Count.EqualTo(1));
            Assert.That(recorder.Recorded(MovedMessages), Is.Empty);
        });
    }

    [Test]
    public void WhenAMoveLeavesNoDueMessage_ThenAZeroLagIsRecorded()
    {
        metrics.MoveCompleted(TimeSpan.FromMilliseconds(40), 1, TimeSpan.Zero);

        Assert.That(recorder.Recorded(Lag).Select(m => m.Value), Is.EqualTo(new[] { 0.0 }));
    }

    [Test]
    public void WhenTheMoverLockIsNotAcquired_ThenTheDurationIsRecordedWithoutALag()
    {
        metrics.MoverLockNotAcquired(TimeSpan.FromMilliseconds(5));

        Assert.Multiple(() =>
        {
            Assert.That(recorder.Recorded(MoveDuration, (DestinationTag, "input"), (ResultTag, "lock_not_acquired")), Has.Count.EqualTo(1));
            Assert.That(recorder.Recorded(Lag), Is.Empty);
            Assert.That(recorder.Recorded(MovedMessages), Is.Empty);
        });
    }

    [Test]
    public void WhenAMoveFails_ThenTheDurationIsRecordedWithOnlyTheDestinationAndTheErrorType()
    {
        metrics.MoveFailed(TimeSpan.FromMilliseconds(5), new TimeoutException());

        var recorded = recorder.Recorded(MoveDuration, (DestinationTag, "input"), ("error.type", "System.TimeoutException"));
        Assert.Multiple(() =>
        {
            Assert.That(recorded, Has.Count.EqualTo(1));
            Assert.That(recorded.Single().Tags.Keys.Order(), Is.EqualTo(new[] { DestinationTag, "error.type" }.Order()));
            Assert.That(recorder.Recorded(Lag), Is.Empty);
        });
    }

    [Test]
    public void WhenMovesComplete_ThenEachInstrumentHasExactlyItsTagKeysAndAllowedValues()
    {
        metrics.MoveCompleted(TimeSpan.FromMilliseconds(40), 3, TimeSpan.Zero);
        metrics.MoveCompleted(TimeSpan.FromMilliseconds(40), BatchSize, TimeSpan.FromSeconds(1));
        metrics.MoverLockNotAcquired(TimeSpan.FromMilliseconds(5));

        Assert.Multiple(() =>
        {
            Assert.That(recorder.Recorded(MoveDuration).Select(m => m.Tags.Keys.Order()), Is.All.EqualTo(new[] { DestinationTag, ResultTag }.Order()));
            Assert.That(recorder.Recorded(MoveDuration).Select(m => m.Tags[ResultTag]), Is.EquivalentTo(new[] { "drained", "batch_full", "lock_not_acquired" }));
            Assert.That(recorder.Recorded(Lag), Has.Count.EqualTo(2));
            Assert.That(recorder.Recorded(MovedMessages), Has.Count.EqualTo(2));
            Assert.That(recorder.Recorded(Lag).Select(m => m.Tags.Keys.Single()), Is.All.EqualTo(DestinationTag));
            Assert.That(recorder.Recorded(MovedMessages).Select(m => m.Tags.Keys.Single()), Is.All.EqualTo(DestinationTag));
        });
    }

    [Test]
    public void WhenCreated_ThenTheInstrumentsHaveTheirTypesUnitsAndBuckets()
    {
        Assert.Multiple(() =>
        {
            Assert.That(((Histogram<double>)recorder.Instrument(MoveDuration)).Advice?.HistogramBucketBoundaries,
                Is.EqualTo(new[] { 0.005, 0.01, 0.025, 0.05, 0.075, 0.1, 0.25, 0.5, 0.75, 1, 2.5, 5, 7.5, 10 }));
            Assert.That(((Histogram<double>)recorder.Instrument(Lag)).Advice?.HistogramBucketBoundaries,
                Is.EqualTo(new[] { 0, 0.01, 0.05, 0.1, 0.25, 0.5, 1, 2.5, 5, 10, 30, 60, 120, 300, 600, 1800, 3600 }));
            Assert.That(recorder.Instrument(MoveDuration).Unit, Is.EqualTo("s"));
            Assert.That(recorder.Instrument(Lag).Unit, Is.EqualTo("s"));
            Assert.That(recorder.Instrument(MovedMessages), Is.InstanceOf<Counter<long>>().With.Property(nameof(Instrument.Unit)).EqualTo("{message}"));
        });
    }

    [Test]
    public void WhenSeedingIsEnabled_ThenTheMovedMessagesCounterRecordsZeroOnce()
    {
        using var seededRecorder = new MetricsRecorder();

        _ = new DelayedDeliveryMetrics(seededRecorder.Meter, "input", BatchSize, seedCounters: true);

        Assert.Multiple(() =>
        {
            Assert.That(seededRecorder.Recorded(MovedMessages, (DestinationTag, "input")).Select(m => m.Value), Is.EqualTo(new[] { 0.0 }));
            Assert.That(seededRecorder.Recorded(MoveDuration), Is.Empty, "histograms are not seeded");
            Assert.That(seededRecorder.Recorded(Lag), Is.Empty, "histograms are not seeded");
        });
    }

    [Test]
    public void WhenSeedingIsDisabled_ThenNothingIsRecordedAtCreation() =>
        Assert.That(recorder.Measurements, Is.Empty);

    [Test]
    public void WhenMeasurementsAreRecorded_ThenTheyUseTheSqlServerMeter()
    {
        metrics.MoveCompleted(TimeSpan.FromMilliseconds(40), 1, TimeSpan.Zero);

        Assert.That(recorder.Measurements.Select(measurement => measurement.Meter).Distinct(), Is.EqualTo(new[] { "NServiceBus.Transport.SqlServer" }));
    }

    [SetUp]
    public void SetUp()
    {
        recorder = new MetricsRecorder();
        metrics = new DelayedDeliveryMetrics(recorder.Meter, "input", BatchSize);
    }

    [TearDown]
    public void TearDown() => recorder.Dispose();

    MetricsRecorder recorder;
    DelayedDeliveryMetrics metrics;

    const int BatchSize = 50;
    const string MoveDuration = "nservicebus.transport.sqlserver.delayed_delivery.move.duration";
    const string Lag = "nservicebus.transport.sqlserver.delayed_delivery.lag";
    const string MovedMessages = "nservicebus.transport.sqlserver.delayed_delivery.moved_messages";
    const string DestinationTag = "messaging.destination.name";
    const string ResultTag = "nservicebus.transport.sql.delayed_delivery.move.result";
}
