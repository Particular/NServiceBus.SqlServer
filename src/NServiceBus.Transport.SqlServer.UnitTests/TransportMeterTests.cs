namespace NServiceBus.Transport.SqlServer.UnitTests;

using System;
using System.Collections.Generic;
using System.Diagnostics.Metrics;
using System.Linq;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;
using Sql.Shared;

public class TransportMeterTests
{
    [Test]
    public void WhenNativeDelayedDeliveryIsUsed_ThenTheMeterTagsDescribeReceivingAndTheMover()
    {
        var tags = TransportMeter.ConfigurationTags(anchoringEnabled: true, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(1),
            delayedDeliveryBatchSize: 200, independentMovers: false);

        Assert.That(tags.ToDictionary(tag => tag.Key, tag => tag.Value), Is.EquivalentTo(new Dictionary<string, object>
        {
            ["nservicebus.transport.sql.receive.anchoring"] = "enabled",
            ["nservicebus.transport.sql.head_sweep_interval"] = 5.0,
            ["nservicebus.transport.sql.peek_delay"] = 1.0,
            ["nservicebus.transport.sql.delayed_delivery.mover"] = "single",
            ["nservicebus.transport.sql.delayed_delivery.batch_size"] = 200
        }));
    }

    [Test]
    public void WhenTheSwitchesAreSet_ThenTheMeterTagsShowThem()
    {
        var tags = TransportMeter.ConfigurationTags(anchoringEnabled: false, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(1),
            delayedDeliveryBatchSize: 100, independentMovers: true).ToDictionary(tag => tag.Key, tag => tag.Value);

        Assert.Multiple(() =>
        {
            Assert.That(tags["nservicebus.transport.sql.receive.anchoring"], Is.EqualTo("disabled"));
            Assert.That(tags["nservicebus.transport.sql.delayed_delivery.mover"], Is.EqualTo("independent"));
            Assert.That(tags["nservicebus.transport.sql.delayed_delivery.batch_size"], Is.EqualTo(100));
        });
    }

    [Test]
    public void WhenNativeDelayedDeliveryIsDisabled_ThenTheMeterTagsHaveNoMoverSettings()
    {
        var tags = TransportMeter.ConfigurationTags(anchoringEnabled: true, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(1),
            delayedDeliveryBatchSize: null, independentMovers: false);

        Assert.That(tags.Select(tag => tag.Key), Is.EquivalentTo(new[]
        {
            "nservicebus.transport.sql.receive.anchoring",
            "nservicebus.transport.sql.head_sweep_interval",
            "nservicebus.transport.sql.peek_delay"
        }));
    }

    [Test]
    public void WhenCreatedWithTags_ThenTheMeterCarriesThem()
    {
        using var recorder = new MetricsRecorder(TransportMeter.ConfigurationTags(true, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(1), 200, false));

        Assert.Multiple(() =>
        {
            Assert.That(recorder.Meter.Name, Is.EqualTo("NServiceBus.Transport.SqlServer"));
            Assert.That(recorder.Meter.Version, Is.EqualTo("0.1.0"));
            Assert.That(recorder.Meter.Tags, Does.Contain(new KeyValuePair<string, object>("nservicebus.transport.sql.receive.anchoring", "enabled")));
        });
    }

    [Test]
    public void WhenCreated_ThenTheMeterTagsAreSortedByKey()
    {
        var keys = TransportMeter.ConfigurationTags(true, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(1), 200, false).Select(tag => tag.Key).ToArray();

        Assert.That(keys, Is.EqualTo(keys.Order(StringComparer.Ordinal)));
    }

    [TestCaseSource(nameof(SettingsThatDifferInOneValue))]
    public void WhenTwoEndpointsInOneProcessHaveDifferentSettings_ThenTheDefaultMeterFactoryGivesThemDifferentMeters(KeyValuePair<string, object>[] otherSettings)
    {
        using var services = new ServiceCollection().AddMetrics().BuildServiceProvider();
        var meterFactory = services.GetRequiredService<IMeterFactory>();

        using var first = new TransportMeter(meterFactory, DefaultSettings());
        using var second = new TransportMeter(meterFactory, otherSettings);
        using var sameAsFirst = new TransportMeter(meterFactory, DefaultSettings());

        Assert.Multiple(() =>
        {
            Assert.That(second.Meter, Is.Not.SameAs(first.Meter));
            Assert.That(sameAsFirst.Meter, Is.SameAs(first.Meter));
        });
    }

    static KeyValuePair<string, object>[] DefaultSettings() =>
        TransportMeter.ConfigurationTags(true, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(1), 200, false);

    static IEnumerable<KeyValuePair<string, object>[]> SettingsThatDifferInOneValue()
    {
        yield return TransportMeter.ConfigurationTags(false, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(1), 200, false);
        yield return TransportMeter.ConfigurationTags(true, TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(1), 200, false);
        yield return TransportMeter.ConfigurationTags(true, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(2), 200, false);
        yield return TransportMeter.ConfigurationTags(true, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(1), 500, false);
        yield return TransportMeter.ConfigurationTags(true, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(1), 200, true);
    }
}
