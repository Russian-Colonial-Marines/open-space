using System.Linq;
using Content.OpenSpace.Shared.Brewing;
using JetBrains.Annotations;
using Robust.Client.UserInterface.CustomControls;

namespace Content.OpenSpace.Client.Brewing;

[UsedImplicitly]
public sealed partial class BrewingBoundUserInterface(EntityUid owner, Enum uiKey) : BoundUserInterface(owner, uiKey)
{
    private BrewingWindow? _window;
    private BrewingState? _state;

    protected override void Open()
    {
        base.Open();
        _window = this.CreateWindow<BrewingWindow>();
        _window.Start.OnPressed += _ => SendMessage(new StartBrewingMessage());
        _window.Unload.OnPressed += _ => SendMessage(new UnloadBrewingMessage());
        Refresh();
    }

    protected override void UpdateState(BoundUserInterfaceState state)
    {
        base.UpdateState(state);
        _state = (BrewingState) state;
        Refresh();
    }

    private void Refresh()
    {
        if (_window is not { } window || _state is not { } state)
            return;

        window.Start.Disabled = state.Status != BrewingStatus.Available;
        window.Start.ToolTip = state.Status switch
        {
            BrewingStatus.Anchor => Loc.GetString("brew-anchor"),
            BrewingStatus.Water => Loc.GetString("brew-water", ("amount", BrewingBarrelComponent.Capacity)),
            BrewingStatus.Wheat => Loc.GetString("brew-grain", ("amount", BrewingBarrelComponent.WheatRequired)),
            BrewingStatus.Yeast => Loc.GetString("brew-yeast"),
            BrewingStatus.Hops => Loc.GetString("brew-hops", ("count", state.Hops),
                ("allowed", string.Join(", ", EntMan.GetComponent<BrewingBarrelComponent>(Owner)
                    .Recipes.Select(recipe => recipe.Hops).Distinct().Order()))),
            BrewingStatus.NoRecipes => Loc.GetString("brew-no-recipes"),
            BrewingStatus.Fermenting => Loc.GetString("brew-running"),
            BrewingStatus.Ready => Loc.GetString("brew-ready"),
            _ => null,
        };
        window.Unload.Disabled = !state.CanUnload;
    }
}

public sealed class BrewingWindow : DefaultWindow
{
    public readonly Button Start = new() { Text = Loc.GetString("brew-start"), Disabled = true };
    public readonly Button Unload = new() { Text = Loc.GetString("brew-unload"), Disabled = true };

    public BrewingWindow()
    {
        Title = Loc.GetString("brew-title");
        MinSize = new Vector2(260, 120);
        var column = new BoxContainer
        {
            Orientation = BoxContainer.LayoutOrientation.Vertical,
            SeparationOverride = 7,
            Margin = new Thickness(12),
        };
        Contents.AddChild(column);
        column.AddChild(Start);
        column.AddChild(Unload);
    }
}
