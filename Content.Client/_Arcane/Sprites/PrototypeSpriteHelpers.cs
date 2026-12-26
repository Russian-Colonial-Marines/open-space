using Robust.Shared.Prototypes;
using Robust.Shared.Serialization.Markdown.Mapping;
using Robust.Shared.Serialization.Markdown.Sequence;
using Robust.Shared.Serialization.Markdown.Value;
using Robust.Shared.Utility;

namespace Content.Client.Sprites;

/// <summary>
/// Reads prototype sprite paths without depending on optional engine sprite preloading.
/// </summary>
public static class PrototypeSpriteHelpers
{
    /// <summary>
    /// Gets the serialized base atlas even when the prototype component has no loaded RSI yet.
    /// </summary>
    public static ResPath? GetBaseRsiPath(IPrototypeManager prototypes, EntityPrototype prototype)
    {
        return prototypes.GetPrototypeData(prototype).TryGetValue("Sprite", out var sprite)
            && sprite.TryGet<ValueDataNode>("sprite", out var path) && !string.IsNullOrWhiteSpace(path.Value)
                ? new ResPath(path.Value)
                : null;
    }

    /// <summary>
    /// Enumerates base and explicit layer atlas paths from the effective prototype data.
    /// </summary>
    public static IEnumerable<ResPath> EnumerateRsiPaths(IPrototypeManager prototypes, EntityPrototype prototype)
    {
        if (!prototypes.GetPrototypeData(prototype).TryGetValue("Sprite", out var sprite))
            yield break;
        if (GetBaseRsiPath(prototypes, prototype) is { } path)
            yield return path;
        if (!sprite.TryGet<SequenceDataNode>("layers", out var layers))
            yield break;
        foreach (var node in layers)
        {
            if (node is MappingDataNode layer && layer.TryGet<ValueDataNode>("sprite", out var atlas)
                && !string.IsNullOrWhiteSpace(atlas.Value))
                yield return new ResPath(atlas.Value);
        }
    }
}
