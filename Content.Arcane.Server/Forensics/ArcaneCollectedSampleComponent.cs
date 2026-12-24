namespace Content.Arcane.Server.Forensics;

/// <summary>
/// The findings of a collected sample stay on the server until an instrument reads them.
/// </summary>
[RegisterComponent]
public sealed partial class ArcaneCollectedSampleComponent : Component
{
    public ForensicScanEntry Sample = default!;
    public bool Analyzed;
}
