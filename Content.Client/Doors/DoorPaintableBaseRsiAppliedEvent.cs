using Robust.Client.Graphics;

namespace Content.Client.Doors;

/// <summary>
/// Raised after painting applies a prototype's native base atlas to a door.
/// </summary>
[ByRefEvent]
public readonly record struct DoorPaintableBaseRsiAppliedEvent(EntityUid Entity, RSI? BaseRsi);
