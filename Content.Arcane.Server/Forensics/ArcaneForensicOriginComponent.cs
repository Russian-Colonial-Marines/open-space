namespace Content.Arcane.Server.Forensics;

/// <summary>
/// Correlates samples from the same object without exposing its entity ID.
/// </summary>
[RegisterComponent]
public sealed partial class ArcaneForensicOriginComponent : Component
{
    public int Id;
}
