namespace NServiceBus.Transport.SqlServer.UnitTests.Receiving;

using System;
using System.Diagnostics.Metrics;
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
    public void WhenAReceiveFromTheHighestReceivedRowVersionReturnsARow_ThenItsDurationIsRecorded()
    {
        cursor.Received(cursor.GetAnchor(), 10, TimeSpan.FromMilliseconds(3));

        Assert.Multiple(() =>
        {
            Assert.That(recorder.Recorded(ReceiveDuration, (QueueTag, "queue"), (AnchorTag, "highest_received"), (ResultTag, "message")).Select(m => m.Value),
                Is.EqualTo(new[] { 0.003 }).Within(0.00001));
            Assert.That(recorder.Sum(StrandedMessages), Is.Zero);
        });
    }

    [Test]
    public void WhenAReceiveReturnsNoRow_ThenAnEmptyReceiveIsRecorded()
    {
        cursor.Received(cursor.GetAnchor(), null);

        Assert.That(recorder.Recorded(ReceiveDuration, (QueueTag, "queue"), (AnchorTag, "highest_received"), (ResultTag, "empty")), Has.Count.EqualTo(1));
    }

    [Test]
    public void WhenASweepReceivesARowBehindTheHighestReceivedRowVersion_ThenAStrandedMessageIsCountedWithTheTrigger()
    {
        cursor.ReceivedRow(10);
        cursor.RescanFrom(7);

        cursor.Received(cursor.GetAnchor(), 7);

        Assert.Multiple(() =>
        {
            Assert.That(recorder.Recorded(ReceiveDuration, (AnchorTag, "sweep"), (ResultTag, "message")), Has.Count.EqualTo(1));
            Assert.That(recorder.Sum(StrandedMessages, (QueueTag, "queue"), (TriggerTag, "rollback")), Is.EqualTo(1));
        });
    }

    [Test]
    public void WhenAPeekSweepFindsAStrandedRow_ThenItIsCountedForThePeek()
    {
        cursor.ReceivedRow(10);
        cursor.ApplyPeekResult(4);

        cursor.Received(cursor.GetAnchor(), 4);

        Assert.That(recorder.Sum(StrandedMessages, (TriggerTag, "peek")), Is.EqualTo(1));
    }

    [Test]
    public void WhenAHeadSweepFindsAStrandedRow_ThenItIsCountedForTheHeadSweep()
    {
        cursor.ReceivedRow(10);
        cursor.SweepFromHead();

        cursor.Received(cursor.GetAnchor(), 2);

        Assert.That(recorder.Sum(StrandedMessages, (TriggerTag, "head_sweep_interval")), Is.EqualTo(1));
    }

    [Test]
    public void WhenALowerSweepIsRequested_ThenItsTriggerOwnsTheStrandedRows()
    {
        cursor.ReceivedRow(10);
        cursor.ApplyPeekResult(8);
        cursor.RescanFrom(5);

        cursor.Received(cursor.GetAnchor(), 5);

        Assert.Multiple(() =>
        {
            Assert.That(recorder.Sum(StrandedMessages, (TriggerTag, "rollback")), Is.EqualTo(1));
            Assert.That(recorder.Sum(StrandedMessages, (TriggerTag, "peek")), Is.Zero);
        });
    }

    [Test]
    public void WhenAHigherSweepIsRequested_ThenTheTriggerThatSetTheAnchorOwnsTheStrandedRows()
    {
        cursor.ReceivedRow(10);
        cursor.SweepFromHead();
        cursor.RescanFrom(7); // does not lower the anchor below the head

        cursor.Received(cursor.GetAnchor(), 6);

        Assert.Multiple(() =>
        {
            Assert.That(recorder.Sum(StrandedMessages, (TriggerTag, "head_sweep_interval")), Is.EqualTo(1));
            Assert.That(recorder.Sum(StrandedMessages, (TriggerTag, "rollback")), Is.Zero);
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
            Assert.That(recorder.Recorded(ReceiveDuration, (AnchorTag, "sweep"), (ResultTag, "message")), Has.Count.EqualTo(1));
            Assert.That(recorder.Sum(StrandedMessages), Is.Zero);
        });
    }

    [Test]
    public void WhenASweepReceivesNoRow_ThenAnEmptySweepReceiveIsRecorded()
    {
        cursor.ReceivedRow(10);
        cursor.SweepFromHead();

        cursor.Received(cursor.GetAnchor(), null);

        Assert.That(recorder.Recorded(ReceiveDuration, (AnchorTag, "sweep"), (ResultTag, "empty")), Has.Count.EqualTo(1));
    }

    [Test]
    public void WhenASweepReceiveReturnsAfterAnotherSweepWasRequested_ThenItIsRecordedAsASweepReceiveWithoutAStrandedMessage()
    {
        cursor.ReceivedRow(10);
        cursor.RescanFrom(7);
        var anchor = cursor.GetAnchor();
        cursor.RescanFrom(5); // a newer sweep request while the receive runs

        cursor.Received(anchor, 7);

        Assert.Multiple(() =>
        {
            Assert.That(recorder.Recorded(ReceiveDuration, (AnchorTag, "sweep")), Has.Count.EqualTo(1));
            Assert.That(recorder.Sum(StrandedMessages), Is.Zero);
        });
    }

    [Test]
    public void WhenTheSweepEndsWhileAReceiveRuns_ThenTheReceiveIsRecordedForTheSweepAnchorItSoughtFrom()
    {
        cursor.ReceivedRow(10);
        cursor.RescanFrom(7);
        var anchor = cursor.GetAnchor();
        cursor.Received(cursor.GetAnchor(), null); // another sweep receive finds nothing, so the sweep ends

        cursor.Received(anchor, 11);

        Assert.Multiple(() =>
        {
            Assert.That(recorder.Recorded(ReceiveDuration, (AnchorTag, "sweep")), Has.Count.EqualTo(2));
            Assert.That(recorder.Recorded(ReceiveDuration, (AnchorTag, "highest_received")), Has.Count.EqualTo(1));
        });
    }

    [Test]
    public void WhenAnchoringIsDisabled_ThenReceivesHaveNoAnchorAndNoSweepIsRecorded()
    {
        var disabledCursor = new ReceiveCursor(anchoringEnabled: false, new ReceiveMetrics(recorder.Meter, anchoringEnabled: false), "queue");

        disabledCursor.ReceivedRow(10);
        disabledCursor.RescanFrom(7);
        disabledCursor.ApplyPeekResult(4);
        disabledCursor.SweepFromHead();
        disabledCursor.Received(disabledCursor.GetAnchor(), null);

        Assert.Multiple(() =>
        {
            Assert.That(recorder.Recorded(ReceiveDuration).Select(m => m.Tags[AnchorTag]).Distinct(), Is.EqualTo(new[] { "none" }));
            Assert.That(recorder.Recorded(SweepRequests), Is.Empty);
            Assert.That(recorder.Recorded(StrandedMessages), Is.Empty);
        });
    }

    [Test]
    public void WhenMeasurementsAreRecorded_ThenEachInstrumentHasExactlyItsTagKeysAndAllowedValues()
    {
        cursor.Received(cursor.GetAnchor(), null);
        cursor.ReceivedRow(10);
        cursor.RescanFrom(7);
        cursor.ApplyPeekResult(4);
        cursor.SweepFromHead();
        cursor.Received(cursor.GetAnchor(), 2);
        cursor.Received(cursor.GetAnchor(), null);

        Assert.Multiple(() =>
        {
            AssertTags(ReceiveDuration, [QueueTag, AnchorTag, ResultTag]);
            AssertTags(SweepRequests, [QueueTag, TriggerTag]);
            AssertTags(StrandedMessages, [QueueTag, TriggerTag]);
            Assert.That(recorder.Recorded(ReceiveDuration).Select(m => m.Tags[AnchorTag]).Distinct(), Is.SubsetOf(new[] { "sweep", "highest_received", "none" }));
            Assert.That(recorder.Recorded(ReceiveDuration).Select(m => m.Tags[ResultTag]).Distinct(), Is.SubsetOf(new[] { "message", "empty" }));
            Assert.That(recorder.Recorded(SweepRequests).Concat(recorder.Recorded(StrandedMessages)).Select(m => m.Tags[TriggerTag]).Distinct(),
                Is.SubsetOf(new[] { "rollback", "peek", "head_sweep_interval" }));
        });
    }

    [Test]
    public void WhenCreated_ThenTheInstrumentsHaveTheirTypesUnitsAndBuckets()
    {
        var duration = recorder.Instrument(ReceiveDuration);

        Assert.Multiple(() =>
        {
            Assert.That(duration, Is.InstanceOf<Histogram<double>>());
            Assert.That(duration.Unit, Is.EqualTo("s"));
            Assert.That(((Histogram<double>)duration).Advice?.HistogramBucketBoundaries, Is.EqualTo(new[] { 0.001, 0.005, 0.01, 0.05, 0.1, 0.5, 1, 5, 10 }));
            Assert.That(recorder.Instrument(SweepRequests), Is.InstanceOf<Counter<long>>().With.Property(nameof(Instrument.Unit)).EqualTo("{request}"));
            Assert.That(recorder.Instrument(StrandedMessages), Is.InstanceOf<Counter<long>>().With.Property(nameof(Instrument.Unit)).EqualTo("{message}"));
        });
    }

    [Test]
    public void WhenAReceiverIsCreatedWithAnchoring_ThenEachSweepCounterRecordsZeroOnceForEachTrigger()
    {
        new ReceiveMetrics(recorder.Meter, anchoringEnabled: true).ReceiverCreated("seeded");

        Assert.Multiple(() =>
        {
            foreach (var counter in new[] { SweepRequests, StrandedMessages })
            {
                var seeded = recorder.Recorded(counter, (QueueTag, "seeded"));
                Assert.That(seeded.Select(m => m.Tags[TriggerTag]), Is.EquivalentTo(new[] { "rollback", "peek", "head_sweep_interval" }), counter);
                Assert.That(seeded.Select(m => m.Value), Is.All.Zero, counter);
                Assert.That(seeded.Select(m => m.Tags.Keys.Order()), Is.All.EqualTo(new[] { QueueTag, TriggerTag }.Order()), counter);
            }
            Assert.That(recorder.Recorded(ReceiveDuration), Is.Empty, "histograms are not seeded");
        });
    }

    [Test]
    public void WhenAReceiverIsCreatedWithoutAnchoring_ThenNothingIsSeeded()
    {
        new ReceiveMetrics(recorder.Meter, anchoringEnabled: false).ReceiverCreated("seeded");

        Assert.That(recorder.Measurements, Is.Empty);
    }

    [Test]
    public void WhenMeasurementsAreRecorded_ThenTheyUseTheSqlServerMeter()
    {
        cursor.ReceivedRow(10);
        cursor.RescanFrom(7);

        Assert.That(recorder.Measurements.Select(measurement => measurement.Meter).Distinct(), Is.EqualTo(new[] { "NServiceBus.Transport.SqlServer" }));
    }

    void AssertTags(string instrument, string[] expectedKeys)
    {
        var recorded = recorder.Recorded(instrument);
        Assert.That(recorded, Is.Not.Empty, instrument);
        Assert.That(recorded.Select(m => m.Tags.Keys.Order()), Is.All.EqualTo(expectedKeys.Order()), instrument);
    }

    [SetUp]
    public void SetUp()
    {
        recorder = new MetricsRecorder();
        cursor = new ReceiveCursor(anchoringEnabled: true, new ReceiveMetrics(recorder.Meter, anchoringEnabled: true), "queue");
    }

    [TearDown]
    public void TearDown() => recorder.Dispose();

    MetricsRecorder recorder;
    ReceiveCursor cursor;

    const string ReceiveDuration = "nservicebus.transport.sqlserver.receive.duration";
    const string SweepRequests = "nservicebus.transport.sqlserver.sweep.requests";
    const string StrandedMessages = "nservicebus.transport.sqlserver.sweep.stranded_messages";
    const string QueueTag = "messaging.destination.name";
    const string AnchorTag = "nservicebus.transport.sql.receive.anchor";
    const string ResultTag = "nservicebus.transport.sql.receive.result";
    const string TriggerTag = "nservicebus.transport.sql.sweep.trigger";
}
