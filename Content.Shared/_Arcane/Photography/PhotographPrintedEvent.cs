namespace Content.Shared.Photography;

/// <summary>
/// Raised on the camera after the existing shutter has printed a photograph.
/// </summary>
[ByRefEvent]
public readonly record struct PhotographPrintedEvent(EntityUid Photograph, EntityUid? Subject, EntityUid Photographer, bool CaptureAllowed = true);
