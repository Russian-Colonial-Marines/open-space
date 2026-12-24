// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.Medical.Common.Body;
using Content.Server.Atmos.EntitySystems;
using Content.Server.Movement.Systems;
using Content.Shared.Actions;
using Content.Shared.Atmos.Components;
using Content.Shared.Body;
using Content.Shared.Body.Components;
using Content.Shared.FixedPoint;
using Content.Shared.Gravity;
using Content.Shared.Movement.Components;
using Content.Shared.Popups;
using Content.Shared.Standing;
using Content.Shared.Toggleable;
using Content.Trauma.Shared.Xenomorphs.Plasma;
using Robust.Shared.Collections;
using Robust.Shared.Timing;

namespace Content.Arcane.Server.Augments;

public sealed partial class CyberThrustersSystem : EntitySystem
{
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private AtmosphereSystem _atmos = default!;
    [Dependency] private GasTankSystem _gasTank = default!;
    [Dependency] private JetpackSystem _jetpack = default!;
    [Dependency] private SharedPlasmaSystem _plasma = default!;
    [Dependency] private SharedActionsSystem _actions = default!;
    [Dependency] private SharedGravitySystem _gravity = default!;
    [Dependency] private SharedPopupSystem _popup = default!;
    [Dependency] private StandingStateSystem _standing = default!;

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<CyberThrustersComponent, OrganEnabledEvent>(OnEnabled);
        SubscribeLocalEvent<CyberThrustersComponent, OrganDisabledEvent>(OnDisabled);
        SubscribeLocalEvent<CyberThrustersComponent, ToggleActionEvent>(OnToggle);
        SubscribeLocalEvent<CyberThrustersComponent, ComponentShutdown>(OnShutdown);
        SubscribeLocalEvent<ActiveJetpackComponent, ComponentShutdown>(OnJetpackDisabled);
    }

    private void OnEnabled(Entity<CyberThrustersComponent> ent, ref OrganEnabledEvent args)
        => _actions.AddAction(args.Body, ref ent.Comp.Action, ent.Comp.ToggleAction, ent);

    private void OnDisabled(Entity<CyberThrustersComponent> ent, ref OrganDisabledEvent args)
        => Disable(ent);

    private void OnShutdown(Entity<CyberThrustersComponent> ent, ref ComponentShutdown args)
        => Disable(ent);

    private void OnJetpackDisabled(Entity<ActiveJetpackComponent> ent, ref ComponentShutdown args)
    {
        if (TryComp<CyberThrustersComponent>(ent, out var thrusters))
            _actions.SetToggled(thrusters.Action, false);
    }

    private void Disable(Entity<CyberThrustersComponent> ent)
    {
        if (TryComp<JetpackComponent>(ent, out var jetpack) && jetpack.JetpackUser is { } user)
            _jetpack.SetEnabled(ent, jetpack, false, user);

        _actions.RemoveAction(ent.Comp.Action);
        ent.Comp.Action = null;
    }

    private void OnToggle(Entity<CyberThrustersComponent> ent, ref ToggleActionEvent args)
    {
        if (args.Handled || !TryComp<OrganComponent>(ent, out var organ)
            || !HasComp<EnabledOrganComponent>(ent) || organ.Body != args.Performer
            || !TryComp<JetpackComponent>(ent, out var jetpack))
            return;

        args.Handled = true;
        var user = args.Performer;
        if (HasComp<ActiveJetpackComponent>(ent))
        {
            _jetpack.SetEnabled(ent, jetpack, false, user);
            _popup.PopupEntity(Loc.GetString("cyber-thrusters-off"), user, user);
            return;
        }

        if (!_gravity.IsWeightless(user))
        {
            _popup.PopupEntity(Loc.GetString("jetpack-no-station"), user, user);
            return;
        }

        if (_standing.IsDown(user))
        {
            _popup.PopupEntity(Loc.GetString("jetpack-is-down"), user, user);
            return;
        }

        if (!TryUsePropellant((ent, ent.Comp, jetpack), user, false))
        {
            _popup.PopupEntity(Loc.GetString("cyber-thrusters-no-propellant"), user, user);
            return;
        }

        _jetpack.SetEnabled(ent, jetpack, true, user);
        if (!HasComp<ActiveJetpackComponent>(ent))
            return;

        _actions.SetToggled(ent.Comp.Action, true);
        _popup.PopupEntity(Loc.GetString("cyber-thrusters-on"), user, user);
    }

    private bool TryUsePropellant(Entity<CyberThrustersComponent, JetpackComponent> ent, EntityUid body, bool consume)
    {
        var environment = _atmos.GetContainingMixture(body);
        if (environment != null && environment.Pressure > ent.Comp1.MinEnvironmentPressure)
            return true;

        FixedPoint2 plasmaCost = ent.Comp1.PlasmaUsage;
        if (_plasma.HasPlasma(body, plasmaCost) && (!consume || _plasma.ChangePlasmaAmount(body, -plasmaCost)))
            return true;

        if (!TryComp<InternalsComponent>(body, out var internals)
            || internals.GasTankEntity is not { } tankUid
            || !TryComp<GasTankComponent>(tankUid, out var tank)
            || tank.Air.TotalMoles < ent.Comp2.MoleUsage)
            return false;

        if (!consume)
            return true;

        var used = _gasTank.RemoveAir((tankUid, tank), ent.Comp2.MoleUsage);
        return used != null && MathHelper.CloseTo(used.TotalMoles, ent.Comp2.MoleUsage, ent.Comp2.MoleUsage / 100);
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        var toDisable = new ValueList<(EntityUid Uid, JetpackComponent Jetpack, EntityUid Body)>();
        var query = EntityQueryEnumerator<ActiveJetpackComponent, CyberThrustersComponent, JetpackComponent, OrganComponent>();
        while (query.MoveNext(out var uid, out var active, out var thrusters, out var jetpack, out var organ))
        {
            if (_timing.CurTime < active.TargetTime || jetpack.JetpackUser is not { } body)
                continue;

            active.TargetTime = _timing.CurTime + TimeSpan.FromSeconds(active.EffectCooldown);
            if (organ.Body != body || !HasComp<EnabledOrganComponent>(uid) ||
                !_gravity.IsWeightless(body) || !TryUsePropellant((uid, thrusters, jetpack), body, true))
                toDisable.Add((uid, jetpack, body));
        }

        foreach (var (uid, jetpack, body) in toDisable)
        {
            _jetpack.SetEnabled(uid, jetpack, false, body);
        }
    }
}
