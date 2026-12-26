// SPDX-License-Identifier: AGPL-3.0-or-later

namespace Content.Arcane.Server.Augments;

[RegisterComponent]
public sealed partial class BrainImplantComponent : Component
{
    /// <summary>
    /// Stun applied to the wearer by an EMP pulse.
    /// </summary>
    [DataField]
    public TimeSpan EmpStunDuration = TimeSpan.FromSeconds(20);
}
