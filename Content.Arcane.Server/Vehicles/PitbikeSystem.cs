using Content.Arcane.Shared.Vehicles;
using Content.Goobstation.Shared.Vehicles;
using Content.Server.Atmos.EntitySystems;
using Content.Server.Fluids.EntitySystems;
using Content.Shared.ActionBlocker;
using Content.Shared.Atmos;
using Content.Shared.Audio;
using Content.Shared.Buckle;
using Content.Shared.Buckle.Components;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.Containers.ItemSlots;
using Content.Shared.Examine;
using Content.Shared.Interaction;
using Content.Shared.Movement.Components;
using Content.Shared.Movement.Systems;
using Content.Shared.Nutrition.EntitySystems;
using Content.Shared.Popups;
using Content.Trauma.Common.TileMovement;
using Robust.Shared.Containers;
using Robust.Shared.Physics.Components;
using Robust.Shared.Timing;

namespace Content.Arcane.Server.Vehicles;

public sealed partial class PitbikeSystem : EntitySystem
{
    [Dependency] private SharedMoverController _mover = default!;
    [Dependency] private SharedSolutionContainerSystem _solutions = default!;
    [Dependency] private ItemSlotsSystem _slots = default!;
    [Dependency] private ActionBlockerSystem _actionBlocker = default!;
    [Dependency] private SharedInteractionSystem _interaction = default!;
    [Dependency] private SharedPopupSystem _popup = default!;
    [Dependency] private OpenableSystem _caps = default!;
    [Dependency] private AtmosphereSystem _atmos = default!;
    [Dependency] private PuddleSystem _puddles = default!;
    [Dependency] private SharedAmbientSoundSystem _ambient = default!;
    [Dependency] private SharedAppearanceSystem _appearance = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private MetaDataSystem _metaData = default!;

    private const string Tank = "tank";
    private static readonly TimeSpan PulseInterval = TimeSpan.FromSeconds(1);

    /// <inheritdoc />
    public override void Initialize()
    {
        base.Initialize();
        InitializeImpact();
        InitializePaint();
        SubscribeLocalEvent<PitbikeComponent, StrappedEvent>(OnPitbikeStrapped);
        SubscribeLocalEvent<PitbikeComponent, PitbikeIgnitionEvent>(OnIgnition);
        SubscribeLocalEvent<PitbikeComponent, EntRemovedFromContainerMessage>(OnKeyRemoved);
        SubscribeLocalEvent<PitbikeComponent, ExaminedEvent>(OnExamine);
        SubscribeLocalEvent<PitbikeComponent, ComponentStartup>(OnStartup);
        SubscribeLocalEvent<PitbikeComponent, OpenableOpenedEvent>(OnCapOpened);
        SubscribeLocalEvent<PitbikeComponent, OpenableClosedEvent>(OnCapClosed);
    }

    private void OnPitbikeStrapped(Entity<PitbikeComponent> bike, ref StrappedEvent args)
    {
        if (TryComp<VehicleComponent>(bike, out var vehicle) && !vehicle.EngineRunning)
            StopRiderMovement(args.Buckle.Owner);
    }

    private void StopRiderMovement(EntityUid rider)
    {
        _actionBlocker.UpdateCanMove(rider);
        if (TryComp<PhysicsComponent>(rider, out var body))
            _impactPhysics.SetLinearVelocity(rider, Vector2.Zero, body: body);
    }

    private void OnStartup(Entity<PitbikeComponent> bike, ref ComponentStartup args)
    {
        // Map snapshots preserve repair progress, not an already running motor.
        if (TryComp<VehicleComponent>(bike, out var vehicle) && vehicle.EngineRunning)
            SetRunning(bike, false);

        if (!_caps.IsClosed(bike.Owner))
            StartSpillTimer(bike.Owner);
    }

    private void OnCapOpened(Entity<PitbikeComponent> bike, ref OpenableOpenedEvent args)
        => StartSpillTimer(bike.Owner);

    private void StartSpillTimer(EntityUid bike)
    {
        if (HasComp<PitbikeOpenFuelCapComponent>(bike))
            return;

        var cap = EnsureComp<PitbikeOpenFuelCapComponent>(bike);
        var remaining = TryComp<PitbikeFuelTimingComponent>(bike, out var saved)
            ? saved.SpillRemaining ?? PulseInterval
            : PulseInterval;
        cap.NextSpill = GetTimerTime(bike) + remaining;
    }

    private TimeSpan GetTimerTime(EntityUid bike) => _timing.CurTime - _metaData.GetPauseTime(bike);

    private void OnCapClosed(Entity<PitbikeComponent> bike, ref OpenableClosedEvent args)
    {
        if (!TryComp<PitbikeOpenFuelCapComponent>(bike.Owner, out var cap))
            return;

        var remaining = cap.NextSpill - GetTimerTime(bike.Owner);
        EnsureComp<PitbikeFuelTimingComponent>(bike.Owner).SpillRemaining =
            remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero;
        RemComp(bike.Owner, cap);
    }

    private void OnIgnition(Entity<PitbikeComponent> bike, ref PitbikeIgnitionEvent args)
    {
        if (!_actionBlocker.CanInteract(args.User, bike.Owner)
            || !_interaction.InRangeUnobstructed(args.User, bike.Owner)
            || !TryComp<VehicleComponent>(bike.Owner, out var vehicle))
            return;

        if (vehicle.EngineRunning)
        {
            if (vehicle.Driver is { } driver && args.User != driver)
                return;

            SetRunning(bike, false);
            return;
        }

        string? failure = null;
        if (_slots.GetItemOrNull(bike.Owner, bike.Comp.IgnitionSlot) == null)
            failure = "pitbike-no-key";
        else if (IsImpactDisabled(bike.Owner))
            failure = "pitbike-broken";
        else if (!_solutions.TryGetSolution(bike.Owner, Tank, out _, out var solution)
            || solution.GetTotalPrototypeQuantity(PitbikeIgnitionSystem.Fuel) < bike.Comp.Reserve + bike.Comp.FuelPerSecond)
            failure = "pitbike-low-fuel";

        if (failure != null)
        {
            _popup.PopupEntity(Loc.GetString(failure), bike.Owner, args.User);
            return;
        }

        SetRunning(bike, true);
    }

    private void OnKeyRemoved(Entity<PitbikeComponent> bike, ref EntRemovedFromContainerMessage args)
    {
        if (args.Container.ID == bike.Comp.IgnitionSlot)
            SetRunning(bike, false);
    }

    private void SetRunning(Entity<PitbikeComponent> bike, bool running)
    {
        if (!TryComp<VehicleComponent>(bike.Owner, out var vehicle) || TerminatingOrDeleted(bike.Owner))
            return;

        if (vehicle.EngineRunning != running)
        {
            vehicle.EngineRunning = running;
            Dirty(bike.Owner, vehicle);

            UpdateDriverRelay(bike.Owner, vehicle.Driver, running);
        }

        if (running)
        {
            if (!HasComp<PitbikeRunningComponent>(bike.Owner))
            {
                var state = EnsureComp<PitbikeRunningComponent>(bike.Owner);
                var remaining = TryComp<PitbikeFuelTimingComponent>(bike.Owner, out var saved)
                    ? saved.Remaining ?? PulseInterval
                    : PulseInterval;
                state.NextPulse = GetTimerTime(bike.Owner) + remaining;
            }

            _ambient.SetAmbience(bike.Owner, true);
            return;
        }

        if (TryComp<PitbikeRunningComponent>(bike.Owner, out var active))
        {
            var remaining = active.NextPulse - GetTimerTime(bike.Owner);
            EnsureComp<PitbikeFuelTimingComponent>(bike.Owner).Remaining =
                remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero;
            RemComp(bike.Owner, active);
        }
        _ambient.SetAmbience(bike.Owner, false);
        _appearance.SetData(bike.Owner, VehicleState.Animated, false);
    }

    private void UpdateDriverRelay(EntityUid bike, EntityUid? driver, bool running)
    {
        if (driver is not { } rider)
            return;

        // Unlike an automatic key slot, turning the ignition off leaves the rider seated.
        if (running)
        {
            _mover.SetRelay(rider, bike);
            if (HasComp<TileMovementComponent>(rider))
                EnsureComp<TileMovementComponent>(bike);

            return;
        }

        StopRiderMovement(rider);
        if (TryComp<RelayInputMoverComponent>(rider, out var relay) && relay.RelayEntity == bike)
            RemComp(rider, relay);

        RemComp<TileMovementComponent>(bike);
    }

    private void OnExamine(Entity<PitbikeComponent> bike, ref ExaminedEvent args)
    {
        if (!args.IsInDetailsRange || !TryComp<VehicleComponent>(bike.Owner, out var vehicle))
            return;

        args.PushMarkup(Loc.GetString(vehicle.EngineRunning ? "pitbike-examine-running" : "pitbike-examine-stopped"));
    }

    /// <inheritdoc />
    public override void Update(float frameTime)
    {
        base.Update(frameTime);
        var now = _timing.CurTime;
        var query = EntityQueryEnumerator<PitbikeRunningComponent, PitbikeComponent, PhysicsComponent, VehicleComponent>();
        while (query.MoveNext(out var uid, out var running, out var bike, out var physics, out var vehicle))
        {
            if (!vehicle.EngineRunning)
            {
                SetRunning((uid, bike), false);
                continue;
            }

            var speedSquared = physics.LinearVelocity.LengthSquared();
            var moving = speedSquared > 0.09f;
            if (running.Moving != moving)
            {
                running.Moving = moving;
                _appearance.SetData(uid, VehicleState.Animated, moving);
            }

            if (now < running.NextPulse)
                continue;
            running.NextPulse += PulseInterval;

            if (!_solutions.TryGetSolution(uid, Tank, out var tank, out var solution)
                || solution.GetTotalPrototypeQuantity(PitbikeIgnitionSystem.Fuel) < bike.Reserve + bike.FuelPerSecond)
            {
                SetRunning((uid, bike), false);
                continue;
            }

            _solutions.RemoveReagent(tank.Value, PitbikeIgnitionSystem.Fuel.Id, bike.FuelPerSecond);
            _atmos.AdjustTileMixture(uid, Gas.CarbonDioxide, bike.ExhaustMoles, excite: true);

            if (solution.GetTotalPrototypeQuantity(PitbikeIgnitionSystem.Fuel) <= bike.Reserve)
                SetRunning((uid, bike), false);
        }

        UpdateOpenTanks(now);
    }

    private void UpdateOpenTanks(TimeSpan now)
    {
        // Fuel also sloshes out of a fast, coasting bike after the key is removed.
        var openCaps = EntityQueryEnumerator<PitbikeOpenFuelCapComponent>();
        while (openCaps.MoveNext(out var uid, out var cap))
        {
            if (now < cap.NextSpill)
                continue;
            cap.NextSpill += PulseInterval;

            if (!TryComp<PitbikeComponent>(uid, out var bike)
                || !TryComp<PhysicsComponent>(uid, out var body)
                || body.LinearVelocity.LengthSquared() < bike.SpillSpeed * bike.SpillSpeed
                || !_solutions.TryGetSolution(uid, Tank, out var tank, out var solution)
                || solution.Volume <= 0)
                continue;

            _puddles.TrySpillAt(uid, _solutions.SplitSolution(tank.Value, bike.SpillPerSecond), out _, sound: false);
            if (HasComp<PitbikeRunningComponent>(uid) && solution.GetTotalPrototypeQuantity(PitbikeIgnitionSystem.Fuel) <= bike.Reserve)
                SetRunning((uid, bike), false);
        }
    }
}
