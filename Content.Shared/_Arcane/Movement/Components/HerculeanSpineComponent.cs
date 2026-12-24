// SPDX-License-Identifier: AGPL-3.0-or-later

using Robust.Shared.GameStates;

namespace Content.Shared.Movement.Components;

/// <summary>
/// Added to the body by an enabled Herculean spinal implant.
/// </summary>
[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class HerculeanSpineComponent : Component
{
    /// <summary>
    /// Scales the time required to stand up, climb or lift a person.
    /// </summary>
    [DataField, AutoNetworkedField]
    public float AthleticsMultiplier = 0.8f;

    /// <summary>
    /// Extra throwing distance in tiles.
    /// </summary>
    [DataField, AutoNetworkedField]
    public float ThrowRangeBonus = 4f;

    /// <summary>
    /// Scales initial throw speed independently of range.
    /// </summary>
    [DataField, AutoNetworkedField]
    public float ThrowSpeedMultiplier = 1.5f;

    /// <summary>
    /// Extra blunt damage for unarmed strikes only.
    /// </summary>
    [DataField, AutoNetworkedField]
    public int UnarmedDamageBonus;

    /// <summary>
    /// Scales the chance that the person held by the wearer escapes.
    /// </summary>
    [DataField, AutoNetworkedField]
    public float GrabEscapeMultiplier = 1f;

    /// <summary>
    /// Keeps the wearer grounded on grids, but not in open space.
    /// </summary>
    [DataField, AutoNetworkedField]
    public bool PersonalGravity;
}
