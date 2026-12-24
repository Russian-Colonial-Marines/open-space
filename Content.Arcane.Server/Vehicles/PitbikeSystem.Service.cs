using System.Diagnostics.CodeAnalysis;
using Content.Arcane.Shared.Vehicles;
using Content.Goobstation.Shared.Vehicles;
using Content.Shared.Buckle.Components;
using Content.Shared.DoAfter;
using Content.Shared.Examine;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Interaction;
using Content.Shared.Tag;
using Content.Shared.Tools;
using Content.Shared.Tools.Systems;
using Robust.Shared.Physics.Components;
using Robust.Shared.Random;

namespace Content.Arcane.Server.Vehicles;

internal enum PitbikeServiceStep : byte
{
    Closed,
    CoverOpen,
    MountsLoose,
    Removed,
    ReplacementSeated,
    MountsTight,
}

public sealed partial class PitbikeSystem
{
    [Dependency] private IRobustRandom _serviceRandom = default!;
    [Dependency] private SharedToolSystem _serviceTools = default!;
    [Dependency] private SharedHandsSystem _serviceHands = default!;
    [Dependency] private TagSystem _serviceTags = default!;

    private static readonly ProtoId<ToolQualityPrototype> ServiceScrewdriver = "Screwing";
    private static readonly ProtoId<ToolQualityPrototype> ServiceWrench = "Anchoring";

    private const float ServiceDelay = 1.5f;
    private const float MaxServiceSpeedSquared = 0.09f;

    private void InitializeService()
    {
        SubscribeLocalEvent<PitbikeImpactComponent, ComponentStartup>(OnServiceStartup);
        SubscribeLocalEvent<PitbikeImpactComponent, InteractUsingEvent>(OnServiceInteract);
        SubscribeLocalEvent<PitbikeImpactComponent, PitbikeServiceDoAfterEvent>(OnServiceComplete);
        SubscribeLocalEvent<PitbikeImpactComponent, ExaminedEvent>(OnServiceExamined);
    }

    private void OnServiceStartup(Entity<PitbikeImpactComponent> bike, ref ComponentStartup args)
    {
        bike.Comp.BrokenParts.RemoveWhere(id => !bike.Comp.ServiceParts.ContainsKey(id));
        if (bike.Comp.ServicePart is not null
            && (!bike.Comp.BrokenParts.Contains(bike.Comp.ServicePart)
                || !bike.Comp.ServiceParts.ContainsKey(bike.Comp.ServicePart)))
        {
            bike.Comp.ServicePart = null;
            bike.Comp.ServiceStep = PitbikeServiceStep.Closed;
        }
    }

    private static bool HasBrokenParts(PitbikeImpactComponent impact)
    {
        foreach (var id in impact.BrokenParts)
        {
            if (impact.ServiceParts.ContainsKey(id))
                return true;
        }

        return false;
    }

    private bool IsAnyReplacementPart(PitbikeImpactComponent impact, EntityUid used)
    {
        foreach (var part in impact.ServiceParts.Values)
        {
            if (_serviceTags.HasTag(used, part.ReplacementTag))
                return true;
        }

        return false;
    }

    private void ApplyPartImpact(Entity<PitbikeImpactComponent> bike, float damage)
    {
        if (damage <= 0f)
            return;

        bike.Comp.PartImpactDamage += damage;
        if (bike.Comp.PartImpactDamage < bike.Comp.PartDamageLimit)
            return;

        bike.Comp.PartImpactDamage = 0f;
        var candidates = new List<string>(bike.Comp.ServiceParts.Count);
        foreach (var id in bike.Comp.ServiceParts.Keys)
        {
            if (!bike.Comp.BrokenParts.Contains(id))
                candidates.Add(id);
        }

        if (candidates.Count != 0)
            bike.Comp.BrokenParts.Add(_serviceRandom.Pick(candidates));
    }

    private static bool TryGetServicePart(
        PitbikeImpactComponent impact,
        out string partId,
        [NotNullWhen(true)] out PitbikeServicePart? part)
    {
        if (impact.ServicePart is { } activeId
            && impact.BrokenParts.Contains(activeId)
            && impact.ServiceParts.TryGetValue(activeId, out part))
        {
            partId = activeId;
            return true;
        }

        foreach (var (id, candidate) in impact.ServiceParts)
        {
            if (!impact.BrokenParts.Contains(id))
                continue;

            partId = id;
            part = candidate;
            return true;
        }

        partId = string.Empty;
        part = null;
        return false;
    }

    private bool CanService(EntityUid bike)
    {
        return TryComp<VehicleComponent>(bike, out var vehicle)
            && !vehicle.EngineRunning && vehicle.Driver is null
            && TryComp<StrapComponent>(bike, out var strap) && strap.BuckledEntities.Count == 0
            && (!TryComp<PhysicsComponent>(bike, out var physics)
                || physics.LinearVelocity.LengthSquared() <= MaxServiceSpeedSquared);
    }

    private void OnServiceInteract(Entity<PitbikeImpactComponent> bike, ref InteractUsingEvent args)
    {
        if (args.Handled || !HasBrokenParts(bike.Comp))
            return;

        var screwdriver = _serviceTools.HasAllQualities(args.Used, [ServiceScrewdriver]);
        var wrench = _serviceTools.HasAllQualities(args.Used, [ServiceWrench]);
        if (!screwdriver && !wrench && !IsAnyReplacementPart(bike.Comp, args.Used))
            return;

        args.Handled = true;
        if (!CanService(bike.Owner))
        {
            _popup.PopupEntity(Loc.GetString("pitbike-service-park"), bike.Owner, args.User);
            return;
        }

        if (!TryGetServicePart(bike.Comp, out _, out var part))
            return;

        var action = new PitbikeServiceDoAfterEvent(bike.Comp.ServiceRevision);
        if (bike.Comp.ServiceStep == PitbikeServiceStep.Removed)
        {
            if (!_serviceTags.HasTag(args.Used, part.ReplacementTag))
            {
                _popup.PopupEntity(Loc.GetString("pitbike-service-wrong-part",
                    ("part", Loc.GetString(part.Name))), bike.Owner, args.User);
                return;
            }

            var install = new DoAfterArgs(EntityManager, args.User, ServiceDelay, action, bike.Owner,
                target: bike.Owner, used: args.Used)
            {
                BreakOnDamage = true,
                BreakOnMove = true,
                NeedHand = true,
            };
            _doAfter.TryStartDoAfter(install);
            return;
        }

        var needsScrewdriver = bike.Comp.ServiceStep is PitbikeServiceStep.Closed or PitbikeServiceStep.MountsTight;
        if (needsScrewdriver ? !screwdriver : !wrench)
        {
            _popup.PopupEntity(Loc.GetString("pitbike-service-wrong-tool"), bike.Owner, args.User);
            return;
        }

        var quality = needsScrewdriver ? ServiceScrewdriver : ServiceWrench;
        _serviceTools.UseTool(args.Used, args.User, bike.Owner, ServiceDelay, quality, action);
    }

    private void OnServiceComplete(Entity<PitbikeImpactComponent> bike, ref PitbikeServiceDoAfterEvent args)
    {
        if (args.Cancelled || args.Handled || args.Revision != bike.Comp.ServiceRevision
            || args.Used is not { } used || TerminatingOrDeleted(used)
            || !_serviceHands.IsHolding(args.User, used) || !CanService(bike.Owner)
            || !_actionBlocker.CanInteract(args.User, bike.Owner)
            || !_interaction.InRangeUnobstructed(args.User, bike.Owner))
            return;

        if (!TryGetServicePart(bike.Comp, out var partId, out var part))
            return;

        switch (bike.Comp.ServiceStep)
        {
            case PitbikeServiceStep.Closed:
                bike.Comp.ServicePart = partId;
                bike.Comp.ServiceStep = PitbikeServiceStep.CoverOpen;
                break;
            case PitbikeServiceStep.CoverOpen:
                bike.Comp.ServiceStep = PitbikeServiceStep.MountsLoose;
                break;
            case PitbikeServiceStep.MountsLoose:
                bike.Comp.ServiceStep = PitbikeServiceStep.Removed;
                SpawnAtPosition(part.Broken, Transform(bike.Owner).Coordinates);
                break;
            case PitbikeServiceStep.Removed:
                if (!_serviceTags.HasTag(used, part.ReplacementTag))
                    return;

                bike.Comp.ServiceStep = PitbikeServiceStep.ReplacementSeated;
                Del(used);
                break;
            case PitbikeServiceStep.ReplacementSeated:
                bike.Comp.ServiceStep = PitbikeServiceStep.MountsTight;
                break;
            case PitbikeServiceStep.MountsTight:
                bike.Comp.BrokenParts.Remove(partId);
                bike.Comp.ServicePart = null;
                bike.Comp.ServiceStep = PitbikeServiceStep.Closed;
                _popup.PopupEntity(Loc.GetString("pitbike-service-finished"), bike.Owner, args.User);
                break;
        }

        bike.Comp.ServiceRevision++;
        args.Handled = true;
    }

    private void OnServiceExamined(Entity<PitbikeImpactComponent> bike, ref ExaminedEvent args)
    {
        if (!args.IsInDetailsRange)
            return;

        foreach (var (id, part) in bike.Comp.ServiceParts)
        {
            if (!bike.Comp.BrokenParts.Contains(id))
                continue;

            LocId status = id == bike.Comp.ServicePart ? bike.Comp.ServiceStep switch
            {
                PitbikeServiceStep.CoverOpen => "pitbike-service-cover-open",
                PitbikeServiceStep.MountsLoose => "pitbike-service-mounts-loose",
                PitbikeServiceStep.Removed => "pitbike-service-part-removed",
                PitbikeServiceStep.ReplacementSeated => "pitbike-service-part-seated",
                PitbikeServiceStep.MountsTight => "pitbike-service-mounts-tight",
                _ => "pitbike-service-part-damaged",
            } : "pitbike-service-part-damaged";

            args.PushText(Loc.GetString(status, ("part", Loc.GetString(part.Name))));
        }
    }
}
