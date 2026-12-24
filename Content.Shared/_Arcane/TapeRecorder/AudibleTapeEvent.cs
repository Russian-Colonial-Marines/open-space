namespace Content.Shared._Arcane.TapeRecorder;

/// <summary>
/// Server broadcast when an in-world sound suitable for cassette transcripts actually plays.
/// </summary>
[ByRefEvent]
public readonly record struct AudibleTapeEvent(EntityUid Source, float Range, LocId Transcript);
