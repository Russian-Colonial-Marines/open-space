// SPDX-License-Identifier: AGPL-3.0-or-later

using Robust.Shared.GameStates;
using Robust.Shared.Prototypes;

namespace Content.Shared.Movement.Components;

[RegisterComponent, NetworkedComponent]
public sealed partial class CyberThrustersComponent : Component
{
    /// <summary>
    /// Action granted only while the thrusters are installed and enabled.
    /// </summary>
    [DataField]
    public EntProtoId ToggleAction = "ActionToggleCyberThrusters";

    public EntityUid? Action;

    /// <summary>
    /// Ambient pressure in kPa above which the thrusters need no stored propellant.
    /// </summary>
    [DataField]
    public float MinEnvironmentPressure = 30f;

    /// <summary>
    /// Plasma consumed per thrust interval before falling back to internals.
    /// </summary>
    [DataField]
    public int PlasmaUsage = 1;
}
