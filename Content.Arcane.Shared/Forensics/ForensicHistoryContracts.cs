using System.Linq;
using Content.Shared._Arcane.Forensics;
using Content.Shared.DoAfter;
using Robust.Shared.Serialization;

namespace Content.Arcane.Shared.Forensics;

[Serializable, NetSerializable]
public enum ForensicSourceKind : byte
{
    Object,
    Package,
    FingerprintLift,
    FiberCollector,
    BloodSwab,
}

[Flags, Serializable, NetSerializable]
public enum ForensicTraceTypes : byte
{
    None = 0,
    Fingerprints = 1 << 0,
    Fibers = 1 << 1,
    Dna = 1 << 2,
    Residues = 1 << 3,
}

[Serializable, NetSerializable]
public enum ForensicHistoryAction : byte
{
    Select,
    Print,
    Clear,
    Analyze,
    CompareControl,
}

[Serializable, NetSerializable]
public sealed class ForensicHistoryCommand(ForensicHistoryAction action, int entry = 0, int version = 0,
    int selectionRequest = 0, int expectedSampleId = 0)
    : BoundUserInterfaceMessage
{
    public readonly ForensicHistoryAction Action = action;
    public readonly int Entry = entry;
    public readonly int Version = version;
    public readonly int SelectionRequest = selectionRequest;
    public readonly int ExpectedSampleId = expectedSampleId;
}

[Serializable, NetSerializable]
public sealed record ForensicScanSummary(int Id, ForensicSourceKind Kind, string Subject, TimeSpan Time, int SampleId,
    string? Package, TimeSpan? CollectedAt = null, int OriginId = 0, bool Analyzed = false,
    ForensicTraceTypes Present = ForensicTraceTypes.None, bool Truncated = false)
{
    public ForensicSampleIdentity IdentifySample() => new(SampleId, OriginId, Subject, CollectedAt ?? Time);
}

[Serializable, NetSerializable]
public sealed record ForensicSampleIdentity(int Id, int OriginId, string Subject, TimeSpan CollectedAt);

[Serializable, NetSerializable]
public enum ForensicFingerprintLookup : byte
{
    Unavailable,
    NoMatch,
    Insufficient,
    TooMany,
    Matches,
}

[Serializable, NetSerializable]
public sealed record ForensicFingerprintView(string Pattern, bool Partial, ForensicFingerprintLookup Lookup, string[] Candidates);

[Serializable, NetSerializable]
public sealed record ForensicDnaView(string Signature, TimeSpan? Age);

[Serializable, NetSerializable]
public sealed record ForensicHistoryDetail(ForensicScanSummary Summary, ForensicFingerprintView[] Fingerprints,
    string[] Fibers, ForensicDnaView[] Dna, string[] Residues, ForensicCleaningAgent Cleaner = ForensicCleaningAgent.None);

[Serializable, NetSerializable]
public sealed record ForensicTrayView(bool Powered, bool Analyzing, ForensicSourceKind? Collector, int SampleId);

[Serializable, NetSerializable]
public sealed class ForensicHistoryView(int version, ForensicScanSummary[] entries, ForensicHistoryDetail? detail,
    bool microscope, bool canAnalyze, bool advanced = false, ForensicTrayView? tray = null, int selectionRequest = 0) : BoundUserInterfaceMessage
{
    public readonly int Version = version;
    public readonly ForensicScanSummary[] Entries = entries;
    public readonly ForensicHistoryDetail? Detail = detail;
    public readonly bool Microscope = microscope;
    public readonly bool CanAnalyze = canAnalyze;
    public readonly bool Advanced = advanced;
    public readonly ForensicTrayView? Tray = tray;
    public readonly int SelectionRequest = selectionRequest;
}

[Serializable, NetSerializable]
public sealed class ForensicHistorySelectionRejected(int request) : BoundUserInterfaceMessage
{
    public readonly int Request = request;
}

public static class ForensicReportText
{
    public static string DescribeSample(ForensicSampleIdentity sample)
        => Loc.GetString("arcane-forensic-sample-description", ("id", sample.Id), ("subject", sample.Subject),
            ("origin", sample.OriginId), ("time", RoundTime(sample.CollectedAt)));

    public static string RoundTime(TimeSpan time)
        => $"{(int) time.TotalHours:00}:{time.Minutes:00}:{time.Seconds:00}";

    /// <summary>
    /// Describes a trace without disclosing full station-record matches on portable reports.
    /// </summary>
    public static string FormatFingerprint(ForensicFingerprintView entry, bool includeFullLookup)
    {
        if (!entry.Partial && !includeFullLookup)
            return Loc.GetString("arcane-forensic-fingerprint-full", ("pattern", entry.Pattern));

        var label = entry.Partial
            ? Loc.GetString("arcane-forensic-fingerprint-partial",
                ("visible", entry.Pattern.Count(character => character != '?')), ("total", entry.Pattern.Length),
                ("pattern", entry.Pattern.Replace("?", string.Empty)))
            : Loc.GetString("arcane-forensic-fingerprint-full", ("pattern", entry.Pattern));
        var result = entry.Lookup switch
        {
            ForensicFingerprintLookup.NoMatch => Loc.GetString("arcane-forensic-fingerprint-no-match"),
            ForensicFingerprintLookup.Insufficient => Loc.GetString("arcane-forensic-fingerprint-insufficient"),
            ForensicFingerprintLookup.TooMany => Loc.GetString("arcane-forensic-fingerprint-too-many"),
            ForensicFingerprintLookup.Matches => Loc.GetString(entry.Partial
                ? "arcane-forensic-fingerprint-candidates"
                : "arcane-forensic-fingerprint-matches", ("candidates", string.Join(", ", entry.Candidates))),
            _ => Loc.GetString("arcane-forensic-fingerprint-unavailable"),
        };
        return Loc.GetString("arcane-forensic-fingerprint-result", ("trace", label), ("result", result));
    }

    public static string FormatDna(ForensicDnaView dna)
        => dna.Age is { } age
            ? Loc.GetString("arcane-forensic-dna-age", ("dna", dna.Signature), ("time", RoundTime(age)))
            : dna.Signature;

    /// <summary>
    /// Adds the identified cleaner to ordinary residue lines using the current locale.
    /// </summary>
    public static string[] ResidueLines(ForensicHistoryDetail detail)
        => detail.Cleaner switch
        {
            ForensicCleaningAgent.Soap => [.. detail.Residues, Loc.GetString("arcane-forensic-cleaner-soap")],
            ForensicCleaningAgent.SpaceCleaner => [.. detail.Residues, Loc.GetString("arcane-forensic-cleaner-space")],
            _ => detail.Residues,
        };

    public static string SourceKey(ForensicSourceKind source)
        => source switch
        {
            ForensicSourceKind.Package => "arcane-forensic-source-package",
            ForensicSourceKind.FingerprintLift => "arcane-forensic-source-fingerprint",
            ForensicSourceKind.FiberCollector => "arcane-forensic-source-fiber",
            ForensicSourceKind.BloodSwab => "arcane-forensic-source-blood",
            _ => "arcane-forensic-source-object",
        };
}

[Serializable, NetSerializable]
public sealed partial class ArcaneCollectEvidenceDoAfterEvent : SimpleDoAfterEvent;

[Serializable, NetSerializable]
public sealed partial class ArcaneAnalyzeEvidenceDoAfterEvent : SimpleDoAfterEvent;
