namespace Content.Shared.Body.Events;

/// <summary>
/// Raised after normal blood replenishment and before bleeding is applied.
/// </summary>
[ByRefEvent]
public readonly record struct BloodstreamRefreshEvent;
