namespace Content.Arcane.Server.Vehicles;

/// <summary>
/// Tracks spill pulses for an open tank, independent of engine power.
/// </summary>
[RegisterComponent, UnsavedComponent, AutoGenerateComponentPause]
public sealed partial class PitbikeOpenFuelCapComponent : Component
{
    [AutoPausedField]
    public TimeSpan NextSpill;
}
