// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.Arcane.Common.Medical.Defibrillator;
using Content.Arcane.Common.Medical.Respiration;
using Content.Arcane.Server.Medical.Respiration;
using Content.Arcane.Shared.Medical.Heart;
using Content.Arcane.Shared.Medical.Respiration;
using Content.Medical.Common.Body;
using Content.Medical.Shared.Body;
using Content.Medical.Shared.Cybernetics;
using Content.Medical.Shared.Wounds;
using Content.Server.Body.Components;
using Content.Server.EUI;
using Content.Server.Ghost;
using Content.Shared.Atmos.Rotting;
using Content.Shared.Body;
using Content.Shared.Body.Components;
using Content.Shared.Body.Systems;
using Content.Shared.Damage;
using Content.Shared.Damage.Components;
using Content.Shared.Damage.Systems;
using Content.Shared.Emp;
using Content.Shared.FixedPoint;
using Content.Shared.Mind;
using Content.Shared.Mobs;
using Content.Shared.Mobs.Components;
using Content.Shared.Mobs.Systems;
using Content.Shared.Popups;
using Content.Shared.StatusEffectNew;
using Content.Shared.Traits.Assorted;
using Robust.Shared.Audio.Systems;
using Robust.Shared.Player;
using Robust.Shared.Timing;

namespace Content.Arcane.Server.Augments;

public sealed partial class ReviverImplantSystem : EntitySystem
{
    [Dependency] private BodySystem _body = default!;
    [Dependency] private BodyBloodstreamSystem _bodyBlood = default!;
    [Dependency] private BloodstreamSystem _blood = default!;
    [Dependency] private HeartRateSystem _heart = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private ISharedPlayerManager _player = default!;
    [Dependency] private EuiManager _eui = default!;
    [Dependency] private DamageableSystem _damageable = default!;
    [Dependency] private MobStateSystem _mobState = default!;
    [Dependency] private MobThresholdSystem _mobThreshold = default!;
    [Dependency] private SharedAudioSystem _audio = default!;
    [Dependency] private SharedMindSystem _mind = default!;
    [Dependency] private SharedPopupSystem _popup = default!;
    [Dependency] private SharedRottingSystem _rotting = default!;
    [Dependency] private StatusEffectsSystem _status = default!;

    // Healing can raise MobStateChangedEvent before the tick's full cost is known.
    private EntityUid? _treatingImplant;

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<MobStateChangedEvent>(OnMobStateChanged);
        SubscribeLocalEvent<OxygenKnockoutEndedEvent>(OnOxygenKnockoutEnded);
        SubscribeLocalEvent<WoundableComponent, BeforeDamageChangedEvent>(OnBeforeDamageChanged);
        SubscribeLocalEvent<ReviverImplantComponent, OrganGotRemovedEvent>(OnRemoved);
        SubscribeLocalEvent<ReviverImplantComponent, EmpPulseEvent>(OnEmp, after: [typeof(CyberneticsSystem)]);
    }

    private void OnBeforeDamageChanged(Entity<WoundableComponent> part, ref BeforeDamageChangedEvent args)
    {
        // Like TG's brute/burn healing, implant doses don't treat the underlying wounds.
        if (_treatingImplant is { } implant && args.Origin == implant)
            args.Damage.Flags |= DamageSpecifier.DamageFlags.NoWounds;
    }

    private void OnMobStateChanged(MobStateChangedEvent args)
    {
        if (args.NewMobState != MobState.Alive)
            return;

        foreach (var reviver in _body.GetOrgans<ReviverImplantComponent>(args.Target))
        {
            if (reviver.Owner == _treatingImplant || reviver.Comp.ReviveAt == null || reviver.Comp.SupportUntil != null)
                continue;

            if (IsOxygenKnockout(args.Target))
                continue;

            // A disabled implant cannot deliver support, so recharge from the external wake as before.
            if (HasComp<EnabledOrganComponent>(reviver.Owner))
                CompleteWake(reviver.Comp, args.Target);
            else
                FinishTreatment(reviver.Comp, args.Target);
        }
    }

    private void OnOxygenKnockoutEnded(OxygenKnockoutEndedEvent args)
    {
        var patient = args.Patient;
        if (TerminatingOrDeleted(patient) || !_mobState.IsAlive(patient))
            return;

        // Remember the wake even if a fresh injury incapacitates the patient before the next dose.
        foreach (var reviver in _body.GetOrgans<ReviverImplantComponent>(patient))
        {
            if (reviver.Owner == _treatingImplant || reviver.Comp.ReviveAt == null || reviver.Comp.SupportUntil != null)
                continue;

            CompleteWake(reviver.Comp, patient);
        }
    }

    private bool IsOxygenKnockout(EntityUid body)
        => _status.TryGetStatusEffect(body, OxygenKnockoutSystem.OxygenSleep, out _);

    private void FinishTreatment(ReviverImplantComponent reviver, EntityUid body)
    {
        StartCooldown(reviver, _timing.CurTime);
        _popup.PopupEntity(Loc.GetString("reviver-implant-recharging", ("seconds", (int) reviver.Cost.TotalSeconds)),
            body,
            body);
    }

    private static void StartCooldown(ReviverImplantComponent reviver, TimeSpan now)
    {
        reviver.ReviveAt = null;
        reviver.SupportUntil = null;
        reviver.CooldownUntil = now + reviver.Cost;
    }

    private void OnRemoved(Entity<ReviverImplantComponent> ent, ref OrganGotRemovedEvent args)
    {
        if (ent.Comp.ReviveAt == null)
            return;

        // A transplant must not transfer a pending revival or bypass a recharge.
        StartCooldown(ent.Comp, _timing.CurTime);
    }

    private void OnEmp(Entity<ReviverImplantComponent> ent, ref EmpPulseEvent args)
    {
        if (ent.Comp.ReviveAt != null)
            ent.Comp.Cost += ent.Comp.EmpPenalty;
        else
        {
            var now = _timing.CurTime;
            var cooldownStart = ent.Comp.CooldownUntil > now ? ent.Comp.CooldownUntil : now;
            ent.Comp.CooldownUntil = cooldownStart + ent.Comp.EmpPenalty;
        }
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        var now = _timing.CurTime;
        var query = EntityQueryEnumerator<ReviverImplantComponent, EnabledOrganComponent, OrganComponent>();
        while (query.MoveNext(out var uid, out var reviver, out _, out var organ))
        {
            if (now < reviver.NextHeal
                || organ.Body is not {} body || !TryComp<MobStateComponent>(body, out var mobState))
                continue;

            reviver.NextHeal = now + reviver.HealInterval;
            var down = _mobState.IsIncapacitated(body, mobState) || IsOxygenKnockout(body);
            if (!down && reviver.ReviveAt == null)
                continue;

            var eligible = !_rotting.IsRotten(body)
                && !HasComp<DebrainedComponent>(body)
                && (mobState.CurrentState != MobState.Dead || CanTreatDead(body));

            if (reviver.ReviveAt is not {} reviveAt)
            {
                if (!eligible || now < reviver.CooldownUntil)
                    continue;

                reviver.Cost = TimeSpan.Zero;
                reviver.ReviveAt = now + reviver.ReviveDelay;
                _popup.PopupEntity(Loc.GetString("reviver-implant-started"), body, body);
                continue;
            }

            // Support after waking cannot restart a full treatment or buy another shock.
            if (!eligible || reviver.SupportUntil is { } until &&
                (mobState.CurrentState == MobState.Dead || now - until >= reviver.HealInterval))
            {
                FinishTreatment(reviver, body);
                continue;
            }

            _treatingImplant = uid;
            try
            {
                // Only once per tick, never on extra doses or during support after waking.
                if (down && reviver.SupportUntil == null && reviver.BleedReduction > 0 &&
                    TryComp<BloodstreamComponent>(body, out var blood) && blood.BleedAmount > 0)
                    _bodyBlood.ReduceBleedingByBudget((body, blood), reviver.BleedReduction);

                if (mobState.CurrentState == MobState.Dead && now >= reviveAt)
                    TryRevive((uid, reviver), (body, mobState));

                Heal(reviver, body);

                // If this tick woke the patient right at the SoftCrit edge, give up to two extra
                // normal-cost doses so the first breath-cycle dip doesn't drop them back into crit.
                if (down && reviver.SupportUntil == null && mobState.CurrentState == MobState.Alive && !IsOxygenKnockout(body))
                {
                    for (var extra = 0; extra < 2 && !HasRelapseMargin(body); extra++)
                    {
                        var before = _mobThreshold.CheckVitalDamage(body);
                        Heal(reviver, body);
                        if (_mobThreshold.CheckVitalDamage(body) >= before)
                            break;
                    }
                }
            }
            finally
            {
                _treatingImplant = null;
            }

            // Deliver the final oxygen-only dose at the first scheduled tick on/after the deadline.
            // The simulation tick may fall just beyond it; never catch up missed doses after a long gap.
            if (reviver.SupportUntil is { } deadline)
            {
                if (now >= deadline)
                    FinishTreatment(reviver, body);
                continue;
            }

            // A healthy reserve on inhale can be depleted on the following exhale.
            // Establish the bounded oxygen-only window on the very tick the patient wakes.
            if (mobState.CurrentState != MobState.Alive || IsOxygenKnockout(body))
                continue;

            CompleteWake(reviver, body);
        }
    }

    private void CompleteWake(ReviverImplantComponent reviver, EntityUid body)
    {
        var recovery = RecoveryTime(body, reviver.HealInterval);
        if (recovery <= TimeSpan.Zero)
            FinishTreatment(reviver, body);
        else
            reviver.SupportUntil = _timing.CurTime + recovery;
    }

    private bool HasRelapseMargin(EntityUid body)
    {
        if (!_mobThreshold.TryGetThresholdForState(body, MobState.SoftCrit, out var softCrit) &&
            !_mobThreshold.TryGetThresholdForState(body, MobState.Critical, out softCrit))
            return true;

        var vital = _mobThreshold.CheckVitalDamage(body);
        var margin = FixedPoint2.Zero;
        if (TryComp<RespiratorComponent>(body, out var lungs))
        {
            var breathDamage = new RespirationDamageEvent(lungs.Damage, true, lungs.UpdateInterval);
            RaiseLocalEvent(body, ref breathDamage);
            // An inhale and an exhale can both deal damage while the lungs rebuild their reserve.
            margin = breathDamage.Damage.GetTotal() * 2;
        }

        // Cover a full breathing cycle with the existing, paid wake-up doses.
        return vital + margin < softCrit.Value;
    }

    private TimeSpan RecoveryTime(EntityUid body, TimeSpan healInterval)
    {
        // Give the lungs one full inhale/exhale cycle. Don't keep treating a conscious patient
        // indefinitely in vacuum or prolong the deadline if they keep losing blood.
        var duration = TimeSpan.Zero;
        if (TryComp<CPRRespirationComponent>(body, out var breathing) &&
            !breathing.BreathingImmune && !breathing.HasBreathReserve &&
            TryComp<RespiratorComponent>(body, out var lungs))
            duration = lungs.AdjustedUpdateInterval * 2 + healInterval;

        if (!TryComp<BloodstreamComponent>(body, out var blood) || !blood.BloodIncreaseEnabled ||
            blood.BloodRefreshAmount <= 0)
            return duration;

        var deficit = blood.BloodlossThreshold - _blood.GetBloodLevel((body, blood));
        if (deficit <= 0)
            return duration;

        var ticks = Math.Ceiling(deficit * blood.BloodReferenceSolution.Volume.Float() / blood.BloodRefreshAmount.Float());
        var recovery = blood.AdjustedUpdateInterval * ticks;
        return recovery > duration ? recovery : duration;
    }

    private bool CanTreatDead(EntityUid body)
    {
        if (HasComp<UnrevivableComponent>(body))
            return false;

        // A stopped heart can restart. A missing or disabled heart cannot.
        return !_heart.RequiresHeart(body)
            || _heart.GetHeart(body) is { } installed && HasComp<EnabledOrganComponent>(installed.Owner);
    }

    private void Heal(ReviverImplantComponent reviver, EntityUid body)
    {
        // HealEvenly(body) would apply the full amount separately to every limb.
        var parts = _body.GetVitalParts(body);
        foreach (var (group, amount) in reviver.Heal)
        {
            // After the queued dose only counter oxygen debt, not fresh wounds.
            if (reviver.SupportUntil != null && group.Id != "Airloss")
                continue;

            var remaining = amount;
            foreach (var part in parts)
            {
                if (remaining <= 0)
                    break;

                if (!TryComp<DamageableComponent>(part, out var damageable) ||
                    !_damageable.GetDamagePerGroup((part, damageable)).TryGetValue(group, out var damage) || damage <= 0)
                    continue;

                var healed = _damageable.HealEvenly((part, damageable), -remaining, group, _treatingImplant);
                remaining += healed.GetTotal();
            }

            if (remaining < amount && reviver.HealCost.TryGetValue(group, out var cost))
                reviver.Cost += cost;
        }
    }

    private bool CanSurviveShock(EntityUid body)
    {
        if (!_mobThreshold.TryGetThresholdForState(body, MobState.Dead, out var threshold))
            return false;

        // TG rejects 180 brute or burn at a human death threshold of 200. Only vital
        // parts contribute here, since the implant cannot heal limb damage.
        var limit = threshold.Value * 0.9f;
        var vital = _mobThreshold.CheckVitalDamage(body);
        if (vital >= threshold)
            return false;

        if (vital < limit)
            return true;

        var brute = FixedPoint2.Zero;
        var burn = FixedPoint2.Zero;
        foreach (var part in _body.GetVitalParts(body))
        {
            var groups = _damageable.GetDamagePerGroup(part);
            brute += groups.GetValueOrDefault("Brute");
            burn += groups.GetValueOrDefault("Burn");
        }

        return brute < limit && burn < limit;
    }

    private void TryRevive(Entity<ReviverImplantComponent> ent, Entity<MobStateComponent> body)
    {
        if (!CanSurviveShock(body))
            return;

        // Respect Arcane's brain-death veto without simulating an external shock or consuming medicine.
        var treatment = new DefibrillatorTreatmentEvent(ent.Owner, body.Owner, false);
        RaiseLocalEvent(body.Owner, ref treatment);
        if (!treatment.CanRevive)
            return;

        if (_heart.RequiresHeart(body))
        {
            if (_heart.GetHeart(body) is not { } installed || !HasComp<EnabledOrganComponent>(installed.Owner))
                return;

            if (installed.Comp is { } heart && _heart.GetState(heart) == HeartState.Stopped)
                _heart.SetRate(installed.Owner, heart, heart.NormalRate, true);
        }

        _mobState.ChangeMobState(body, MobState.Critical, body.Comp, ent);
        // Healing may already be complete, leaving no further damage change to clear critical.
        _mobThreshold.VerifyThresholds(body, mobState: body.Comp);
        if (_mobState.IsDead(body, body.Comp))
            return;

        ent.Comp.Cost += ent.Comp.ReviveCost;
        ent.Comp.ReviveAt = _timing.CurTime + ent.Comp.ReviveRetryDelay;

        _audio.PlayPvs(ent.Comp.ReviveSound, body);
        _popup.PopupEntity(Loc.GetString("reviver-implant-revived", ("target", body.Owner)),
            body,
            PopupType.MediumCaution);

        if (_mind.TryGetMind(body, out _, out var mind)
            && mind.CurrentEntity != body.Owner
            && _player.TryGetSessionById(mind.UserId, out var session))
            _eui.OpenEui(new ReturnToBodyEui(mind, _mind, _player), session);
    }
}
