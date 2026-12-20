using System.Linq;
using Content.OpenSpace.Shared.Brewing;
using Content.Server.Fluids.EntitySystems;
using Content.Shared.Chemistry.Components;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.Destructible;
using Content.Shared.FixedPoint;
using Content.Shared.Interaction;
using Content.Shared.Popups;
using Robust.Shared.Containers;

namespace Content.OpenSpace.Server.Brewing;

public sealed partial class BrewingBarrelSystem : EntitySystem
{
    [Dependency] private PuddleSystem _puddles = default!;
    [Dependency] private SharedContainerSystem _containers = default!;
    [Dependency] private SharedSolutionContainerSystem _solutions = default!;
    [Dependency] private SharedAppearanceSystem _appearance = default!;
    [Dependency] private SharedPopupSystem _popup = default!;
    [Dependency] private SharedUserInterfaceSystem _ui = default!;

    private const string Wheat = "WheatBushel";
    private const string Hops = "OpenSpaceHops";
    private const string Yeast = "OpenSpaceYeast";

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<BrewingBarrelComponent, DestructionEventArgs>(OnDestroyed);
        SubscribeLocalEvent<BrewingBarrelComponent, InteractUsingEvent>(OnUse);
        SubscribeLocalEvent<BrewingBarrelComponent, AnchorStateChangedEvent>(OnAnchorChanged);
        SubscribeLocalEvent<BrewingBarrelComponent, BoundUIOpenedEvent>((uid, comp, args) => OnOpen((uid, comp), args));
        SubscribeLocalEvent<BrewingBarrelComponent, StartBrewingMessage>((uid, comp, args) => OnStart((uid, comp), args));
        SubscribeLocalEvent<BrewingBarrelComponent, UnloadBrewingMessage>((uid, comp, args) => OnUnload((uid, comp), args));
    }

    private Container Ingredients(EntityUid uid) => _containers.EnsureContainer<Container>(uid, "grain");

    private (int Wheat, int Hops, int Yeast, int Recipe) Read(Entity<BrewingBarrelComponent> ent)
    {
        var wheat = 0;
        var hops = 0;
        var yeast = 0;
        foreach (var item in Ingredients(ent.Owner).ContainedEntities)
        {
            switch (Prototype(item)?.ID)
            {
                case Wheat: wheat++; break;
                case Hops: hops++; break;
                case Yeast: yeast++; break;
            }
        }

        return (wheat, hops, yeast, ent.Comp.Match(wheat, hops, yeast));
    }

    private void OnAnchorChanged(EntityUid uid, BrewingBarrelComponent component, AnchorStateChangedEvent args)
    {
        if (!TerminatingOrDeleted(uid))
            Refresh((uid, component));
    }

    private void OnOpen(Entity<BrewingBarrelComponent> ent, BoundUIOpenedEvent args) => Refresh(ent);

    private BrewingStatus GetStatus(Entity<BrewingBarrelComponent> ent,
        (int Wheat, int Hops, int Yeast, int Recipe) state)
    {
        var c = ent.Comp;
        if (c.Batch >= 0 && c.Remaining <= 0)
            return BrewingStatus.Ready;
        if (!Transform(ent.Owner).Anchored)
            return BrewingStatus.Anchor;
        if (c.Batch >= 0)
            return BrewingStatus.Fermenting;
        if (c.Recipes.Count == 0)
            return BrewingStatus.NoRecipes;
        if (c.Volume != BrewingBarrelComponent.Capacity)
            return BrewingStatus.Water;
        if (state.Wheat != BrewingBarrelComponent.WheatRequired)
            return BrewingStatus.Wheat;
        if (state.Yeast != 1)
            return BrewingStatus.Yeast;
        return state.Recipe < 0 ? BrewingStatus.Hops : BrewingStatus.Available;
    }

    private void Refresh(Entity<BrewingBarrelComponent> ent)
    {
        var state = Read(ent);
        var c = ent.Comp;
        var hasIngredients = state.Wheat + state.Hops + state.Yeast > 0;
        var stage = c.Volume > 0 || hasIngredients ? BrewStage.Loaded : BrewStage.Empty;
        if (c.Batch >= 0 && c.Remaining <= 0)
            stage = BrewStage.Ready;
        else if (c.Remaining > 0 && Transform(ent.Owner).Anchored)
            stage = BrewStage.Brewing;

        _appearance.SetData(ent.Owner, BrewingVisuals.Stage, stage);
        _ui.SetUiState(ent.Owner, BrewingUiKey.Key,
            new BrewingState(GetStatus(ent, state), state.Hops, c.Batch < 0 && hasIngredients));
    }

    private bool CanTransfer(EntityUid from, EntityUid to, EntityUid user)
    {
        var attempt = new SolutionTransferAttemptEvent(from, to);
        RaiseLocalEvent(from, ref attempt);
        if (attempt.CancelReason is { } sourceReason)
        {
            _popup.PopupEntity(sourceReason, from, user);
            return false;
        }

        RaiseLocalEvent(to, ref attempt);
        if (attempt.CancelReason is not { } targetReason)
            return true;

        _popup.PopupEntity(targetReason, to, user);
        return false;
    }

    private void OnUse(Entity<BrewingBarrelComponent> ent, ref InteractUsingEvent args)
    {
        if (args.Handled)
            return;

        var c = ent.Comp;
        var item = args.Used;
        if (c.Batch >= 0)
        {
            if (c.Remaining > 0 || !_solutions.TryGetRefillableSolution(item, out var target, out var cup))
                return;

            args.Handled = true;
            if (!CanTransfer(ent.Owner, item, args.User))
                return;

            var amount = FixedPoint2.Min(c.Volume, cup.AvailableVolume);
            if (amount <= 0)
            {
                _popup.PopupEntity(Loc.GetString("comp-solution-transfer-is-full", ("target", item)), item, args.User);
                return;
            }

            _solutions.TryAddReagent(target.Value, c.Recipes[c.Batch].Beer.Id, amount, out var poured);
            c.Volume -= poured;
            if (c.Volume == 0)
                c.Batch = -1;
        }
        else if (Prototype(item)?.ID is Wheat or Hops or Yeast)
        {
            args.Handled = true;
            var state = Read(ent);
            var allowed = Prototype(item)?.ID switch
            {
                Wheat => state.Wheat < BrewingBarrelComponent.WheatRequired,
                Hops => c.Recipes.Any(recipe => state.Hops < recipe.Hops),
                Yeast => state.Yeast == 0,
                _ => false,
            };
            if (!allowed || !_containers.Insert(item, Ingredients(ent.Owner)))
            {
                _popup.PopupEntity(Loc.GetString("brew-limit"), ent.Owner, args.User);
                return;
            }
        }
        else if (_solutions.TryGetDrainableSolution(item, out var source, out var liquid))
        {
            args.Handled = true;
            if (!CanTransfer(item, ent.Owner, args.User))
                return;

            if (liquid.Volume <= 0)
            {
                _popup.PopupEntity(Loc.GetString("comp-solution-transfer-is-empty", ("target", item)), item, args.User);
                return;
            }

            if (c.Volume >= BrewingBarrelComponent.Capacity)
            {
                _popup.PopupEntity(Loc.GetString("brew-full"), ent.Owner, args.User);
                return;
            }

            if (liquid.GetTotalPrototypeQuantity("Water") != liquid.Volume)
            {
                _popup.PopupEntity(Loc.GetString("brew-water-only"), ent.Owner, args.User);
                return;
            }

            var amount = FixedPoint2.Min(BrewingBarrelComponent.Capacity - c.Volume, liquid.Volume);
            c.Volume += _solutions.RemoveReagent(source.Value, "Water", amount);
        }
        else
            return;

        Refresh(ent);
    }

    private void OnUnload(Entity<BrewingBarrelComponent> ent, UnloadBrewingMessage args)
    {
        if (ent.Comp.Batch >= 0 || !_ui.IsUiOpen(ent.Owner, BrewingUiKey.Key, args.Actor))
            return;

        DropIngredients(ent.Owner);
        Refresh(ent);
    }

    private void DropIngredients(EntityUid uid)
    {
        if (!_containers.TryGetContainer(uid, "grain", out var bin))
            return;

        foreach (var item in bin.ContainedEntities.ToArray())
            _containers.Remove(item, bin);
    }

    private void OnDestroyed(EntityUid uid, BrewingBarrelComponent barrel, DestructionEventArgs args)
    {
        if (barrel.Batch < 0)
            DropIngredients(uid);

        if (barrel.Volume <= 0)
            return;

        // Only a finished batch can dispense beer, even when the barrel breaks.
        var reagent = barrel.Batch >= 0 && barrel.Remaining <= 0
            ? barrel.Recipes[barrel.Batch].Beer.Id
            : "Water";
        var spill = new Solution(reagent, barrel.Volume);
        barrel.Volume = FixedPoint2.Zero;
        _puddles.TrySpillAt(Transform(uid).Coordinates, spill, out _);
    }

    private void OnStart(Entity<BrewingBarrelComponent> ent, StartBrewingMessage args)
    {
        var c = ent.Comp;
        if (!_ui.IsUiOpen(ent.Owner, BrewingUiKey.Key, args.Actor))
            return;

        var state = Read(ent);
        if (GetStatus(ent, state) != BrewingStatus.Available)
            return;

        c.Batch = state.Recipe;
        c.Remaining = c.Recipes[c.Batch].Seconds;
        foreach (var item in Ingredients(ent.Owner).ContainedEntities.ToArray())
            Del(item);
        Refresh(ent);
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);
        var query = EntityQueryEnumerator<BrewingBarrelComponent>();
        while (query.MoveNext(out var uid, out var c))
        {
            if (c.Remaining <= 0 || !Transform(uid).Anchored)
                continue;

            c.Remaining = Math.Max(0, c.Remaining - frameTime);
            if (c.Remaining == 0)
                Refresh((uid, c));
        }
    }
}
