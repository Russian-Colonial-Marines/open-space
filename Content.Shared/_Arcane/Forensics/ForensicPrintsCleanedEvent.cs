using Robust.Shared.Serialization;

namespace Content.Shared._Arcane.Forensics;

/// <summary>
/// Raised after a recognized cleaning agent removed fingerprints from the item.
/// </summary>
[ByRefEvent]
public readonly record struct ForensicPrintsCleanedEvent(ForensicCleaningAgent Agent);

[Serializable, NetSerializable]
public enum ForensicCleaningAgent : byte
{
    None,
    Soap,
    SpaceCleaner,
}
