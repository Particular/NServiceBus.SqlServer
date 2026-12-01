namespace NServiceBus.Transport.SqlServer.UnitTests;

using NUnit.Framework;

public class TransportMeterTests
{
    [Test]
    public void WhenCreated_ThenTheMeterHasTheSqlServerNameAndTheStableVersion()
    {
        using var recorder = new MetricsRecorder();

        Assert.Multiple(() =>
        {
            Assert.That(recorder.Meter.Name, Is.EqualTo("NServiceBus.Transport.SqlServer"));
            Assert.That(recorder.Meter.Version, Is.EqualTo("1.0.0"));
        });
    }
}
