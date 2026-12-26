using System.Linq;
using Content.Arcane.Shared.Clipboard;
using Content.Shared.ActionBlocker;
using Content.Shared.Administration.Logs;
using Content.Shared.Containers.ItemSlots;
using Content.Shared.Database;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Paper;
using Content.Shared.Popups;
using Content.Shared.Storage;
using Content.Shared.Tag;
using Content.Shared.UserInterface;
using Content.Shared.Verbs;
using Content.Trauma.Shared.Paper;
using Robust.Shared.Containers;
using Robust.Shared.Timing;

namespace Content.Arcane.Server.Clipboard;

public sealed partial class PaperClipboardSystem : EntitySystem
{
    [Dependency] private ActionBlockerSystem _blocker = default!;
    [Dependency] private ISharedAdminLogManager _adminLog = default!;
    [Dependency] private SharedPaperClipboardSystem _clipboard = default!;
    [Dependency] private SharedContainerSystem _containers = default!;
    [Dependency] private SharedHandsSystem _hands = default!;
    [Dependency] private MetaDataSystem _meta = default!;
    [Dependency] private PaperSystem _paper = default!;
    [Dependency] private SharedPopupSystem _popup = default!;
    [Dependency] private SignatureSystem _signatures = default!;
    [Dependency] private ItemSlotsSystem _slots = default!;
    [Dependency] private TagSystem _tags = default!;
    [Dependency] private SharedUserInterfaceSystem _ui = default!;

    public override void Initialize()
    {
        base.Initialize();
        Subs.BuiEvents<PaperClipboardComponent>(PaperClipboardUiKey.Key, subs =>
        {
            subs.Event<BoundUIOpenedEvent>(OnOpened);
            subs.Event<BoundUIClosedEvent>(OnClosed);
            subs.Event<PaperClipboardMessage>(OnCommand);
        });
        SubscribeLocalEvent<PaperClipboardComponent, EntInsertedIntoContainerMessage>(OnInserted);
        SubscribeLocalEvent<PaperClipboardComponent, EntGotInsertedIntoContainerMessage>(OnClipboardStored);
        SubscribeLocalEvent<PaperClipboardComponent, EntRemovedFromContainerMessage>(OnRemoved);
        SubscribeLocalEvent<PaperClipboardComponent, GetVerbsEvent<ActivationVerb>>(OnGetVerbs);
        SubscribeLocalEvent<EntityRenamedEvent>(OnItemRenamed);
    }

    private void OnGetVerbs(Entity<PaperClipboardComponent> ent, ref GetVerbsEvent<ActivationVerb> args)
    {
        if (!args.CanAccess || !args.CanInteract || !_clipboard.CanUse(ent, args.User) ||
            (TryComp<ActivatableUIComponent>(ent, out var activatable) && Equals(activatable.Key, PaperClipboardUiKey.Key)))
            return;

        var actor = args.User;
        args.Verbs.Add(new ActivationVerb
        {
            Text = Loc.GetString("paper-clipboard-open"),
            Act = () =>
            {
                if (_clipboard.CanUse(ent, actor))
                    _ui.OpenUi(ent.Owner, PaperClipboardUiKey.Key, actor);
            },
        });
    }

    private void OnOpened(Entity<PaperClipboardComponent> ent, ref BoundUIOpenedEvent args)
    {
        if (!_clipboard.CanUse(ent, args.Actor))
        {
            _ui.CloseUi(ent.Owner, PaperClipboardUiKey.Key, args.Actor);
            return;
        }

        Refresh(ent);
    }

    private void OnClosed(Entity<PaperClipboardComponent> ent, ref BoundUIClosedEvent args)
    {
        // The native storage window can still own the actor's access to the sheet.
        if (_clipboard.HasStockAccess(ent.Owner, args.Actor) ||
            !_containers.TryGetContainer(ent.Owner, StorageComponent.ContainerId, out var storage))
            return;

        foreach (var paper in storage.ContainedEntities)
            ClosePaper(paper, args.Actor);
    }

    private void OnInserted(Entity<PaperClipboardComponent> ent, ref EntInsertedIntoContainerMessage args)
    {
        if (args.Container.ID == StorageComponent.ContainerId || args.Container.ID == PaperClipboardComponent.PenSlot)
            Refresh(ent);
    }

    private void OnClipboardStored(Entity<PaperClipboardComponent> ent, ref EntGotInsertedIntoContainerMessage args)
        => Refresh(ent);

    private void OnRemoved(Entity<PaperClipboardComponent> ent, ref EntRemovedFromContainerMessage args)
    {
        if (args.Container.ID == StorageComponent.ContainerId)
        {
            foreach (var actor in _ui.GetActors(ent.Owner, PaperClipboardUiKey.Key))
                ClosePaper(args.Entity, actor);
        }

        if (args.Container.ID == StorageComponent.ContainerId || args.Container.ID == PaperClipboardComponent.PenSlot)
            Refresh(ent);
    }

    private void OnItemRenamed(ref EntityRenamedEvent args)
    {
        if (_containers.TryGetContainingContainer(args.Uid, out var container) &&
            (container.ID == StorageComponent.ContainerId || container.ID == PaperClipboardComponent.PenSlot) &&
            HasComp<PaperClipboardComponent>(container.Owner))
            Refresh(container.Owner);
    }

    private void ClosePaper(EntityUid paper, EntityUid actor)
    {
        if (HasComp<PaperComponent>(paper) && _ui.IsUiOpen(paper, PaperComponent.PaperUiKey.Key, actor))
            _ui.CloseUi(paper, PaperComponent.PaperUiKey.Key, actor);
    }

    private void OnCommand(Entity<PaperClipboardComponent> ent, ref PaperClipboardMessage args)
    {
        var actor = args.Actor;
        if (!_clipboard.CanUse(ent, actor))
        {
            _ui.CloseUi(ent.Owner, PaperClipboardUiKey.Key, actor);
            return;
        }

        if (args.Action == PaperClipboardAction.EjectPen)
        {
            if (_slots.TryGetSlot(ent.Owner, PaperClipboardComponent.PenSlot, out var slot))
                _slots.TryEjectToHands(ent.Owner, slot, actor, animateUser: true);
            return;
        }

        if (!TryGetEntity(args.Paper, out var resolved) || resolved is not { } target ||
            !_containers.TryGetContainer(ent.Owner, StorageComponent.ContainerId, out var storage) ||
            !storage.Contains(target))
        {
            if (args.Action == PaperClipboardAction.Rename)
                ReplyRename(ent, args, false);
            return;
        }

        if (args.Action == PaperClipboardAction.Eject)
        {
            if (_blocker.CanPickup(actor, target, showPopup: true) && _containers.Remove(target, storage))
                _hands.PickupOrDrop(actor, target, visualSource: ent.Owner);
            return;
        }

        if (!TryComp<PaperComponent>(target, out var paper))
            return;

        switch (args.Action)
        {
            case PaperClipboardAction.Read:
                _paper.OpenReadView((target, paper), actor);
                break;
            case PaperClipboardAction.Write:
                _paper.TryOpenEditor((target, paper), actor, "paper-clipboard-cannot-edit");
                break;
            case PaperClipboardAction.Sign:
                // Native signatures can be countersigned even when an imprint has locked text editing.
                if (_clipboard.GetPen(ent) is { } pen && _tags.HasTag(pen, SignatureSystem.PenTag))
                    _signatures.TrySignPaper((target, paper), actor, pen, predicted: false);
                else
                    _popup.PopupEntity(Loc.GetString("paper-clipboard-cannot-edit"), ent, actor);
                break;
            case PaperClipboardAction.Rename:
                Rename(ent, (target, paper), args);
                break;
        }
    }

    private void Rename(EntityUid clipboard, Entity<PaperComponent> paper, PaperClipboardMessage args)
    {
        if (!PaperClipboardComponent.TryNormalizeTitle(args.Title, out var name))
        {
            ReplyRename(clipboard, args, false);
            return;
        }

        if (paper.Comp.EditingDisabled)
        {
            _popup.PopupEntity(Loc.GetString("paper-tamper-proof-modified-message"), paper, args.Actor);
            ReplyRename(clipboard, args, false);
            return;
        }

        if (!_paper.CanWrite(paper, args.Actor, out _))
        {
            _popup.PopupEntity(Loc.GetString("paper-clipboard-cannot-edit"), clipboard, args.Actor);
            ReplyRename(clipboard, args, false);
            return;
        }

        var attempt = new PaperWriteAttemptEvent(paper);
        RaiseLocalEvent(args.Actor, ref attempt);
        if (attempt.Cancelled)
        {
            if (attempt.FailReason is { } reason)
                _popup.PopupEntity(Loc.GetString(reason), paper, args.Actor);
            ReplyRename(clipboard, args, false);
            return;
        }

        var metadata = MetaData(paper);
        var current = GetDisplayName(paper);
        if (current.Literal == name)
        {
            ReplyRename(clipboard, args, true, current);
            return;
        }

        if (args.ExpectedName != current)
        {
            ReplyRename(clipboard, args, false, current);
            return;
        }

        var previousName = metadata.EntityName;
        _meta.SetEntityName(paper, name, metadata);
        var actual = GetDisplayName(paper);
        if (actual.Literal != name)
        {
            // The metadata setter can leave a prototype name untouched if its server translation matches.
            ReplyRename(clipboard, args, false, actual);
            return;
        }

        _adminLog.Add(LogType.Action, LogImpact.Low,
            $"{ToPrettyString(args.Actor):player} renamed clipboard document {ToPrettyString(paper):paper} from \"{previousName}\" to \"{name}\"");
        ReplyRename(clipboard, args, true, actual);
    }

    private void ReplyRename(EntityUid clipboard, PaperClipboardMessage args, bool accepted, PaperClipboardName? current = null)
        => _ui.ServerSendUiMessage(clipboard, PaperClipboardUiKey.Key,
            new PaperClipboardRenameResult(args.RequestId, accepted, current), args.Actor);

    private void Refresh(EntityUid clipboard)
    {
        if (!_ui.IsUiOpen(clipboard, PaperClipboardUiKey.Key) ||
            !_containers.TryGetContainer(clipboard, StorageComponent.ContainerId, out var storage))
            return;

        foreach (var actor in _ui.GetActors(clipboard, PaperClipboardUiKey.Key).ToArray())
        {
            if (!_clipboard.CanUse(clipboard, actor))
                _ui.CloseUi(clipboard, PaperClipboardUiKey.Key, actor);
        }

        if (!_ui.IsUiOpen(clipboard, PaperClipboardUiKey.Key))
            return;

        var pen = _clipboard.GetPen(clipboard);
        var rows = new List<PaperClipboardRow>(storage.ContainedEntities.Count);
        foreach (var item in storage.ContainedEntities)
        {
            if (TerminatingOrDeleted(item))
                continue;

            rows.Add(new PaperClipboardRow(GetNetEntity(item), GetDisplayName(item), HasComp<PaperComponent>(item)));
        }

        _ui.SetUiState(clipboard, PaperClipboardUiKey.Key, new PaperClipboardState(pen is { } tool ? GetDisplayName(tool) : null, rows.ToArray()));
    }
    private PaperClipboardName GetDisplayName(EntityUid item)
    {
        var metadata = MetaData(item);
        // Use the raw override rather than comparing localized strings that may happen to match.
        if (EntityManager.GetComponentState(EntityManager.EventBus, metadata, null, GameTick.Zero)
            is MetaDataComponentState state)
            return new PaperClipboardName(state.Name == null ? state.PrototypeId : null, state.Name);

        return new PaperClipboardName(metadata.EntityPrototype?.ID, null);
    }
}
