using Content.Shared.FixedPoint;
using Robust.Shared.Serialization.TypeSerializers.Implementations.Custom;

namespace Content.Arcane.Server.Body.Organs;

[RegisterComponent, AutoGenerateComponentPause]
public sealed partial class CyberneticLiverComponent : Component
{
    /// <summary>
    /// Maximum combined toxin volume the liver can remove in a single pass.
    /// </summary>
    [DataField]
    public FixedPoint2 Tolerance = 10;

    /// <summary>
    /// Time between toxin checks.
    /// </summary>
    [DataField]
    public TimeSpan UpdateInterval = TimeSpan.FromSeconds(1);

    /// <summary>
    /// Next scheduled toxin check.
    /// </summary>
    [DataField(customTypeSerializer: typeof(TimeOffsetSerializer)), AutoPausedField]
    public TimeSpan NextUpdate;
}
