using Content.Shared.Tag;

namespace Content.Arcane.Server.Vehicles;

/// <summary>
/// Data-driven definition of a serviceable pit bike part.
/// </summary>
[DataDefinition]
public sealed partial class PitbikeServicePart
{
    /// <summary>
    /// Tag required on a replacement part, matching the construction graph compatibility rule.
    /// </summary>
    [DataField(required: true)]
    public ProtoId<TagPrototype> ReplacementTag;

    /// <summary>
    /// Broken part prototype spawned when the failed part is removed.
    /// </summary>
    [DataField(required: true)]
    public EntProtoId Broken;

    /// <summary>
    /// Localization key for the part's display name in examine and service messages.
    /// </summary>
    [DataField(required: true)]
    public LocId Name;
}

/// <summary>
/// Server-side impact thresholds, accumulated wear and service state for serviceable pit bike parts.
/// </summary>
[RegisterComponent, AutoGenerateComponentPause]
public sealed partial class PitbikeImpactComponent : Component
{
    /// <summary>
    /// Minimum closing speed in tiles per second at which a hard contact damages the bike.
    /// </summary>
    [DataField]
    public float MinimumDamageSpeed = 4.5f;

    /// <summary>
    /// Minimum closing speed in tiles per second at which a crash injures the driver.
    /// </summary>
    [DataField]
    public float RiderDamageSpeed = 5.5f;

    /// <summary>
    /// Minimum closing speed in tiles per second at which the hit structure takes damage.
    /// </summary>
    [DataField]
    public float StructureDamageSpeed = 5.5f;

    /// <summary>
    /// Impact damage that must accumulate before a random installed part breaks.
    /// </summary>
    [DataField]
    public float PartDamageLimit = 25f;

    /// <summary>
    /// Serviceable parts that can fail under impact damage, keyed by stable part ID.
    /// </summary>
    [DataField]
    public Dictionary<string, PitbikeServicePart> ServiceParts = new();

    /// <summary>
    /// Accumulated chassis impact damage toward failure of the next installed part.
    /// </summary>
    [DataField]
    internal float PartImpactDamage;

    /// <summary>
    /// Stable IDs of failed serviceable parts pending replacement.
    /// </summary>
    [DataField]
    internal HashSet<string> BrokenParts = new();

    /// <summary>
    /// Stable ID of the broken part currently being serviced, if any.
    /// </summary>
    [DataField]
    internal string? ServicePart;

    [DataField]
    internal int ServiceRevision;

    [DataField]
    internal PitbikeServiceStep ServiceStep;

    [AutoPausedField]
    internal TimeSpan NextImpact;
}
