namespace Content.Shared.Forensics;

/// <summary>
/// Raised on the scanner after the authoritative scan resolves the subject.
/// </summary>
[ByRefEvent]
public readonly record struct ForensicScannerScanCompletedEvent(EntityUid User, EntityUid Target, EntityUid Subject);
