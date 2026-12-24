using Content.Shared.DoAfter;
using Robust.Shared.Serialization;

namespace Content.Arcane.Shared.Vehicles;

/// <summary>
/// A single repair step tied to the service revision it started on.
/// </summary>
[Serializable, NetSerializable]
public sealed partial class PitbikeServiceDoAfterEvent : DoAfterEvent
{
    /// <summary>
    /// The revision at the start of the action, used to reject competing edits.
    /// </summary>
    [DataField]
    public int Revision;

    /// <summary>
    /// Captures the service revision for this operation.
    /// </summary>
    public PitbikeServiceDoAfterEvent(int revision)
    {
        Revision = revision;
    }

    /// <inheritdoc />
    public override DoAfterEvent Clone() => new PitbikeServiceDoAfterEvent(Revision);
}
