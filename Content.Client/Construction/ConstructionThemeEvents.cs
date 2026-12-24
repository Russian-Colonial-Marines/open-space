using Robust.Client.Graphics;
using Robust.Shared.Prototypes;
using Robust.Shared.Utility;

namespace Content.Client.Construction;

/// <summary>
/// Resolves directional textures for a construction placement cursor.
/// </summary>
[ByRefEvent]
public record struct ResolvePrototypeTexturesEvent(
    EntityPrototype Prototype,
    List<IDirectionalTextureProvider>? Textures = null);

/// <summary>
/// Resolves the atlas and state used for a prototype's construction icon.
/// </summary>
[ByRefEvent]
public record struct ResolvePrototypeIconEvent(EntityPrototype Prototype, SpriteSpecifier.Rsi? Icon = null);

/// <summary>
/// Raised after a construction ghost has its target prototype and initial visuals.
/// </summary>
[ByRefEvent]
public readonly record struct ConstructionGhostVisualsAppliedEvent(EntityUid Ghost);
