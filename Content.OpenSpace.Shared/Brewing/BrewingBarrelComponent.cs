using Content.Shared.Chemistry.Reagent;
using Content.Shared.FixedPoint;

namespace Content.OpenSpace.Shared.Brewing;

[RegisterComponent]
public sealed partial class BrewingBarrelComponent : Component
{
    [DataField(required: true)]
    public List<BeerRecipe> Recipes = new();

    [DataField]
    public FixedPoint2 Volume;

    [DataField]
    public int Batch = -1;

    [DataField]
    public float Remaining;

    public const int Capacity = 300;
    public const int WheatRequired = 3;

    public int Match(int wheat, int hops, int yeast)
    {
        if (wheat != WheatRequired || yeast != 1)
            return -1;

        return Recipes.FindIndex(recipe => recipe.Hops == hops);
    }
}

[DataDefinition]
public sealed partial class BeerRecipe
{
    [DataField(required: true)]
    public ProtoId<ReagentPrototype> Beer;

    [DataField]
    public int Hops;

    [DataField(required: true)]
    public int Seconds;
}

[Serializable, NetSerializable]
public enum BrewingUiKey : byte
{
    Key,
}

[Serializable, NetSerializable]
public enum BrewingVisuals : byte
{
    Stage,
}

[Serializable, NetSerializable]
public enum BrewStage : byte
{
    Empty,
    Loaded,
    Brewing,
    Ready,
}

[Serializable, NetSerializable]
public enum BrewingStatus : byte
{
    Available,
    Anchor,
    Water,
    Wheat,
    Yeast,
    Hops,
    NoRecipes,
    Fermenting,
    Ready,
}

[Serializable, NetSerializable]
public sealed class BrewingState(BrewingStatus status, int hops, bool canUnload) : BoundUserInterfaceState
{
    public readonly BrewingStatus Status = status;
    public readonly int Hops = hops;
    public readonly bool CanUnload = canUnload;
}

[Serializable, NetSerializable]
public sealed class StartBrewingMessage : BoundUserInterfaceMessage;

[Serializable, NetSerializable]
public sealed class UnloadBrewingMessage : BoundUserInterfaceMessage;
