using Content.Arcane.Shared.Vehicles;
using Content.Goobstation.Shared.Vehicles;
using Content.Shared.Buckle;
using Content.Shared.Buckle.Components;
using Content.Shared.Damage;
using Content.Shared.Damage.Prototypes;
using Content.Shared.Damage.Systems;
using Content.Shared.Destructible;
using Content.Shared.Movement.Components;
using Content.Shared.Stunnable;
using Content.Shared.Throwing;
using Robust.Shared.Physics.Events;
using Robust.Shared.Physics.Systems;
using Robust.Shared.Timing;

namespace Content.Arcane.Server.Vehicles;

public sealed partial class PitbikeSystem
{
    [Dependency] private DamageableSystem _impactDamage = default!;
    [Dependency] private IPrototypeManager _impactPrototypes = default!;
    [Dependency] private SharedPhysicsSystem _impactPhysics = default!;
    [Dependency] private SharedTransformSystem _impactTransform = default!;
    [Dependency] private SharedBuckleSystem _impactBuckle = default!;
    [Dependency] private SharedStunSystem _impactStun = default!;
    [Dependency] private ThrowingSystem _impactThrowing = default!;

    private static readonly ProtoId<DamageTypePrototype> ImpactBlunt = "Blunt";
    private static readonly TimeSpan ImpactCooldown = TimeSpan.FromSeconds(0.75);
    private static readonly TimeSpan EjectionKnockdown = TimeSpan.FromSeconds(1.5);
    private const float EjectionSprintFraction = 0.9f;
    private const float EjectionDistance = 2f;
    private const float EjectionThrowSpeed = 6f;

    private void InitializeImpact()
    {
        SubscribeLocalEvent<PitbikeImpactComponent, StartCollideEvent>(OnPitbikeImpact);
        SubscribeLocalEvent<PitbikeImpactComponent, BreakageEventArgs>(OnImpactChassisBroken);
        InitializeService();
    }

    private bool IsImpactDisabled(EntityUid bike)
    {
        return TryComp<VehicleComponent>(bike, out var vehicle) && vehicle.IsBroken
            || TryComp<PitbikeImpactComponent>(bike, out var impact)
            && HasBrokenParts(impact);
    }

    private void OnPitbikeImpact(Entity<PitbikeImpactComponent> ent, ref StartCollideEvent args)
    {
        if (!args.OurFixture.Hard || !args.OtherFixture.Hard || args.PointCount == 0
            || _timing.CurTime < ent.Comp.NextImpact
            || !TryComp<PitbikeComponent>(ent, out var bike)
            || !TryComp<VehicleComponent>(ent, out var vehicle)
            || vehicle.Driver == args.OtherEntity)
        {
            return;
        }

        // Collision events are raised before solving; project relative velocity onto the
        // contact normal so fast glancing contact doesn't count as a full-speed crash.
        var normal = args.WorldNormal;
        var contactOffset = args.WorldPoints[0] - _impactTransform.GetWorldPosition(ent);
        if (Vector2.Dot(normal, contactOffset) < 0f)
            normal = -normal;

        var bikeVelocity = _impactPhysics.GetMapLinearVelocity(ent, args.OurBody);
        var relativeVelocity = bikeVelocity - _impactPhysics.GetMapLinearVelocity(args.OtherEntity, args.OtherBody);
        var closing = Vector2.Dot(relativeVelocity, normal);
        if (closing < ent.Comp.MinimumDamageSpeed)
            return;

        // A corner can yield several StartCollide events in one physics step.
        ent.Comp.NextImpact = _timing.CurTime + ImpactCooldown;

        var blunt = _impactPrototypes.Index(ImpactBlunt);
        EntityUid? ejectionCandidate = null;
        if (closing >= ent.Comp.RiderDamageSpeed && vehicle.Driver is { } driver)
        {
            if (TryComp<MovementSpeedModifierComponent>(ent.Owner, out var movement))
            {
                var ejectionSpeed = movement.CurrentSprintSpeed * EjectionSprintFraction;
                if (ejectionSpeed > 0f && closing >= ejectionSpeed
                    && args.OurBody.LinearVelocity.LengthSquared() >= ejectionSpeed * ejectionSpeed)
                    ejectionCandidate = driver;
            }

            var riderDamage = Math.Clamp(7f + 5f * (closing - ent.Comp.RiderDamageSpeed), 7f, 20f);
            _impactDamage.TryChangeDamage(driver, new DamageSpecifier(blunt, riderDamage), origin: ent, canMiss: false);
        }

        if (closing >= ent.Comp.StructureDamageSpeed
            && Transform(args.OtherEntity).Anchored
            && HasComp<DestructibleComponent>(args.OtherEntity))
        {
            var structureDamage = Math.Clamp(30f + 12f * (closing - ent.Comp.StructureDamageSpeed), 30f, 55f);
            _impactDamage.TryChangeDamage(args.OtherEntity, new DamageSpecifier(blunt, structureDamage), origin: ent);
        }

        var chassisDamage = Math.Clamp(11f + 8f * (closing - ent.Comp.MinimumDamageSpeed), 11f, 45f);
        var wasMounted = ejectionCandidate is { } candidate && vehicle.Driver == candidate
            && TryComp<BuckleComponent>(candidate, out var beforeBuckle) && beforeBuckle.BuckledTo == ent.Owner;
        var wasBroken = vehicle.IsBroken;
        var damaged = _impactDamage.TryChangeDamage(ent.Owner, new DamageSpecifier(blunt, chassisDamage),
            out var applied, origin: args.OtherEntity);

        if (ejectionCandidate is { } rider)
        {
            // The base breakage handler can clear the driver synchronously during this damage call.
            var dismountedByBreakage = wasMounted && !wasBroken && vehicle.IsBroken && vehicle.Driver != rider;
            var unbuckledByBreakage = dismountedByBreakage
                && TryComp<BuckleComponent>(rider, out var afterBuckle) && !afterBuckle.Buckled;
            QueueRiderEjection(ent.Owner, rider, bikeVelocity, normal, dismountedByBreakage, unbuckledByBreakage);
        }

        if (!damaged || applied is null)
            return;

        ApplyPartImpact(ent, (float) applied.GetTotal());

        if (IsImpactDisabled(ent))
            SetRunning((ent.Owner, bike), false);
    }

    private void QueueRiderEjection(EntityUid bike, EntityUid driver, Vector2 velocity, Vector2 normal,
        bool dismountedByBreakage, bool unbuckledByBreakage)
    {
        // Keep the lateral motion, but send the rider away from the contact rather than into the obstacle.
        var side = new Vector2(-normal.Y, normal.X);
        if (Vector2.Dot(velocity, side) < 0f)
            side = -side;

        var throwDirection = Vector2.Normalize(side - normal * 0.5f) * EjectionDistance;

        // Unbuckling reparents the rider and changes its physics, so do it after contact processing.
        Timer.Spawn(TimeSpan.Zero, () =>
        {
            if (TerminatingOrDeleted(bike) || TerminatingOrDeleted(driver)
                || !TryComp<VehicleComponent>(bike, out var vehicle)
                || !TryComp<BuckleComponent>(driver, out var buckle))
                return;

            if (unbuckledByBreakage)
            {
                if (buckle.Buckled)
                    return;
            }
            else
            {
                // In particular, do not launch someone who dismounted on their own or moved to another seat.
                if (buckle.BuckledTo != bike || (!dismountedByBreakage && vehicle.Driver != driver))
                    return;

                _impactBuckle.Unbuckle((driver, buckle), user: null);
            }

            _impactThrowing.TryThrow(driver, throwDirection, EjectionThrowSpeed,
                recoil: false, playSound: false, doSpin: false);
            _impactStun.TryKnockdown(driver, EjectionKnockdown, drop: false);
        });
    }

    private void OnImpactChassisBroken(Entity<PitbikeImpactComponent> ent, ref BreakageEventArgs args)
    {
        if (TryComp<PitbikeComponent>(ent, out var bike))
            SetRunning((ent.Owner, bike), false);

        // The chassis cannot keep anyone strapped after a break, even if Vehicle cleared Driver first.
        if (TryComp<StrapComponent>(ent, out var strap) && strap.BuckledEntities.Count != 0)
            _impactBuckle.StrapRemoveAll((ent.Owner, strap));
    }
}
