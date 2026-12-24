using Content.Arcane.Shared.PoliceTape;

namespace Content.Arcane.Client.PoliceTape;

public sealed partial class PoliceTapeVisualizerSystem : VisualizerSystem<PoliceTapeVisualComponent>
{
    protected override void OnAppearanceChange(EntityUid uid, PoliceTapeVisualComponent component, ref AppearanceChangeEvent args)
    {
        if (args.Sprite is not { } sprite ||
            !SpriteSystem.LayerMapTryGet((uid, sprite), "seal", out var layer, false))
            return;

        var stamped = AppearanceSystem.TryGetData<Color>(uid, PoliceTapeVisuals.StampColor, out var ink, args.Component);
        SpriteSystem.LayerSetVisible((uid, sprite), layer, stamped);
        if (stamped)
            SpriteSystem.LayerSetColor((uid, sprite), layer, ink);
    }
}
