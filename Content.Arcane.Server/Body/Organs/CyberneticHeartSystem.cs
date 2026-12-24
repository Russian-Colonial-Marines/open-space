using Content.Arcane.Shared.Medical.Heart;
using Content.Medical.Common.Body;
using Content.Shared.Body;
using Content.Shared.Body.Components;
using Content.Shared.Body.Events;
using Content.Shared.Body.Systems;
using Content.Shared.Mobs.Components;
using Content.Shared.Mobs.Systems;
using Content.Shared.Movement.Systems;
using Robust.Shared.Timing;

namespace Content.Arcane.Server.Body.Organs;

public sealed partial class CyberneticHeartSystem : EntitySystem
{
    [Dependency] private BloodstreamSystem _bloodstream = default!;
    [Dependency] private HeartRateSystem _heart = default!;
    [Dependency] private MobStateSystem _mobState = default!;
    [Dependency] private MovementSpeedModifierSystem _movement = default!;
    [Dependency] private IGameTiming _timing = default!;

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<BloodstreamComponent, BloodstreamRefreshEvent>(OnBloodstreamRefresh);
        SubscribeLocalEvent<CyberneticHeartComponent, ComponentShutdown>(OnShutdown);
    }

    private void OnBloodstreamRefresh(Entity<BloodstreamComponent> ent, ref BloodstreamRefreshEvent args)
    {
        if (_heart.GetHeart(ent) is not { Comp: { } pulse } organ
            || !TryComp<CyberneticHeartComponent>(organ.Owner, out var heart)
            || !HasComp<EnabledOrganComponent>(organ.Owner)
            || _heart.GetState(pulse) == HeartState.Stopped)
            return;

        if (_bloodstream.GetBloodLevel(ent.AsNullable()) < 1)
            _bloodstream.TryModifyBloodLevel(ent.AsNullable(), ent.Comp.BloodRefreshAmount * heart.ExtraBloodMultiplier);

        if (ent.Comp.BleedAmount > 0)
            _bloodstream.TryModifyBleedAmount(ent.AsNullable(), -ent.Comp.BleedReductionAmount * heart.ExtraBleedReductionMultiplier);
    }

    public override void Update(float frameTime)
    {
        var query = EntityQueryEnumerator<CyberneticHeartComponent, OrganComponent>();
        while (query.MoveNext(out var uid, out var heart, out var organ))
        {
            var active = HasComp<EnabledOrganComponent>(uid)
                && TryComp<HeartRateComponent>(uid, out var pulse)
                && _heart.GetState(pulse) != HeartState.Stopped
                && organ.Body is { } owner && _mobState.IsSoftCrit(owner);
            if (heart.StabilizedBody != null &&
                (_timing.CurTime >= heart.StabilizationEnd || !active || organ.Body != heart.StabilizedBody))
                StopStabilization(heart);

            if (!active || organ.Body is not {} body || heart.StabilizedBody != null
                || _timing.CurTime < heart.NextStabilization)
                continue;

            EnsureComp<SoftCritSlowdownSuppressedComponent>(body);
            heart.StabilizedBody = body;
            heart.StabilizationEnd = _timing.CurTime + heart.StabilizationDuration;
            heart.NextStabilization = _timing.CurTime + heart.StabilizationCooldown;
            _movement.RefreshMovementSpeedModifiers(body);
        }
    }

    private void OnShutdown(Entity<CyberneticHeartComponent> ent, ref ComponentShutdown args)
    {
        StopStabilization(ent.Comp);
    }

    private void StopStabilization(CyberneticHeartComponent heart)
    {
        if (heart.StabilizedBody is not {} body)
            return;

        if (!TerminatingOrDeleted(body))
        {
            RemComp<SoftCritSlowdownSuppressedComponent>(body);
            _movement.RefreshMovementSpeedModifiers(body);
        }

        heart.StabilizedBody = null;
    }
}
