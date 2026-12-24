namespace Content.Arcane.Shared.TapeRecorder;

[RegisterComponent]
public sealed partial class DetectiveBugComponent : Component
{
    /// <summary>
    /// Relay only while switched on, placed outside a container and within range of the paired receiver.
    /// </summary>
    [DataField]
    public bool Enabled;
}
