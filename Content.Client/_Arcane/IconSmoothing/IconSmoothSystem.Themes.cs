using System.Linq;
using Content.Client.IconSmoothing.Smoothings;
using Content.Trauma.Common.Heretic;
using Robust.Client.GameObjects;
using Robust.Client.Graphics;

namespace Content.Client.IconSmoothing;

public sealed partial class IconSmoothSystem
{
    /// <summary>
    /// Captures independent smoothing definitions without sharing mutable masks with the prototype.
    /// </summary>
    public ISpriteSmoothState[] CloneSmoothingStates(Entity<IconSmoothComponent?> entity)
    {
        return _iconSmoothQuery.Resolve(entity, ref entity.Comp, logMissing: false)
            ? CloneSmoothingStates(entity.Comp.States)
            : [];
    }

    /// <summary>
    /// Copies stored smoothing definitions for restoration without exposing the stored masks to mutation.
    /// </summary>
    public static ISpriteSmoothState[] CloneSmoothingStates(ISpriteSmoothState[] states)
    {
        var result = new ISpriteSmoothState[states.Length];
        for (var i = 0; i < states.Length; i++)
        {
            result[i] = states[i] switch
            {
                CardinalCornerSpriteSmoothing s => new CardinalCornerSpriteSmoothing
                {
                    Base = s.Base, Mask = new(s.Mask), AltMask = new(s.AltMask), LayerKey = s.LayerKey,
                    Index = s.Index, LegacyFrameOrder = s.LegacyFrameOrder, RsiPath = s.RsiPath, Shader = s.Shader,
                },
                AltDiagonalSpriteSmoothing s => new AltDiagonalSpriteSmoothing
                {
                    Base = s.Base, Mask = new(s.Mask), AltMask = new(s.AltMask), LayerKey = s.LayerKey,
                    Index = s.Index, LegacyFrameOrder = s.LegacyFrameOrder, RsiPath = s.RsiPath, Shader = s.Shader,
                },
                DiagonalSpriteSmoothing s => new DiagonalSpriteSmoothing
                {
                    Base = s.Base, Mask = new(s.Mask), LayerKey = s.LayerKey, Index = s.Index,
                    LegacyFrameOrder = s.LegacyFrameOrder, RsiPath = s.RsiPath, Shader = s.Shader,
                },
                CornerSpriteSmoothing s when s.GetType() == typeof(CornerSpriteSmoothing) => new CornerSpriteSmoothing
                {
                    Base = s.Base, Mask = new(s.Mask), LayerKey = s.LayerKey, Index = s.Index,
                    LegacyFrameOrder = s.LegacyFrameOrder, RsiPath = s.RsiPath, Shader = s.Shader,
                },
                DirectionSpriteSmoothing s => new DirectionSpriteSmoothing
                {
                    Base = s.Base, Mask = new(s.Mask), LayerKey = s.LayerKey, Index = s.Index,
                    LegacyFrameOrder = s.LegacyFrameOrder, Shader = s.Shader,
                },
                EdgeSpriteSmoothing s => new EdgeSpriteSmoothing
                {
                    Base = s.Base, Mask = new(s.Mask), LayerKey = s.LayerKey, Index = s.Index, Shader = s.Shader,
                },
                _ => throw new NotSupportedException($"Unsupported smoothing definition: {states[i].GetType()}"),
            };
        }

        return result;
    }

    /// <summary>
    /// Replaces smoothing layers while preserving unrelated overlays and existing layer positions.
    /// A partially overlapping state's keys are rejected before any mutation.
    /// </summary>
    public bool TryReplaceSmoothingStates(
        Entity<IconSmoothComponent?, SpriteComponent?> entity,
        ISpriteSmoothState[] newStates,
        bool recalculateNow = true)
    {
        if (!_iconSmoothQuery.Resolve(entity, ref entity.Comp1, logMissing: false)
            || !_spriteQuery.Resolve(entity, ref entity.Comp2, logMissing: false))
            return false;

        var oldKeys = new HashSet<string>();
        foreach (var state in entity.Comp1.States)
        {
            oldKeys.UnionWith(state.EnumerateLayerKeys());
        }

        var newKeys = new HashSet<string>();
        foreach (var state in newStates)
        {
            var oldCount = 0;
            var count = 0;
            var physicalCount = 0;
            foreach (var key in state.EnumerateLayerKeys())
            {
                if (!newKeys.Add(key))
                    return false;
                count++;
                if (oldKeys.Contains(key))
                    oldCount++;
                if (_sprite.LayerMapTryGet((entity.Owner, entity.Comp2), key, out _, false))
                    physicalCount++;
            }

            if (oldCount != 0 && oldCount != count || physicalCount != oldCount)
                return false;
        }

        foreach (var key in oldKeys)
        {
            if (!newKeys.Contains(key) && _sprite.LayerMapTryGet((entity.Owner, entity.Comp2), key, out var index, false))
                _sprite.RemoveLayer((entity.Owner, entity.Comp2), index);
        }

        var addedLayers = false;
        foreach (var state in newStates)
        {
            var reuse = false;
            foreach (var key in state.EnumerateLayerKeys())
            {
                reuse = oldKeys.Contains(key);
                break;
            }

            if (!reuse)
            {
                var previousCount = entity.Comp2.AllLayers.Count();
                state.Initialize((entity.Owner, entity.Comp2), _sprite);
                addedLayers |= entity.Comp2.AllLayers.Count() > previousCount;
                continue;
            }

            foreach (var key in state.EnumerateLayerKeys())
            {
                if (!_sprite.LayerMapTryGet((entity.Owner, entity.Comp2), key, out var index, false)
                    || !_sprite.TryGetLayer((entity.Owner, entity.Comp2), index, out var layer, false))
                    continue;

                if (state is CornerSpriteSmoothing corner)
                {
                    if (corner.RsiPath is { } path)
                    {
                        if (layer.RSI?.Path != SpriteSystem.TextureRoot / path)
                            _sprite.LayerSetRsi((entity.Owner, entity.Comp2), index, path, corner.Base + "0");
                    }
                    else if (layer.RSI != null)
                        _sprite.LayerSetRsi(layer, null, corner.Base + "0");
                }

                if (layer.ShaderPrototype == state.Shader)
                    continue;

                if (state.Shader is { } shader)
                    entity.Comp2.LayerSetShader(index, shader);
                else
                    entity.Comp2.LayerSetShader(index, (ShaderInstance?) null);
            }
        }

        entity.Comp1.States = newStates;
        if (addedLayers)
        {
            var ev = new IconSmoothCornersInitializedEvent();
            RaiseLocalEvent(entity.Owner, ref ev);
        }

        if (recalculateNow)
            RefreshSpriteStates((entity.Owner, entity.Comp1));
        else
            QueueSpriteUpdate((entity.Owner, entity.Comp1));

        return true;
    }

    /// <summary>
    /// Recalculates the current smoothing states immediately, superseding pending sprite work.
    /// </summary>
    public void RefreshSpriteStates(Entity<IconSmoothComponent> entity)
    {
        entity.Comp.SpriteUpdateQueued = false;
        if (!entity.Comp.Deleted)
            CalculateNewSprite(entity);
    }

    private bool TryDequeuePendingSpriteUpdate(out Entity<IconSmoothComponent> entity)
    {
        while (_dirtyEntities.TryDequeue(out entity))
        {
            if (entity.Comp.SpriteUpdateQueued)
                return true;
        }

        return false;
    }
}
