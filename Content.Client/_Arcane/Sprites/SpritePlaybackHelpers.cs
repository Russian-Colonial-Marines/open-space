using Robust.Client.GameObjects;
using Robust.Client.Graphics;

namespace Content.Client.Sprites;

/// <summary>
/// Changes visual atlases without restarting inherited flick animations.
/// </summary>
public static class SpritePlaybackHelpers
{
    /// <summary>
    /// Refreshes inherited layer geometry and restores elapsed playback against the destination atlas.
    /// </summary>
    public static void SetBaseRsi(SpriteSystem sprites, Entity<SpriteComponent> entity, RSI? target)
    {
        if (entity.Comp.BaseRSI == target)
            return;
        List<(SpriteComponent.Layer Layer, float Time)>? playback = null;
        foreach (var layer in entity.Comp.LayerData)
        {
            if (layer.RSI == null && layer.State.IsValid && layer.AnimationTime > 0)
                (playback ??= []).Add((layer, layer.AnimationTime));
        }
        sprites.SetBaseRsi(entity.AsNullable(), target);
        if (target != null)
        {
            // A new atlas can change frame dimensions or direction count. Refresh through the layer setter
            // so cached layer and sprite bounds are invalidated before the sprite tree reads them again.
            foreach (var layer in entity.Comp.LayerData)
            {
                if (layer.RSI == null && layer.State.IsValid)
                    sprites.LayerSetRsiState(layer, layer.State, refresh: true);
            }
        }
        if (playback == null)
            return;
        foreach (var (layer, time) in playback)
        {
            sprites.LayerSetAnimationTime(layer, time);
        }
    }
}
