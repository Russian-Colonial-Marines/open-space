namespace Content.Arcane.Server.Vehicles;

/// <summary>
/// Preserves the fuel and spill deadlines as remaining durations while their timers are inactive.
/// </summary>
[RegisterComponent, UnsavedComponent]
public sealed partial class PitbikeFuelTimingComponent : Component
{
    /// <summary>
    /// Remaining running time before the next fuel pulse, not an absolute deadline.
    /// </summary>
    public TimeSpan? Remaining;

    /// <summary>
    /// Remaining time before the next spill pulse while the cap is closed.
    /// </summary>
    public TimeSpan? SpillRemaining;
}
