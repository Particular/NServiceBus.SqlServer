namespace NServiceBus.Transport.PostgreSql.UnitTests;

using NUnit.Framework;
using Sql.Shared;

public class TransportMeterTests
{
    [Test]
    public void WhenNamed_ThenTheMeterAndInstrumentsUseThePostgreSqlPackageName() =>
        Assert.Multiple(() =>
        {
            Assert.That(TransportMeter.MeterName, Is.EqualTo("NServiceBus.Transport.PostgreSql"));
            Assert.That(ReceiveMetrics.ReceiveAttemptsName, Is.EqualTo("nservicebus.transport.postgresql.receive.attempts"));
            Assert.That(ReceiveMetrics.SweepRequestsName, Is.EqualTo("nservicebus.transport.postgresql.sweep.requests"));
            Assert.That(ReceiveMetrics.StrandedMessagesName, Is.EqualTo("nservicebus.transport.postgresql.sweep.stranded_messages"));
            Assert.That(ReceiveMetrics.ReceiveAnchorTag, Is.EqualTo("nservicebus.transport.postgresql.receive.anchor"));
            Assert.That(ReceiveMetrics.ReceiveResultTag, Is.EqualTo("nservicebus.transport.postgresql.receive.result"));
            Assert.That(ReceiveMetrics.SweepTriggerTag, Is.EqualTo("nservicebus.transport.postgresql.sweep.trigger"));
            Assert.That(DelayedDeliveryMetrics.MoveDurationName, Is.EqualTo("nservicebus.transport.postgresql.delayed_delivery.move.duration"));
            Assert.That(DelayedDeliveryMetrics.LagName, Is.EqualTo("nservicebus.transport.postgresql.delayed_delivery.lag"));
            Assert.That(DelayedDeliveryMetrics.MoveResultTag, Is.EqualTo("nservicebus.transport.postgresql.delayed_delivery.move.result"));
        });
}
