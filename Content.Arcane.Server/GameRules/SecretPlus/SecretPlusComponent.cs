using Content.Shared.Random;
using Content.Shared.Roles;
using Robust.Shared.Serialization.TypeSerializers.Implementations.Custom;

namespace Content.Arcane.Server.GameRules.SecretPlus;

/// <summary>
/// Stores prototype-configured scheduling and budget settings, plus the current state of a Secret+ round.
/// </summary>
[RegisterComponent, AutoGenerateComponentPause, Access(typeof(SecretPlusSystem))]
public sealed partial class SecretPlusComponent : Component
{
    [DataField(customTypeSerializer: typeof(TimeOffsetSerializer)), AutoPausedField]
    public TimeSpan TimeNextEvent;

    [DataField]
    public TimeSpan EventIntervalMin;

    [DataField]
    public TimeSpan EventIntervalMax;

    // A negative balance is available to spend on disruptive events.
    [ViewVariables]
    public float ChaosScore;

    [DataField]
    public float MinStartingChaos;

    [DataField]
    public float MaxStartingChaos;

    [DataField]
    public float LivingChaosChange;

    [DataField]
    public float DeadChaosChange;

    [ViewVariables]
    public float ChaosChangeVariation = 1f;

    [DataField(required: true)]
    public float ChaosChangeVariationMin;

    [DataField(required: true)]
    public float ChaosChangeVariationMax;

    [DataField(required: true)]
    public float ChaosChangeVariationExponent;

    [DataField(required: true)]
    public float ChaosOffset;

    [DataField(required: true)]
    public float ChaosExponent;

    [DataField(required: true)]
    public float ChaosMatching;

    [DataField(required: true)]
    public float ChaosThreshold;

    [DataField(required: true)]
    public float ChaosPerSecurityOfficer;

    [DataField(required: true)]
    public ProtoId<WeightedRandomPrototype> PrimaryAntagsWeightTable;

    [DataField(required: true)]
    public float PrimaryAntagChaosBias;

    [DataField(required: true)]
    public ProtoId<WeightedRandomPrototype> RoundStartAntagsWeightTable;

    [DataField(required: true)]
    public ProtoId<SecretPlusChaosPrototype> ChaosProfile;

    [DataField(required: true)]
    public HashSet<ProtoId<JobPrototype>> SecurityBudgetJobs = new();

    [ViewVariables]
    public bool SecurityBudgetApplied;

    // Added during preload, started by this scheduler only.
    public readonly List<EntityUid> PreparedRules = new();

    public readonly HashSet<NetUserId> CreditedSecurityOfficers = new();
}
