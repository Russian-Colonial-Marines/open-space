using Content.Client.Clothing.Systems;
using Content.Client.PDA;
using Content.OpenSpace.Shared.CardPdaPainter;
using Content.Shared.PDA;

namespace Content.OpenSpace.Client.CardPdaPainter;

public sealed partial class CardPdaVisualOverrideSystem : EntitySystem
{
    [Dependency] private IPrototypeManager _prototype = default!;
    [Dependency] private UserInterfaceSystem _ui = default!;

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<CardPdaVisualOverrideComponent, AfterAutoHandleStateEvent>(OnHandleState);
        SubscribeLocalEvent<CardPdaVisualOverrideComponent, ComponentStartup>(OnStartup);
    }

    private void OnHandleState(Entity<CardPdaVisualOverrideComponent> ent, ref AfterAutoHandleStateEvent args)
    {
        UpdateVisuals(ent);
    }

    private void OnStartup(Entity<CardPdaVisualOverrideComponent> ent, ref ComponentStartup args)
    {
        UpdateVisuals(ent);
    }

    private void UpdateVisuals(Entity<CardPdaVisualOverrideComponent> ent)
    {
        if (ent.Comp.VisualPrototype is not { } visualPrototype ||
            !_prototype.TryIndex<EntityPrototype>(visualPrototype, out var prototype))
        {
            return;
        }

        // Sprite data is client-side, so the server stores only the template prototype ID.
        if (TryComp<SpriteComponent>(ent, out var sprite) &&
            prototype.TryGetComponent<SpriteComponent>(out var otherSprite, Factory))
        {
            sprite.CopyFrom(otherSprite);
        }

        // PDA windows use these colors for their frame and interior CRT theme, so copy them along with the world sprite.
        if (TryComp<PdaBorderColorComponent>(ent, out var borderColor))
        {
            if (prototype.TryGetComponent<PdaBorderColorComponent>(out var otherBorderColor, Factory))
            {
                borderColor.BorderColor = otherBorderColor.BorderColor;
                borderColor.AccentHColor = otherBorderColor.AccentHColor;
                borderColor.AccentVColor = otherBorderColor.AccentVColor;
                borderColor.AccentEdgeColor = otherBorderColor.AccentEdgeColor;
                borderColor.InterfaceColor = otherBorderColor.InterfaceColor;
                borderColor.TextColor = otherBorderColor.TextColor;
                borderColor.AccentOverlays = [.. otherBorderColor.AccentOverlays];
            }
            else
            {
                borderColor.BorderColor = "#717059";
                borderColor.AccentHColor = null;
                borderColor.AccentVColor = null;
                borderColor.AccentEdgeColor = null;
                borderColor.InterfaceColor = null;
                borderColor.TextColor = null;
                borderColor.AccentOverlays.Clear();
            }
        }

        // Re-apply PDA skin layers and theme overrides (PdaSkinSystem listens to this event).
        var ev = new ChameleonSpriteUpdatedEvent(prototype);
        RaiseLocalEvent(ent, ref ev);

        if (_ui.TryGetOpenUi<PdaBoundUserInterface>(ent.Owner, PdaUiKey.Key, out var bui))
            bui.RefreshTheme();
    }
}
