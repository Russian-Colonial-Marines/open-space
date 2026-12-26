namespace Content.Shared.Forensics;

/// <summary>
/// Server-only request for the original timestamps of the blood traces in an analyzed physical sample.
/// </summary>
[ByRefEvent]
public record struct AnalyzedBloodSampleQuery(bool Accepted, IReadOnlyList<(string, TimeSpan)>? Traces = null);
