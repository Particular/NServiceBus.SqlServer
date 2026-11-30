namespace NServiceBus.Transport.PostgreSql.UnitTests;

using System;
using NUnit.Framework;

[NonParallelizable]
public class AppContextSwitchesTests
{
    [TearDown]
    public void ResetSwitches()
    {
        AppContext.SetSwitch(AppContextSwitches.UseIndependentDelayedMessageMoversSwitchName, false);
        AppContext.SetSwitch(AppContextSwitches.DisableReceiveAnchoringSwitchName, false);
        AppContext.SetSwitch(AppContextSwitches.UseCoreOpenTelemetryV11BehaviorSwitchName, false);
    }

    [Test]
    public void Independent_movers_are_off_by_default() =>
        Assert.That(AppContextSwitches.UseIndependentDelayedMessageMovers, Is.False);

    [Test]
    public void Independent_movers_follow_the_switch()
    {
        AppContext.SetSwitch("NServiceBus.Transport.PostgreSql.DelayedDelivery.UseIndependentMovers", true);

        Assert.That(AppContextSwitches.UseIndependentDelayedMessageMovers, Is.True);
    }

    [Test]
    public void Receive_anchoring_is_on_by_default() =>
        Assert.That(AppContextSwitches.DisableReceiveAnchoring, Is.False);

    [Test]
    public void Receive_anchoring_follows_the_switch()
    {
        AppContext.SetSwitch("NServiceBus.Transport.PostgreSql.Receiving.DisableAnchoring", true);

        Assert.That(AppContextSwitches.DisableReceiveAnchoring, Is.True);
    }

    [Test]
    public void Counter_seeding_is_off_by_default() =>
        Assert.That(AppContextSwitches.UseCoreOpenTelemetryV11Behavior, Is.False);

    [Test]
    public void Counter_seeding_follows_the_Core_switch()
    {
        AppContext.SetSwitch("NServiceBus.Core.OpenTelemetry.UseV11Behavior", true);

        Assert.That(AppContextSwitches.UseCoreOpenTelemetryV11Behavior, Is.True);
    }
}
