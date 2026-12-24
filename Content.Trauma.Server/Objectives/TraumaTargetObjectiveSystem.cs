// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.Server.Mind;
using Content.Server.Objectives.Components;
using Content.Server.Objectives.Systems;
using Content.Shared.Mind.Components;
using Content.Shared.Roles.Jobs;
using Content.Trauma.Server.Wizard.Components;

// Arcane-Start
using Content.Shared.Mind;
using Content.Shared.Objectives.Components;
using Content.Shared.Objectives.Systems;
using Content.Trauma.Server.Objectives.Components;
using Robust.Shared.Random;
// Arcane-End

namespace Content.Trauma.Server.Objectives;

public sealed partial class TraumaTargetObjectiveSystem : EntitySystem
{
    [Dependency] private MetaDataSystem _metaData = default!;
    [Dependency] private MindSystem _mind = default!;
    [Dependency] private TargetObjectiveSystem _target = default!;

    // Arcane-Start
    [Dependency] private AliveHumanoidTargetSystem _aliveHumanoids = default!;
    [Dependency] private IRobustRandom _random = default!;
    // Arcane-End

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<DynamicObjectiveTargetMindComponent, MindGotAddedEvent>(OnMindAdded);
        SubscribeLocalEvent<EntityRenamedEvent>(OnRenamed);
        SubscribeLocalEvent<RandomTraitorTargetComponent, ObjectiveAssignedEvent>(OnRandomTraitorTargetAssigned); // Arcane
    }

    // Arcane-Start
    private void OnRandomTraitorTargetAssigned(Entity<RandomTraitorTargetComponent> ent, ref ObjectiveAssignedEvent args)
    {
        if (args.Cancelled || _target.GetTarget(ent, out _))
            return;

        var threatened = new HashSet<EntityUid>();
        var minds = EntityQueryEnumerator<MindComponent>();
        while (minds.MoveNext(out var other, out var mind))
        {
            if (other == args.MindId)
                continue;

            foreach (var objective in mind.Objectives)
            {
                if (HasComp<KillPersonConditionComponent>(objective) && HasComp<TargetObjectiveComponent>(objective)
                    && _target.GetTarget(objective, out var target) && target.Value != other)
                    threatened.Add(target.Value);
            }
        }

        foreach (var objective in args.Mind.Objectives)
        {
            if (HasComp<KeepAliveConditionComponent>(objective) && HasComp<TargetObjectiveComponent>(objective)
                && _target.GetTarget(objective, out var target))
                threatened.Remove(target.Value);
        }

        if (threatened.Count > 0)
        {
            var choices = _aliveHumanoids.GetMinds(args.MindId);
            choices.RemoveWhere(candidate => !threatened.Contains(candidate.Owner));
            if (choices.Count > 0)
            {
                _target.SetTarget(ent, _random.Pick(choices).Owner);
                return;
            }
        }

        args.Cancelled = true;
    }
    // Arcane-End

    private void OnMindAdded(Entity<DynamicObjectiveTargetMindComponent> ent, ref MindGotAddedEvent args)
    {
        UpdateAllDynamicObjectiveNamesWithTarget(ent.Owner);
    }

    private void OnRenamed(ref EntityRenamedEvent ev)
    {
        if (_mind.TryGetMind(ev.Uid, out var mind, out _) && HasComp<DynamicObjectiveTargetMindComponent>(mind))
            UpdateAllDynamicObjectiveNamesWithTarget(mind);
    }

    private void UpdateAllDynamicObjectiveNamesWithTarget(EntityUid target)
    {
        var query = AllEntityQuery<TargetObjectiveComponent, MetaDataComponent>();

        while (query.MoveNext(out var uid, out var comp, out var meta))
        {
            if (!comp.DynamicName || comp.Target != target)
                continue;

            _metaData.SetEntityName(uid, _target.GetTitle(target, comp.Title, true, comp.ShowJobTitle), meta);
        }
    }

    public void SetName(EntityUid uid, TargetObjectiveComponent? comp = null)
    {
        if (!Resolve(uid, ref comp))
            return;

        if (!_target.GetTarget(uid, out var target, comp))
            return;

        _metaData.SetEntityName(uid, _target.GetTitle(target.Value, comp.Title, comp.DynamicName, comp.ShowJobTitle));
    }
}
