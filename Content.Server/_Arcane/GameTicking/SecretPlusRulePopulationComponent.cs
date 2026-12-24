namespace Content.Server._Arcane.GameTicking;

/// <summary>
/// Rechecks population when a rule selected by Secret+ actually activates.
/// </summary>
[RegisterComponent]
public sealed partial class SecretPlusRulePopulationComponent : Component
{
    // The parent scheduler starts round-start children; the preset must not start them a second time.
    public bool PendingRoundstart;
    public int MinimumPlayers;
    public bool UseEffectiveReadiness;
    public EntityUid? Scheduler;
    public float ChaosCost;
}
