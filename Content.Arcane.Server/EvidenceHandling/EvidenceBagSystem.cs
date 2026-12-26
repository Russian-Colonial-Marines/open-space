using System.Linq;
using Content.Arcane.Shared.EvidenceHandling;
using Content.Server.Destructible;
using Content.Shared.ActionBlocker;
using Content.Shared.Containers.ItemSlots;
using Content.Shared.DoAfter;
using Content.Shared.Examine;
using Content.Shared.Forensics;
using Content.Shared.Forensics.Components;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Interaction;
using Content.Shared.Interaction.Events;
using Content.Shared.Item;
using Content.Shared.Popups;
using Content.Shared.Storage;
using Content.Shared.Storage.EntitySystems;
using Content.Shared.Verbs;
using Robust.Shared.Audio;
using Robust.Shared.Audio.Systems;
using Robust.Shared.Containers;

namespace Content.Arcane.Server.EvidenceHandling;

/// <summary>
/// A single-use seal around the original item. The standard PaperLabel slot remains independently accessible.
/// </summary>
public sealed partial class EvidenceBagSystem : EntitySystem
{
    [Dependency] private ActionBlockerSystem _blocker = default!;
    [Dependency] private DestructibleSystem _destructible = default!;
    [Dependency] private ItemSlotsSystem _slots = default!;
    [Dependency] private MetaDataSystem _meta = default!;
    [Dependency] private SharedAudioSystem _audio = default!;
    [Dependency] private SharedContainerSystem _containers = default!;
    [Dependency] private SharedDoAfterSystem _doAfter = default!;
    [Dependency] private SharedHandsSystem _hands = default!;
    [Dependency] private SharedInteractionSystem _interaction = default!;
    [Dependency] private SharedItemSystem _items = default!;
    [Dependency] private SharedStorageSystem _storage = default!;
    [Dependency] private SharedPopupSystem _popup = default!;
    [Dependency] private SharedTransformSystem _transform = default!;

    private const string Slot = ArcaneEvidenceBagComponent.EvidenceSlot;
    private static readonly ProtoId<ItemSizePrototype> MaxSize = "Large";
    private static readonly SoundPathSpecifier TearSound = new("/Audio/Items/Handcuffs/rope_breakout.ogg");

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<ArcaneEvidenceBagComponent, ContainerIsInsertingAttemptEvent>(OnInsertAttempt);
        SubscribeLocalEvent<ArcaneEvidenceBagComponent, ContainerIsRemovingAttemptEvent>(OnRemoveAttempt);
        SubscribeLocalEvent<ArcaneEvidenceBagComponent, EntInsertedIntoContainerMessage>(OnInserted);
        SubscribeLocalEvent<ArcaneEvidenceBagComponent, EntRemovedFromContainerMessage>(OnRemoved);
        SubscribeLocalEvent<ArcaneEvidenceBagComponent, ForensicScanTargetEvent>(OnScan);
        SubscribeLocalEvent<ArcaneEvidenceBagComponent, ExaminedEvent>(OnExamine);
        SubscribeLocalEvent<ArcaneEvidenceBagComponent, UseInHandEvent>(OnUseInHand);
        SubscribeLocalEvent<ArcaneEvidenceBagComponent, GetVerbsEvent<InteractionVerb>>(OnVerbs);
        SubscribeLocalEvent<ArcaneEvidenceBagComponent, TearEvidenceBagDoAfterEvent>(OnTear);
        SubscribeLocalEvent<ItemSizeChangedEvent>(OnItemSizeChanged);
    }

    private EntityUid? Evidence(EntityUid bag) => _slots.GetItemOrNull(bag, Slot);

    private bool IsSealed(EntityUid bag)
        => _slots.TryGetSlot(bag, Slot, out var slot) && slot.Locked;

    private bool TooLarge(ItemComponent item) => _items.GetSizePrototype(item.Size) > _items.GetSizePrototype(MaxSize);

    private void OnInsertAttempt(Entity<ArcaneEvidenceBagComponent> bag, ref ContainerIsInsertingAttemptEvent args)
    {
        if (args.Container.ID != Slot)
            return;

        // Pack on a surface or in a hand, never from inside another storage slot.
        if (_containers.TryGetContainingContainer(bag.Owner, out var enclosing) &&
            !_hands.IsHolding(enclosing.Owner, bag))
        {
            args.Cancel();
            return;
        }

        if (IsSealed(bag) || Evidence(bag) != null ||
            !TryComp<ItemComponent>(args.EntityUid, out var item) || TooLarge(item) ||
            HasComp<ArcaneEvidenceBagComponent>(args.EntityUid) || HasComp<StorageComponent>(args.EntityUid) ||
            HasComp<HeldSpeedModifierComponent>(args.EntityUid) || HasComp<ForensicScannerComponent>(args.EntityUid))
            args.Cancel();
    }

    private void OnRemoveAttempt(Entity<ArcaneEvidenceBagComponent> bag, ref ContainerIsRemovingAttemptEvent args)
    {
        if (args.Container.ID == Slot && IsSealed(bag))
            args.Cancel();
    }

    private void OnInserted(Entity<ArcaneEvidenceBagComponent> bag, ref EntInsertedIntoContainerMessage args)
    {
        if (args.Container.ID != Slot || !TryComp<ItemComponent>(args.Entity, out var item))
            return;

        _slots.SetLock(bag.Owner, Slot, true);
        _meta.SetEntityName(bag, Loc.GetString("arcane-evidence-bag-name-with", ("item", Name(args.Entity))));
        UpdateSize(bag, item);
    }

    private void OnRemoved(Entity<ArcaneEvidenceBagComponent> bag, ref EntRemovedFromContainerMessage args)
    {
        if (args.Container.ID != Slot || TerminatingOrDeleted(bag) || EntityManager.IsQueuedForDeletion(bag))
            return;

        // A forced removal (such as an expiring original) does not break or reset the seal.
        _meta.SetEntityName(bag, Loc.GetString("arcane-evidence-bag-name-missing"));
        if (Prototype(bag) is { } prototype &&
            prototype.TryComp<ItemComponent>(out var item, EntityManager.ComponentFactory))
        {
            _items.SetSize(bag, item.Size);
            _items.SetShape(bag, item.Shape?.ToList());
        }
    }

    private void UpdateSize(EntityUid bag, ItemComponent item)
    {
        // The existing ItemSizeChangedEvent consumers update storage occupancy and eject a footprint that no longer fits.
        if (_containers.TryGetContainingContainer(bag, out var current) &&
            TryComp<StorageComponent>(current.Owner, out var storage) && current == storage.Container &&
            _items.GetSizePrototype(item.Size) > _storage.GetMaxItemSize((current.Owner, storage)))
            _containers.Remove(bag, current, force: true);

        _items.SetSize(bag, item.Size);
        _items.SetShape(bag, item.Shape?.ToList());
    }

    private void OnItemSizeChanged(ref ItemSizeChangedEvent args)
    {
        if (!_containers.TryGetContainingContainer(args.Entity, out var container) || container.ID != Slot ||
            !HasComp<ArcaneEvidenceBagComponent>(container.Owner) ||
            !TryComp<ItemComponent>(args.Entity, out var item))
            return;

        if (TooLarge(item))
            _destructible.DestroyEntity(container.Owner);
        else
            UpdateSize(container.Owner, item);
    }

    private void OnScan(Entity<ArcaneEvidenceBagComponent> bag, ref ForensicScanTargetEvent args)
    {
        if (Evidence(bag) is { } item && !TerminatingOrDeleted(item) && !EntityManager.IsQueuedForDeletion(item))
            args.Subject = item;
    }

    private void OnExamine(Entity<ArcaneEvidenceBagComponent> bag, ref ExaminedEvent args)
    {
        if (Evidence(bag) is { } item)
        {
            args.PushText(Loc.GetString("arcane-evidence-bag-examine-sealed"));
            args.PushText(Loc.GetString("arcane-evidence-bag-examine-item", ("item", Name(item))));
        }
        else
        {
            args.PushText(Loc.GetString(IsSealed(bag)
                ? "arcane-evidence-bag-examine-missing"
                : "arcane-evidence-bag-examine-empty"));
        }
    }

    private void OnUseInHand(Entity<ArcaneEvidenceBagComponent> bag, ref UseInHandEvent args)
    {
        if (!args.Handled)
            args.Handled = TryStartTear(bag, args.User);
    }

    private void OnVerbs(Entity<ArcaneEvidenceBagComponent> bag, ref GetVerbsEvent<InteractionVerb> args)
    {
        if (!args.CanAccess || !args.CanInteract || args.Hands == null || !IsSealed(bag))
            return;

        var user = args.User;
        args.Verbs.Add(new InteractionVerb
        {
            Text = Loc.GetString("arcane-evidence-bag-tear"),
            Act = () => TryStartTear(bag, user),
            DoContactInteraction = false,
        });
    }

    private bool CanTear(EntityUid bag, EntityUid user)
        => !TerminatingOrDeleted(bag) && !EntityManager.IsQueuedForDeletion(bag) &&
           IsSealed(bag) && _blocker.CanInteract(user, bag) &&
           (_hands.IsHolding(user, bag) || _interaction.IsAccessible(user, bag) &&
            _interaction.InRangeUnobstructed(user, bag));

    private bool TryStartTear(Entity<ArcaneEvidenceBagComponent> bag, EntityUid user)
    {
        if (!CanTear(bag, user))
            return false;

        return _doAfter.TryStartDoAfter(new DoAfterArgs(EntityManager, user, bag.Comp.TearDelay,
            new TearEvidenceBagDoAfterEvent(), bag, target: bag)
        {
            NeedHand = true,
            BreakOnMove = true,
            BreakOnDamage = true,
        });
    }

    private void OnTear(Entity<ArcaneEvidenceBagComponent> bag, ref TearEvidenceBagDoAfterEvent args)
    {
        if (args.Handled || args.Cancelled || !CanTear(bag, args.User))
            return;

        var coords = _transform.GetMoverCoordinates(bag.Owner);
        // Both evidence and its paper label use the native ejectOnBreak behavior.
        if (!_destructible.DestroyEntity(bag, args.User))
            return;

        args.Handled = true;
        _audio.PlayPvs(TearSound, coords);
        _popup.PopupEntity(Loc.GetString("arcane-evidence-bag-torn"), args.User, args.User);
    }
}
