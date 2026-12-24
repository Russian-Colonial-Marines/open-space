namespace Content.Shared.Paper;

/// <summary>
///     Raised on a paper when an action needs the current writing tool. A provider can replace the
///     active item or clear it if the paper requires a tool from another source.
/// </summary>
[ByRefEvent]
public record struct PaperWritingToolEvent(EntityUid User, EntityUid? Tool, EntityUid InteractionTarget);
