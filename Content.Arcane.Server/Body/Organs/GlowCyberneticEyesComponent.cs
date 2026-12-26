using Robust.Shared.Prototypes;

namespace Content.Arcane.Server.Body.Organs;

[RegisterComponent]
public sealed partial class GlowCyberneticEyesComponent : Component
{
    /// <summary>
    /// Light radius in tiles.
    /// </summary>
    [DataField]
    public float Radius = 4;

    /// <summary>
    /// Energy of the light attached to the wearer.
    /// </summary>
    [DataField]
    public float Energy = 2;

    /// <summary>
    /// Action granted by the installed eyes to switch the light on and off.
    /// </summary>
    [DataField]
    public EntProtoId ToggleAction = "ActionToggleCyberneticEyes";

    public EntityUid? Action;
    public EntityUid? Lamp;
}
