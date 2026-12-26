using Content.Shared.DoAfter;

namespace Content.Arcane.Server.Forensics;

[RegisterComponent]
public sealed partial class ArcaneForensicMicroscopeComponent : Component
{
    public const string SampleSlot = "forensic_sample";

    /// <summary>
    /// Uninterrupted time required to analyze the current tray item. Zero completes synchronously.
    /// </summary>
    [DataField]
    public TimeSpan AnalyzeDelay = TimeSpan.FromSeconds(3);

    public DoAfterId? Operation;
    public EntityUid? MeasuredSample;
    public bool Analyzing => Operation != null;
}
