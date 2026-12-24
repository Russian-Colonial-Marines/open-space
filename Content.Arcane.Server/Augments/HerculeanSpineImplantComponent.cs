// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.Shared.Damage;
using Robust.Shared.Prototypes;

namespace Content.Arcane.Server.Augments;

[RegisterComponent]
public sealed partial class HerculeanSpineImplantComponent : Component
{
    /// <summary>
    /// Components granted to the wearer while the implant is enabled.
    /// </summary>
    [DataField(required: true)]
    public ComponentRegistry Effects = new();

    /// <summary>
    /// Additional damage to the surrounding body part on an EMP pulse.
    /// </summary>
    [DataField]
    public DamageSpecifier EmpDamage = new();

    /// <summary>
    /// Replacement organ when a gravity core is fitted, or null for a finished upgrade.
    /// </summary>
    [DataField]
    public EntProtoId? Upgrade;
}
