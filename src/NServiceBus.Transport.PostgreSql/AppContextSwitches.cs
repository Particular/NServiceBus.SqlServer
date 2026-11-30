namespace NServiceBus.Transport.PostgreSql;

using System;
using System.Diagnostics.CodeAnalysis;
using Particular.Obsoletes;

static class AppContextSwitches
{
    [PreObsolete("https://github.com/Particular/NServiceBus.SqlServer/issues/1831",
        Note = "The independent movers fallback and this switch will be removed in the next major version.")]
    public const string UseIndependentDelayedMessageMoversSwitchName = "NServiceBus.Transport.PostgreSql.DelayedDelivery.UseIndependentMovers";

    [FeatureSwitchDefinition(UseIndependentDelayedMessageMoversSwitchName)]
    [PreObsolete("https://github.com/Particular/NServiceBus.SqlServer/issues/1831",
        Note = "The independent movers fallback and this switch will be removed in the next major version.")]
    public static bool UseIndependentDelayedMessageMovers =>
        AppContext.TryGetSwitch(UseIndependentDelayedMessageMoversSwitchName, out var isEnabled) && isEnabled;

    [PreObsolete("https://github.com/Particular/NServiceBus.SqlServer/issues/1856",
        Note = "The receive anchoring opt-out and this switch will be removed in the next major version.")]
    public const string DisableReceiveAnchoringSwitchName = "NServiceBus.Transport.PostgreSql.Receiving.DisableAnchoring";

    [FeatureSwitchDefinition(DisableReceiveAnchoringSwitchName)]
    [PreObsolete("https://github.com/Particular/NServiceBus.SqlServer/issues/1856",
        Note = "The receive anchoring opt-out and this switch will be removed in the next major version.")]
    public static bool DisableReceiveAnchoring =>
        AppContext.TryGetSwitch(DisableReceiveAnchoringSwitchName, out var isEnabled) && isEnabled;

    // Core owns this switch and removes it in version 11, where its behavior becomes the default
    public const string UseCoreOpenTelemetryV11BehaviorSwitchName = "NServiceBus.Core.OpenTelemetry.UseV11Behavior";

    /// <summary>
    /// Seeds the transport's counters at startup, as NServiceBus Core does for its own counters when this switch is set.
    /// </summary>
    public static bool UseCoreOpenTelemetryV11Behavior =>
        AppContext.TryGetSwitch(UseCoreOpenTelemetryV11BehaviorSwitchName, out var isEnabled) && isEnabled;
}
