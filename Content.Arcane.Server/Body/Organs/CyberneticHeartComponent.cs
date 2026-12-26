using Robust.Shared.Serialization.TypeSerializers.Implementations.Custom;

namespace Content.Arcane.Server.Body.Organs;

[RegisterComponent, AutoGenerateComponentPause]
public sealed partial class CyberneticHeartComponent : Component
{
    /// <summary>
    /// Maximum time the heart suppresses the soft critical movement penalty.
    /// </summary>
    [DataField]
    public TimeSpan StabilizationDuration = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Minimum time between the starts of two stabilization periods.
    /// </summary>
    [DataField]
    public TimeSpan StabilizationCooldown = TimeSpan.FromMinutes(5);

    /// <summary>
    /// Additional blood restored per refresh, relative to the normal amount.
    /// </summary>
    [DataField]
    public int ExtraBloodMultiplier = 8;

    /// <summary>
    /// Additional bleeding reduction per refresh, relative to the normal amount.
    /// </summary>
    [DataField]
    public float ExtraBleedReductionMultiplier = 1;

    /// <summary>
    /// Earliest time a new stabilization period can begin.
    /// </summary>
    [DataField(customTypeSerializer: typeof(TimeOffsetSerializer)), AutoPausedField]
    public TimeSpan NextStabilization;

    /// <summary>
    /// Time at which the current stabilization period expires.
    /// </summary>
    [DataField(customTypeSerializer: typeof(TimeOffsetSerializer)), AutoPausedField]
    public TimeSpan StabilizationEnd;

    public EntityUid? StabilizedBody;
}
