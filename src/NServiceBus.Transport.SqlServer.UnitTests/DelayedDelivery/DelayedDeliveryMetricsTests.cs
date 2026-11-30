namespace NServiceBus.Transport.SqlServer.UnitTests.DelayedDelivery;

using System;
using System.Linq;
using NUnit.Framework;
using Sql.Shared;

public class DelayedDeliveryMetricsTests
{
    [Test]
    public void WhenAMoveCompletes_ThenItsDurationAndTheLagAreRecordedForTheInputQueue()
    {
        metrics.MoveCompleted(TimeSpan.FromMilliseconds(40), TimeSpan.FromSeconds(3));

        Assert.Multiple(() =>
        {
            Assert.That(recorder.Recorded(MoveDuration, (DestinationTag, "input"), (ResultTag, "completed")).Select(m => m.Value), Is.EqualTo(new[] { 0.04 }).Within(0.0001));
            Assert.That(recorder.Recorded(Lag, (DestinationTag, "input")).Select(m => m.Value), Is.EqualTo(new[] { 3.0 }));
        });
    }

    [Test]
    public void WhenAMoveLeavesNoDueMessage_ThenAZeroLagIsRecorded()
    {
        metrics.MoveCompleted(TimeSpan.FromMilliseconds(40), TimeSpan.Zero);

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
        });
    }

    [Test]
    public void WhenAMoveFails_ThenTheDurationIsRecordedWithTheErrorType()
    {
        metrics.MoveFailed(TimeSpan.FromMilliseconds(5), new TimeoutException());

        var recorded = recorder.Recorded(MoveDuration, (DestinationTag, "input"), ("error.type", "System.TimeoutException"));
        Assert.Multiple(() =>
        {
            Assert.That(recorded, Has.Count.EqualTo(1));
            Assert.That(recorded.Single().Tags, Does.Not.ContainKey(ResultTag));
            Assert.That(recorder.Recorded(Lag), Is.Empty);
        });
    }

    [Test]
    public void WhenMeasurementsAreRecorded_ThenTheyUseTheSqlServerMeter()
    {
        metrics.MoveCompleted(TimeSpan.FromMilliseconds(40), TimeSpan.Zero);

        Assert.That(recorder.Measurements.Select(measurement => measurement.Meter).Distinct(), Is.EqualTo(new[] { "NServiceBus.Transport.SqlServer" }));
    }

    [SetUp]
    public void SetUp()
    {
        recorder = new MetricsRecorder();
        metrics = new DelayedDeliveryMetrics(recorder.Meter, "input");
    }

    [TearDown]
    public void TearDown() => recorder.Dispose();

    MetricsRecorder recorder;
    DelayedDeliveryMetrics metrics;

    const string MoveDuration = "nservicebus.transport.sqlserver.delayed_delivery.move.duration";
    const string Lag = "nservicebus.transport.sqlserver.delayed_delivery.lag";
    const string DestinationTag = "messaging.destination.name";
    const string ResultTag = "nservicebus.transport.sqlserver.delayed_delivery.move.result";
}
