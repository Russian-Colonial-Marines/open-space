using Content.Shared.ActionBlocker;
using Content.Shared.Containers.ItemSlots;
using Content.Shared.Interaction;
using Content.Shared.Paper;
using Content.Shared.Storage;
using Robust.Shared.Containers;

namespace Content.Arcane.Shared.Clipboard;

public sealed partial class SharedPaperClipboardSystem : EntitySystem
{
    [Dependency] private ActionBlockerSystem _blocker = default!;
    [Dependency] private SharedContainerSystem _containers = default!;
    [Dependency] private SharedInteractionSystem _interaction = default!;
    [Dependency] private ItemSlotsSystem _slots = default!;
    [Dependency] private SharedUserInterfaceSystem _ui = default!;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<PaperComponent, PaperWritingToolEvent>(OnWritingTool);
    }

    /// <summary>
    ///     Checks reach and current interaction rights; a stale window grants no authority.
    /// </summary>
    public bool CanUse(EntityUid clipboard, EntityUid actor)
        => _blocker.CanInteract(actor, clipboard) && _interaction.IsAccessible(actor, clipboard) &&
           _interaction.InRangeUnobstructed(actor, clipboard);

    /// <summary>
    ///     Returns the item in the clipboard's existing dedicated pen slot, if any.
    /// </summary>
    public EntityUid? GetPen(EntityUid clipboard)
        => _slots.TryGetSlot(clipboard, PaperClipboardComponent.PenSlot, out var slot) ? slot.Item : null;

    internal void SetPaperUiRangeTarget(Entity<PaperComponent> paper, ref BoundUiRangeTargetEvent args)
    {
        if (args.RangeTarget != null || args.UiKey is not PaperComponent.PaperUiKey.Key ||
            !TryGetClipboard(paper.Owner, out var clipboard) ||
            !CanUse(clipboard, args.Actor) ||
            (!_ui.IsUiOpen(clipboard, PaperClipboardUiKey.Key, args.Actor) &&
                !_ui.IsUiOpen(clipboard, StorageComponent.StorageUiKey.Key, args.Actor)))
            return;

        args.RangeTarget = clipboard;
    }

    private void OnWritingTool(Entity<PaperComponent> paper, ref PaperWritingToolEvent args)
    {
        if (!TryGetClipboard(paper.Owner, out var clipboard))
            return;

        args.InteractionTarget = clipboard;
        if (!CanUse(clipboard, args.User))
            args.Tool = null;
        else if (_ui.IsUiOpen(clipboard, PaperClipboardUiKey.Key, args.User))
            args.Tool = GetPen(clipboard);
        else if (!_ui.IsUiOpen(clipboard, StorageComponent.StorageUiKey.Key, args.User))
            args.Tool = null;
        // Only the reachable stock Storage UI, without the document list open, keeps the held tool.
    }

    public bool HasStockAccess(EntityUid clipboard, EntityUid actor)
        => _ui.IsUiOpen(clipboard, StorageComponent.StorageUiKey.Key, actor) && CanUse(clipboard, actor);

    private bool TryGetClipboard(EntityUid paper, out EntityUid clipboard)
    {
        clipboard = default;
        if (!_containers.TryGetContainingContainer(paper, out var container) ||
            container.ID != StorageComponent.ContainerId || !HasComp<PaperClipboardComponent>(container.Owner))
            return false;

        clipboard = container.Owner;
        return true;
    }
}
