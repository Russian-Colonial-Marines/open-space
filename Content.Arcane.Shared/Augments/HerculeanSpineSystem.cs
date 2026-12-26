// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.Shared.Damage.Prototypes;
using Content.Shared.Gravity;
using Content.Shared.Movement.Components;
using Content.Shared.Stunnable;
using Content.Shared.Throwing;
using Content.Trauma.Common.Weapons;
using Robust.Shared.Network;
using Robust.Shared.Prototypes;

namespace Content.Arcane.Shared.Augments;

public sealed partial class HerculeanSpineSystem : EntitySystem
{
    private static readonly ProtoId<DamageTypePrototype> Blunt = "Blunt";

    [Dependency] private SharedGravitySystem _gravity = default!;
    [Dependency] private INetManager _net = default!;

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<HerculeanSpineComponent, GetStandUpTimeEvent>(OnGetStandUpTime);
        SubscribeLocalEvent<HerculeanSpineComponent, BeforeThrowEvent>(OnBeforeThrow);
        SubscribeLocalEvent<HerculeanSpineComponent, GetUserMeleeDamageEvent>(OnGetMeleeDamage);
        SubscribeLocalEvent<HerculeanSpineComponent, IsWeightlessEvent>(OnIsWeightless);
        SubscribeLocalEvent<HerculeanSpineComponent, ComponentStartup>(OnStartup);
        SubscribeLocalEvent<HerculeanSpineComponent, ComponentShutdown>(OnShutdown);
    }

    private void OnGetStandUpTime(Entity<HerculeanSpineComponent> ent, ref GetStandUpTimeEvent args)
    {
        args.DoAfterTime *= ent.Comp.AthleticsMultiplier;
    }

    private void OnBeforeThrow(Entity<HerculeanSpineComponent> ent, ref BeforeThrowEvent args)
    {
        if (args.PlayerUid == ent.Owner)
            args.ThrowSpeed *= ent.Comp.ThrowSpeedMultiplier;
    }

    private void OnGetMeleeDamage(Entity<HerculeanSpineComponent> ent, ref GetUserMeleeDamageEvent args)
    {
        if (args.Weapon == ent.Owner && ent.Comp.UnarmedDamageBonus > 0)
            args.Damage.DamageDict[Blunt] = args.Damage.DamageDict.GetValueOrDefault(Blunt) + ent.Comp.UnarmedDamageBonus;
    }

    private void OnIsWeightless(Entity<HerculeanSpineComponent> ent, ref IsWeightlessEvent args)
    {
        if (args.Handled || !ent.Comp.PersonalGravity || ent.Comp.LifeStage >= ComponentLifeStage.Stopping
            || Transform(ent).GridUid == null)
            return;

        args.IsWeightless = false;
        args.Handled = true;
    }

    private void OnStartup(Entity<HerculeanSpineComponent> ent, ref ComponentStartup args)
    {
        if (_net.IsServer && ent.Comp.PersonalGravity && HasComp<GravityAffectedComponent>(ent))
            _gravity.RefreshWeightless(ent.Owner);
    }

    private void OnShutdown(Entity<HerculeanSpineComponent> ent, ref ComponentShutdown args)
    {
        if (_net.IsServer && ent.Comp.PersonalGravity && !TerminatingOrDeleted(ent) && HasComp<GravityAffectedComponent>(ent))
            _gravity.RefreshWeightless(ent.Owner);
    }
}
