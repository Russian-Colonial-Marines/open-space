using Content.Arcane.Shared.Forensics;
using Content.Shared._Arcane.Forensics;
using Robust.Shared.Prototypes;

namespace Content.Arcane.Server.Forensics;

/// <summary>
/// Reports and open viewers for one instrument. Not a replicated component.
/// </summary>
[RegisterComponent]
public sealed partial class ArcaneForensicHistoryComponent : Component
{
    /// <summary>
    /// Paper prototype spawned for a printable, analyzed result.
    /// </summary>
    [DataField]
    public EntProtoId ReportPrototype = "ForensicReportPaper";

    /// <summary>
    /// Minimum time between successful prints, shared by all viewers of this instrument.
    /// </summary>
    [DataField]
    public TimeSpan PrintCooldown = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Allow a direct scan of an unpackaged collector to reveal its findings. Raw surfaces still give a survey.
    /// </summary>
    [DataField]
    public bool AnalyzeSamples;

    public readonly List<ForensicScanEntry> Entries = [];
    public readonly Dictionary<EntityUid, ForensicHistoryViewer> Viewers = [];
    public int Version;
    public int LastEntry;
    public TimeSpan PrintReadyAt;
}

public sealed record ForensicScanEntry(ForensicScanSummary Summary, string[] Fingerprints,
    string[] Fibers, (string Dna, TimeSpan Timestamp)[] Dna, string[] Residues, TimeSpan MeasuredAt,
    ForensicCleaningAgent Cleaner = ForensicCleaningAgent.None);

public sealed class ForensicHistoryViewer
{
    public int Selected;
    public TimeSpan NextRequest;
    public TimeSpan NextSelection;
    public TimeSpan NextSync;
    public TimeSpan NextSelectionSync;
}
