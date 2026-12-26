using Content.Shared.DoAfter;

namespace Content.Arcane.Shared.EvidenceHandling;

[RegisterComponent]
public sealed partial class ArcaneEvidenceBagComponent : Component
{
    public const string EvidenceSlot = "evidence";

    /// <summary>
    /// Uninterrupted time required to tear the seal; movement or damage cancels the attempt.
    /// </summary>
    [DataField]
    public TimeSpan TearDelay = TimeSpan.FromSeconds(2);
}

[Serializable, NetSerializable]
public sealed partial class TearEvidenceBagDoAfterEvent : SimpleDoAfterEvent;
