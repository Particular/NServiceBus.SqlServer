namespace NServiceBus.Transport.SqlServer.UnitTests.Receiving;

using System.Linq;
using Sql.Shared;
using NUnit.Framework;

public class ReceiveCursorMetricsTests
{
    [Test]
    public void WhenARowBehindTheAnchorRollsBack_ThenARollbackSweepIsCounted()
    {
        cursor.ReceivedRow(10);

        cursor.RescanFrom(7);

        Assert.That(recorder.Sum(SweepRequests, (QueueTag, "queue"), (TriggerTag, "rollback")), Is.EqualTo(1));
    }

    [Test]
    public void WhenARowPastTheAnchorRollsBack_ThenNoSweepIsCounted()
    {
        cursor.ReceivedRow(5);

        cursor.RescanFrom(10);

        Assert.That(recorder.Sum(SweepRequests), Is.Zero);
    }

    [Test]
    public void WhenAPeekFindsARowBehindTheAnchor_ThenAPeekSweepIsCounted()
    {
        cursor.ReceivedRow(10);

        cursor.ApplyPeekResult(4);

        Assert.That(recorder.Sum(SweepRequests, (QueueTag, "queue"), (TriggerTag, "peek")), Is.EqualTo(1));
    }

    [Test]
    public void WhenAPeekFindsARowPastTheAnchor_ThenNoSweepIsCounted()
    {
        cursor.ApplyPeekResult(20);

        Assert.That(recorder.Sum(SweepRequests), Is.Zero);
    }

    [Test]
    public void WhenTheHeadIsSweptAfterARowWasReceived_ThenAHeadSweepIntervalSweepIsCounted()
    {
        cursor.ReceivedRow(10);

        cursor.SweepFromHead();

        Assert.That(recorder.Sum(SweepRequests, (QueueTag, "queue"), (TriggerTag, "head_sweep_interval")), Is.EqualTo(1));
    }

    [Test]
    public void WhenTheHeadIsSweptBeforeAnyRowWasReceived_ThenNoSweepIsCounted()
    {
        cursor.SweepFromHead();

        Assert.That(recorder.Sum(SweepRequests), Is.Zero);
    }

    [Test]
    public void WhenAReceiveFromTheHighestReceivedRowVersionReturnsARow_ThenAMessageAttemptIsCounted()
    {
        cursor.Received(cursor.GetAnchor(), 10);

        Assert.Multiple(() =>
        {
            Assert.That(recorder.Sum(ReceiveAttempts, (QueueTag, "queue"), (AnchorTag, "highest_received"), (ResultTag, "message")), Is.EqualTo(1));
            Assert.That(recorder.Sum(StrandedMessages), Is.Zero);
        });
    }

    [Test]
    public void WhenAReceiveReturnsNoRow_ThenAnEmptyAttemptIsCounted()
    {
        cursor.Received(cursor.GetAnchor(), null);

        Assert.That(recorder.Sum(ReceiveAttempts, (QueueTag, "queue"), (AnchorTag, "highest_received"), (ResultTag, "empty")), Is.EqualTo(1));
    }

    [Test]
    public void WhenASweepReceivesARowBehindTheHighestReceivedRowVersion_ThenAStrandedMessageIsCounted()
    {
        cursor.ReceivedRow(10);
        cursor.RescanFrom(7);

        cursor.Received(cursor.GetAnchor(), 7);

        Assert.Multiple(() =>
        {
            Assert.That(recorder.Sum(ReceiveAttempts, (AnchorTag, "sweep"), (ResultTag, "message")), Is.EqualTo(1));
            Assert.That(recorder.Sum(StrandedMessages, (QueueTag, "queue")), Is.EqualTo(1));
        });
    }

    [Test]
    public void WhenASweepReceivesARowPastTheHighestReceivedRowVersion_ThenNoStrandedMessageIsCounted()
    {
        cursor.ReceivedRow(10);
        cursor.SweepFromHead();

        cursor.Received(cursor.GetAnchor(), 11);

        Assert.Multiple(() =>
        {
            Assert.That(recorder.Sum(ReceiveAttempts, (AnchorTag, "sweep"), (ResultTag, "message")), Is.EqualTo(1));
            Assert.That(recorder.Sum(StrandedMessages), Is.Zero);
        });
    }

    [Test]
    public void WhenASweepReceivesNoRow_ThenAnEmptySweepAttemptIsCounted()
    {
        cursor.ReceivedRow(10);
        cursor.SweepFromHead();

        cursor.Received(cursor.GetAnchor(), null);

        Assert.That(recorder.Sum(ReceiveAttempts, (AnchorTag, "sweep"), (ResultTag, "empty")), Is.EqualTo(1));
    }

    [Test]
    public void WhenASweepReceiveReturnsAfterAnotherSweepWasRequested_ThenItIsNotCountedAsASweepReceive()
    {
        cursor.ReceivedRow(10);
        cursor.RescanFrom(7);
        var anchor = cursor.GetAnchor();
        cursor.RescanFrom(5); // a newer sweep request while the receive runs

        cursor.Received(anchor, 7);

        Assert.Multiple(() =>
        {
            Assert.That(recorder.Sum(ReceiveAttempts, (AnchorTag, "sweep")), Is.Zero);
            Assert.That(recorder.Sum(StrandedMessages), Is.Zero);
        });
    }

    [Test]
    public void WhenMeasurementsAreRecorded_ThenTheyUseTheSqlServerMeter()
    {
        cursor.ReceivedRow(10);
        cursor.RescanFrom(7);

        Assert.That(recorder.Measurements.Select(measurement => measurement.Meter).Distinct(), Is.EqualTo(new[] { "NServiceBus.Transport.SqlServer" }));
    }

    [SetUp]
    public void SetUp()
    {
        recorder = new MetricsRecorder();
        cursor = new ReceiveCursor(anchoringEnabled: true, new ReceiveMetrics(recorder.Meter), "queue");
    }

    [TearDown]
    public void TearDown() => recorder.Dispose();

    MetricsRecorder recorder;
    ReceiveCursor cursor;

    const string ReceiveAttempts = "nservicebus.transport.sqlserver.receive.attempts";
    const string SweepRequests = "nservicebus.transport.sqlserver.sweep.requests";
    const string StrandedMessages = "nservicebus.transport.sqlserver.sweep.stranded_messages";
    const string QueueTag = "messaging.destination.name";
    const string AnchorTag = "nservicebus.transport.sqlserver.receive.anchor";
    const string ResultTag = "nservicebus.transport.sqlserver.receive.result";
    const string TriggerTag = "nservicebus.transport.sqlserver.sweep.trigger";
}
