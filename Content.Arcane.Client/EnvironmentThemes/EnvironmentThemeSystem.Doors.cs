using System.Linq;
using Content.Arcane.Shared.EnvironmentThemes;
using Robust.Shared.Graphics.RSI;

namespace Content.Arcane.Client.EnvironmentThemes;

public sealed partial class EnvironmentThemeSystem
{
    private void ApplyFacadeAlignment(Entity<SpriteComponent> entity, EnvironmentThemeBaselineComponent baseline,
        AirlockThemeRule? rule, RSI? body, RSI? effects)
    {
        if (rule?.SnapCardinals is not { } snap)
        {
            foreach (var (layer, strategy) in baseline.OriginalLayerStrategies)
            {
                if (entity.Comp.AllLayers.Any(existing => ReferenceEquals(existing, layer)))
                    _sprite.LayerSetRenderingStrategy(layer, strategy);
            }
            baseline.OriginalLayerStrategies.Clear();
            if (baseline.OriginalGranularLayersRendering is { } original)
                _sprite.SetGranularLayersRendering(entity.AsNullable(), original);
            baseline.OriginalGranularLayersRendering = null;
            return;
        }

        baseline.OriginalGranularLayersRendering ??= entity.Comp.GranularLayersRendering;
        _sprite.SetGranularLayersRendering(entity.AsNullable(), true);
        var count = entity.Comp.AllLayers.Count();
        for (var i = 0; i < count; i++)
        {
            if (!_sprite.TryGetLayer(entity.AsNullable(), i, out var layer, false))
                continue;

            // Native directional welds, docking clamps and unrelated overlays retain their own strategy.
            var actual = layer.ActualRsi;
            var themed = actual != null && (actual == body || actual == effects)
                && actual.TryGetState(layer.State, out var state) && state.RsiDirections == RsiDirectionType.Dir1;
            if (!themed)
            {
                if (baseline.OriginalLayerStrategies.Remove(layer, out var original))
                    _sprite.LayerSetRenderingStrategy(layer, original);
                continue;
            }

            baseline.OriginalLayerStrategies.TryAdd(layer, layer.RenderingStrategy);
            var target = snap ? LayerRenderingStrategy.SnapToCardinals : LayerRenderingStrategy.Default;
            if (layer.RenderingStrategy != target)
                _sprite.LayerSetRenderingStrategy(layer, target);
        }
    }
}
