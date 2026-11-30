namespace NServiceBus.Transport.PostgreSql.UnitTests;

using NUnit.Framework;
using Sql.Shared;

public class TransportMeterTests
{
    [Test]
    public void WhenNamed_ThenTheMeterAndInstrumentsUseThePostgreSqlPackageNameAndTheTagsAreShared() =>
        Assert.Multiple(() =>
        {
            Assert.That(TransportMeter.MeterName, Is.EqualTo("NServiceBus.Transport.PostgreSql"));
            Assert.That(ReceiveMetrics.ReceiveDurationName, Is.EqualTo("nservicebus.transport.postgresql.receive.duration"));
            Assert.That(ReceiveMetrics.SweepRequestsName, Is.EqualTo("nservicebus.transport.postgresql.sweep.requests"));
            Assert.That(ReceiveMetrics.StrandedMessagesName, Is.EqualTo("nservicebus.transport.postgresql.sweep.stranded_messages"));
            Assert.That(ReceiveMetrics.ReceiveAnchorTag, Is.EqualTo("nservicebus.transport.sql.receive.anchor"));
            Assert.That(ReceiveMetrics.ReceiveResultTag, Is.EqualTo("nservicebus.transport.sql.receive.result"));
            Assert.That(ReceiveMetrics.SweepTriggerTag, Is.EqualTo("nservicebus.transport.sql.sweep.trigger"));
            Assert.That(DelayedDeliveryMetrics.MoveDurationName, Is.EqualTo("nservicebus.transport.postgresql.delayed_delivery.move.duration"));
            Assert.That(DelayedDeliveryMetrics.LagName, Is.EqualTo("nservicebus.transport.postgresql.delayed_delivery.lag"));
            Assert.That(DelayedDeliveryMetrics.MovedMessagesName, Is.EqualTo("nservicebus.transport.postgresql.delayed_delivery.moved_messages"));
            Assert.That(DelayedDeliveryMetrics.MoveResultTag, Is.EqualTo("nservicebus.transport.sql.delayed_delivery.move.result"));
            Assert.That(TransportMeter.ReceiveAnchoringTag, Is.EqualTo("nservicebus.transport.sql.receive.anchoring"));
            Assert.That(TransportMeter.DelayedDeliveryBatchSizeTag, Is.EqualTo("nservicebus.transport.sql.delayed_delivery.batch_size"));
        });
}
