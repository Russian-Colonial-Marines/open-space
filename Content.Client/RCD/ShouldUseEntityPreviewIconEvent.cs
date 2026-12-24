using Robust.Shared.Prototypes;

namespace Content.Client.RCD;

/// <summary>
/// Requests a live entity preview instead of a static radial menu icon.
/// </summary>
[ByRefEvent]
public record struct ShouldUseEntityPreviewIconEvent(EntProtoId Prototype, bool UseEntityPreview = false);
