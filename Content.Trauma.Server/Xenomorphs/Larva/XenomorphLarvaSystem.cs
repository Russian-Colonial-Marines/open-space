// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.Server.DoAfter;
using Content.Server.Ghost.Roles.Components;
using Content.Server.Jittering;
using Content.Server.Popups;
using Content.Trauma.Shared.Xenomorphs;
using Content.Trauma.Shared.Xenomorphs.Larva;
using Content.Shared.DoAfter;
using Content.Shared.Gibbing;
using Content.Shared.Traits.Assorted;
using Content.Shared.IdentityManagement;
using Content.Shared.Mind.Components;
using Content.Shared.Popups;
using Robust.Server.Containers;
using Robust.Shared.Containers;
using Robust.Shared.Player;

// Arcane-Start
using Content.Shared.ActionBlocker;
using Content.Shared.Body;
using Content.Shared.Mobs.Systems;
// Arcane-End

namespace Content.Trauma.Server.Xenomorphs.Larva;

public sealed partial class XenomorphLarvaSystem : EntitySystem
{
    [Dependency] private ContainerSystem _container = default!;
    [Dependency] private DoAfterSystem _doAfter = default!;
    [Dependency] private GibbingSystem _gibbing = default!;
    [Dependency] private JitteringSystem _jitter = default!;
    [Dependency] private PopupSystem _popup = default!;
    // Arcane-Start
    [Dependency] private ActionBlockerSystem _actionBlocker = default!;
    [Dependency] private MobStateSystem _mobState = default!;
    // Arcane-End

    public override void Initialize()
    {
        SubscribeLocalEvent<XenomorphLarvaComponent, ComponentShutdown>(OnShutdown);
        SubscribeLocalEvent<XenomorphLarvaComponent, EntGotRemovedFromContainerMessage>(OnGotRemovedFromContainer);
        SubscribeLocalEvent<XenomorphLarvaComponent, LarvaBurstDoAfterEvent>(OnLarvaBurstDoAfter);
        SubscribeLocalEvent<XenomorphLarvaComponent, MindAddedMessage>(OnMindAdded);
    }

    private void OnShutdown(EntityUid uid, XenomorphLarvaComponent component, ComponentShutdown args)
    {
        if (component.Victim.HasValue)
            RemComp<XenomorphLarvaVictimComponent>(component.Victim.Value);
    }

    private void OnGotRemovedFromContainer(EntityUid uid, XenomorphLarvaComponent component, EntGotRemovedFromContainerMessage args)
    {
        // Arcane-Edit-Start: A larva extracted from the host no longer has a burst to finish.
        if (component.Victim is not { } victim || args.Container.Owner != victim || args.Container.ID != BodyComponent.ContainerID)
            return;
        // Arcane-Edit-End

        // Arcane-Start
        RemComp<XenomorphLarvaVictimComponent>(victim);
        component.Victim = null;
        // Arcane-End
    }

    private void OnMindAdded(EntityUid uid, XenomorphLarvaComponent component, MindAddedMessage args)
    {
        if (component.Victim.HasValue
            && _container.TryGetContainingContainer(uid, out _))
            StartBurst(uid, component);
    }

    private void StartBurst(EntityUid uid, XenomorphLarvaComponent component)
    {
        if (component.Victim is not { } victim)
            return;

        var doAfterEventArgs = new DoAfterArgs(EntityManager, uid, component.BurstDelay, new LarvaBurstDoAfterEvent(), uid, target: component.Victim)
        {
            NeedHand = false,
            BreakOnDamage = false,
            BreakOnMove = false,
            Hidden = true,
            RequireCanInteract = false, // Arcane: Check the burst at completion so a temporary block can be retried.
            CancelDuplicate = false, // Arcane-Edit: true > false
            BlockDuplicate = true,
            DuplicateCondition = DuplicateConditions.SameEvent
        };

        if (!_doAfter.TryStartDoAfter(doAfterEventArgs))
            return;

        // Arcane-Start
        component.BurstAnnounced = false;
        if (_actionBlocker.CanInteract(uid, victim))
            AnnounceBurst(victim, component);
        // Arcane-End
    }

    // Arcane-Start
    private void AnnounceBurst(EntityUid victim, XenomorphLarvaComponent component)
    {
        component.BurstAnnounced = true;
        // Arcane-End
        _popup.PopupEntity(Loc.GetString("xenomorphs-burst-victim"), victim, victim, PopupType.MediumCaution);
        _popup.PopupEntity(Loc.GetString("xenomorphs-burst-other", ("victim", Identity.Entity(victim, EntityManager))), victim, Filter.PvsExcept(victim), true, PopupType.LargeCaution);

        _jitter.DoJitter(victim, component.BurstDelay, true);
    }

    private void OnLarvaBurstDoAfter(EntityUid uid, XenomorphLarvaComponent component, LarvaBurstDoAfterEvent args)
    {
        // Arcane-Start
        if (args.Handled || args.Cancelled || TerminatingOrDeleted(uid) || _mobState.IsDead(uid)
            || !TryComp<MindContainerComponent>(uid, out var mind) || !mind.HasMind)
            return;
        // Arcane-End

        if (!_container.TryGetContainingContainer((uid, null, null), out var container)
            || component.Victim is not { } victim)
            return;

        // Arcane-Start
        if (TerminatingOrDeleted(victim) || container.Owner != victim || container.ID != BodyComponent.ContainerID)
            return;
        // Arcane-End

        // Arcane-Edit-Start: A newly warned host gets the full delay; a temporary block keeps the same timer.
        if (_actionBlocker.CanInteract(uid, victim))
        {
            if (!component.BurstAnnounced)
                AnnounceBurst(victim, component);
            else if (_container.Remove(uid, container))
            {
                EnsureComp<UnrevivableComponent>(victim);
                return;
            }
        }

        args.Repeat = true;
        // Arcane-Edit-End
    }
}
