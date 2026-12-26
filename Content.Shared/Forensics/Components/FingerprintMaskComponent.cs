using Robust.Shared.GameStates;

namespace Content.Shared.Forensics.Components;

/// <summary>
/// This component stops the entity from leaving fingerprints,
/// usually so fibres can be left instead.
/// </summary>
[RegisterComponent, NetworkedComponent]
// Arcane-Edit-Start: Gloves may leave a limited, irreversibly masked trace.
public sealed partial class FingerprintMaskComponent : Component
{
    /// <summary>
    /// Number of characters left visible through this mask, capped at two. Zero suppresses the print.
    /// </summary>
    [DataField]
    public int VisibleFingerprintCharacters = 2;
}
// Arcane-Edit-End
