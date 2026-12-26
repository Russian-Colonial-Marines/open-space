using Content.Goobstation.Shared.Vehicles;
using Content.Shared.Buckle;
using Content.Shared.Chemistry.Components;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.Chemistry.Events;
using Content.Shared.Chemistry.Reagent;
using Content.Shared.Containers.ItemSlots;
using Content.Shared.Interaction;
using Content.Shared.Nutrition.Components;
using Content.Shared.Popups;
using Content.Shared.Verbs;

namespace Content.Arcane.Shared.Vehicles;

/// <summary>
/// Reserve Alt+click on both prediction sides. The server alone validates and runs the engine.
/// </summary>
public sealed partial class PitbikeIgnitionSystem : EntitySystem
{
    [Dependency] private SharedPopupSystem _popup = default!;
    [Dependency] private SharedSolutionContainerSystem _solutions = default!;
    [Dependency] private InjectorSystem _injector = default!;

    public static readonly ProtoId<ReagentPrototype> Fuel = "WeldingFuel";

    /// <inheritdoc />
    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<PitbikeComponent, GetVerbsEvent<AlternativeVerb>>(OnVerbs);
        SubscribeLocalEvent<PitbikeComponent, StrapRiderMoveAttemptEvent>(OnRiderMoveAttempt);
        SubscribeLocalEvent<PitbikeComponent, SolutionTransferAttemptEvent>(OnRefill);
        SubscribeLocalEvent<PitbikeComponent, TargetBeforeInjectEvent>(OnBeforeInject);
        SubscribeLocalEvent<PitbikeComponent, ItemSlotEjectAttemptEvent>(OnKeyEjectAttempt);
        SubscribeLocalEvent<SolutionSpikerComponent, BeforeRangedInteractEvent>(OnSolidRefill);
    }

    private void OnRiderMoveAttempt(Entity<PitbikeComponent> bike, ref StrapRiderMoveAttemptEvent args)
    {
        if (TryComp<VehicleComponent>(bike, out var vehicle) && (!vehicle.EngineRunning || vehicle.IsBroken))
            args.Movement.Cancel();
    }

    // A non-drainable fuel tank must not be permanently jammed by pouring water into it.
    private void OnRefill(Entity<PitbikeComponent> ent, ref SolutionTransferAttemptEvent args)
    {
        if (args.To != ent.Owner || args.CancelReason != null)
            return;

        var solution = args.SourceSolution;
        if (solution is null)
            _solutions.TryGetDrainableSolution(args.From, out _, out solution);

        if (solution is null || solution.GetTotalPrototypeQuantity(Fuel) != solution.Volume)
            args.Cancel(Loc.GetString("pitbike-wrong-fuel"));
    }

    private void OnBeforeInject(Entity<PitbikeComponent> ent, ref TargetBeforeInjectEvent args)
    {
        if (args.Cancelled || !TryComp<InjectorComponent>(args.UsedInjector, out var injector))
            return;

        // Syringes may ignore ordinary container lids, but not the fuel cap.
        if (TryComp<OpenableComponent>(ent.Owner, out var cap) && !cap.Opened)
        {
            args.OverrideMessage = Loc.GetString(cap.ClosedPopup, ("owner", ent.Owner));
            args.Cancel();
            return;
        }

        if (_injector.GetSolution((args.UsedInjector, injector)) is { } solution
            && solution.GetTotalPrototypeQuantity(Fuel) == solution.Volume)
            return;

        args.OverrideMessage = Loc.GetString("pitbike-wrong-fuel");
        args.Cancel();
    }

    // Solid reagents bypass SolutionTransferSystem. Intercept the held item's normal interaction
    // before it is consumed; other refillable containers retain their existing behavior.
    private void OnSolidRefill(Entity<SolutionSpikerComponent> ent, ref BeforeRangedInteractEvent args)
    {
        if (args.Handled || !args.CanReach || args.Target is not { } target || !HasComp<PitbikeComponent>(target))
            return;

        args.Handled = true;
        _popup.PopupClient(Loc.GetString("pitbike-wrong-fuel"), target, args.User);
    }

    private void OnKeyEjectAttempt(Entity<PitbikeComponent> bike, ref ItemSlotEjectAttemptEvent args)
    {
        if (args.Slot.ID == bike.Comp.IgnitionSlot
            && TryComp<VehicleComponent>(bike.Owner, out var vehicle)
            && vehicle.Driver is { } driver
            && args.User != driver)
            args.Cancelled = true;
    }

    private void OnVerbs(Entity<PitbikeComponent> ent, ref GetVerbsEvent<AlternativeVerb> args)
    {
        if (!args.CanAccess || !args.CanInteract || args.Hands == null || !TryComp<VehicleComponent>(ent.Owner, out var vehicle))
            return;

        if (vehicle.EngineRunning && vehicle.Driver is { } driver && args.User != driver)
            return;

        var user = args.User;
        args.Verbs.Add(new AlternativeVerb
        {
            Text = Loc.GetString(vehicle.EngineRunning ? "pitbike-stop" : "pitbike-start"),
            // Higher than the standard cap (3) and ignition slot (0) verbs.
            Priority = 20,
            Act = () =>
            {
                var ev = new PitbikeIgnitionEvent(user);
                RaiseLocalEvent(ent.Owner, ref ev);
            },
        });
    }
}

[ByRefEvent]
public readonly record struct PitbikeIgnitionEvent(EntityUid User);
