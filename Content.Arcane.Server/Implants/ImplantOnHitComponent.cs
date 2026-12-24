// SPDX-License-Identifier: AGPL-3.0-or-later

using Robust.Shared.Prototypes;

namespace Content.Arcane.Server.Implants;

[RegisterComponent]
public sealed partial class ImplantOnHitComponent : Component
{
    /// <summary>
    /// Subdermal implant applied once per target.
    /// </summary>
    [DataField(required: true)]
    public EntProtoId Implant;

    /// <summary>
    /// Shows a short confirmation on the target when the TRAC round embeds its implant.
    /// </summary>
    [DataField]
    public bool ShowTracSignal;
}
