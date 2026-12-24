using Content.Shared.DoAfter;
using Robust.Shared.Serialization;

namespace Content.Arcane.Shared.Vehicles;

/// <summary>
/// A timed application of paint to the pit bike's bodywork.
/// </summary>
[Serializable, NetSerializable]
public sealed partial class PitbikePaintDoAfterEvent : DoAfterEvent
{
    /// <summary>
    /// The paint color captured when the action starts.
    /// </summary>
    [DataField]
    public Color Color;

    /// <summary>
    /// Creates a paint action that uses the color selected at its start.
    /// </summary>
    /// <param name="color">The selected paint color.</param>
    public PitbikePaintDoAfterEvent(Color color)
    {
        Color = color;
    }

    /// <summary>
    /// Copies the action payload without reading the current spray painter selection.
    /// </summary>
    public override DoAfterEvent Clone() => new PitbikePaintDoAfterEvent(Color);
}
