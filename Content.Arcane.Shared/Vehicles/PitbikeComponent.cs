using Content.Shared.FixedPoint;

namespace Content.Arcane.Shared.Vehicles;

/// <summary>
/// Authoritative tuning for a manually ignited welding-fuel vehicle.
/// </summary>
[RegisterComponent, NetworkedComponent]
public sealed partial class PitbikeComponent : Component
{
    /// <summary>
    /// ID of the item slot that holds the ignition key.
    /// </summary>
    [DataField]
    public string IgnitionSlot = "key_slot";

    /// <summary>
    /// Minimum amount of welding fuel left in the tank after a burn.
    /// </summary>
    [DataField]
    public FixedPoint2 Reserve = 2;

    /// <summary>
    /// Welding fuel consumed by a running engine per second.
    /// </summary>
    [DataField]
    public FixedPoint2 FuelPerSecond = FixedPoint2.New(0.35);

    /// <summary>
    /// Fuel spilled per second from an open tank above the spill speed.
    /// </summary>
    [DataField]
    public FixedPoint2 SpillPerSecond = 2;

    /// <summary>
    /// Minimum speed, in tiles per second, for an open tank to spill fuel.
    /// </summary>
    [DataField]
    public float SpillSpeed = 5f;

    /// <summary>
    /// Moles of carbon dioxide released by the running engine per second.
    /// </summary>
    [DataField]
    public float ExhaustMoles = 0.02f;

    /// <summary>
    /// Client-side visual effect emitted by the running engine.
    /// </summary>
    [DataField]
    public EntProtoId ExhaustEffect = "ArcanePitbikeExhaust";
}
