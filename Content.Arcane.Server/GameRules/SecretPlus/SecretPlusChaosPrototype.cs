using Content.Shared.Antag;

namespace Content.Arcane.Server.GameRules.SecretPlus;

/// <summary>
/// Defines fixed chaos costs per rule and per-slot costs for specific antagonist roles.
/// </summary>
[Prototype]
public sealed partial class SecretPlusChaosPrototype : IPrototype
{
    [IdDataField]
    public string ID { get; private set; } = default!;

    [DataField]
    public Dictionary<EntProtoId, float> RuleScores = new();

    [DataField]
    public Dictionary<EntProtoId, Dictionary<ProtoId<AntagSpecifierPrototype>, float>> AntagScores = new();
}
