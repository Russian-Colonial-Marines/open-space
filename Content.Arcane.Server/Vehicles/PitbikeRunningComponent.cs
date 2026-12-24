namespace Content.Arcane.Server.Vehicles;

/// <summary>
/// Only running engines are updated. Paused entities don't burn fuel.
/// </summary>
[RegisterComponent, UnsavedComponent, AutoGenerateComponentPause]
public sealed partial class PitbikeRunningComponent : Component
{
    [AutoPausedField]
    public TimeSpan NextPulse;
    public bool Moving;
}
