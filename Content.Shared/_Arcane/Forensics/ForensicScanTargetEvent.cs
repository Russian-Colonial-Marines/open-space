namespace Content.Shared.Forensics;

/// <summary>
/// Raised on the target of an authoritative completed scan. Containers may substitute
/// the actual item being sampled, without changing reach or interaction checks on the target.
/// </summary>
[ByRefEvent]
public record struct ForensicScanTargetEvent(EntityUid Subject);
