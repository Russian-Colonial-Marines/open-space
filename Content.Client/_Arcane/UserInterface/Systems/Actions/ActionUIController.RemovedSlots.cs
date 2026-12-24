using Content.Client.Inventory;
using Content.Shared.Actions.Components;
using Content.Shared.Inventory;
using Content.Trauma.Common.Inventory;
using Robust.Client.GameStates;
using Robust.Client.UserInterface;
using Robust.Shared.Prototypes;

namespace Content.Client.UserInterface.Systems.Actions;

public sealed partial class ActionUIController
{
    [Dependency] private IClientGameStateManager _gameStates = default!;
    [UISystemDependency] private readonly ClientInventorySystem? _inventorySystem = default;

    private readonly Dictionary<int, RemovedActionSlot> _removedActionSlots = new();
    private readonly Dictionary<EntityUid, EquipmentActionKey> _equipmentActions = new();
    private readonly List<(EntityUid Action, bool Place)> _pendingSlots = new();
    private readonly HashSet<EntityUid> _equipmentKeyUpdates = new();
    private bool _deferActionSlots;

    private readonly record struct RemovedActionSlot(EntityUid Action, EquipmentActionKey? Equipment);
    private readonly record struct EquipmentActionKey(
        ProtoId<InventorySlotPrototype> Slot,
        EntProtoId Equipment,
        EntProtoId Action);

    private void QueueActionSlot(Entity<ActionComponent> action, bool place)
    {
        var pending = (action.Owner, place);
        if (_timing.ApplyingState)
        {
            // The action list can arrive before its equipment and inventory state.
            _pendingSlots.Add(pending);
            _deferActionSlots |= place;
            return;
        }

        _pendingSlots.Remove(pending);
        ApplyActionSlot(action, place);
    }

    private void FlushPendingActionSlots()
    {
        if (_timing.ApplyingState)
            return;

        RefreshEquipmentActionKeys();
        if (!_deferActionSlots && _pendingSlots.Count == 0)
            return;

        if (_playerManager.LocalEntity is { } player)
        {
            foreach (var (uid, place) in _pendingSlots)
            {
                if (_actionsSystem?.GetAction(uid, logError: false) is not { } action ||
                    action.Comp.AttachedEntity != player)
                    continue;

                ApplyActionSlot(action, place);
            }
        }

        _pendingSlots.Clear();
        if (_deferActionSlots)
        {
            _deferActionSlots = false;
            OnActionsUpdated();
        }
    }

    private void ApplyActionSlot(Entity<ActionComponent> action, bool place)
    {
        var key = UpdateEquipmentActionKey(action);

        if (!place || Customization?.TryRestoreSlot(action, _actions) == true ||
            _actions.Contains(action) || TryRestoreRemovedAction(action, key))
            return;

        _actions.Add(action);
    }

    private EquipmentActionKey? UpdateEquipmentActionKey(Entity<ActionComponent> action)
    {
        var key = GetEquipmentActionKey(action);
        if (key is { } equipment)
            _equipmentActions[action] = equipment;
        else
            _equipmentActions.Remove(action);

        return key;
    }

    private void QueueEquipmentActionKeyUpdate(EntityUid item)
    {
        if (_equipmentKeyUpdates.Add(item) && _equipmentKeyUpdates.Count == 1)
            _gameStates.GameStateApplied += OnEquipmentStateApplied;
    }

    private void OnEquipmentStateApplied(GameStateAppliedArgs _) => RefreshEquipmentActionKeys();

    private void RefreshEquipmentActionKeys()
    {
        if (_equipmentKeyUpdates.Count == 0)
            return;

        // A granted action can stay with its item during a move even when it is hidden from the hotbar.
        foreach (var item in _equipmentKeyUpdates)
        {
            if (!EntityManager.TryGetComponent<ActionsContainerComponent>(item, out var actions) ||
                actions.Container is not { } container)
                continue;

            foreach (var uid in container.ContainedEntities)
            {
                if (_actionsSystem?.GetAction(uid, logError: false) is { } action &&
                    action.Comp.Container == item &&
                    action.Comp.AttachedEntity is { } player && _playerManager.LocalEntity == player)
                    UpdateEquipmentActionKey(action);
            }
        }

        ClearEquipmentKeyUpdates();
    }

    private void ClearEquipmentKeyUpdates()
    {
        if (_equipmentKeyUpdates.Count == 0)
            return;

        _gameStates.GameStateApplied -= OnEquipmentStateApplied;
        _equipmentKeyUpdates.Clear();
    }

    private EquipmentActionKey? GetEquipmentActionKey(Entity<ActionComponent> action)
    {
        if (_playerManager.LocalEntity is not { } player || action.Comp.AttachedEntity != player ||
            action.Comp.Container is not { } item || item == player ||
            !EntityManager.TryGetComponent<MetaDataComponent>(item, out var itemMeta) ||
            itemMeta.EntityPrototype is not { } itemProto ||
            !EntityManager.TryGetComponent<MetaDataComponent>(action, out var actionMeta) ||
            actionMeta.EntityPrototype is not { } actionProto)
            return null;

        var inventory = EntityManager.System<InventorySystem>();
        if (!inventory.TryGetContainingSlot(item, out var slot) ||
            !inventory.TryGetSlotEntity(player, slot.Name, out var equipped) || equipped != item ||
            !EntityManager.TryGetComponent<ActionsContainerComponent>(item, out var actions) ||
            actions.Container is not { } container || !container.Contains(action))
            return null;

        // Actions the item keeps for itself (e.g. a light's self-toggle) do not compete for a wearer's slot.
        foreach (var other in container.ContainedEntities)
        {
            if (other != action.Owner &&
                _actionsSystem?.GetAction(other, logError: false)?.Comp.AttachedEntity == player &&
                (!EntityManager.TryGetComponent<MetaDataComponent>(other, out var otherMeta) ||
                    otherMeta.EntityPrototype?.ID == actionProto.ID))
                return null;
        }

        return new EquipmentActionKey(slot.Name, itemProto.ID, actionProto.ID);
    }

    private EquipmentActionKey? ForgetEquipmentAction(EntityUid action)
    {
        _pendingSlots.Remove((action, true));
        _pendingSlots.Remove((action, false));
        return _equipmentActions.Remove(action, out var key) ? key : null;
    }

    private void ClearActionSlotReservations()
    {
        ClearEquipmentKeyUpdates();
        _pendingSlots.Clear();
        _equipmentActions.Clear();
        _removedActionSlots.Clear();
        _deferActionSlots = false;
    }

    private bool TryRestoreRemovedAction(EntityUid action, EquipmentActionKey? key)
    {
        var slotIndex = -1;
        var ambiguous = false;
        foreach (var (slot, previous) in _removedActionSlots)
        {
            if (slot >= _actions.Count || _actions[slot] != null)
                continue;

            if (previous.Action == action)
            {
                slotIndex = slot;
                ambiguous = false;
                break;
            }

            if (key == null || key != previous.Equipment ||
                _actionsSystem?.GetAction(previous.Action, logError: false)?.Comp.AttachedEntity == _playerManager.LocalEntity)
                continue;

            ambiguous |= slotIndex >= 0;
            slotIndex = slot;
        }

        if (slotIndex < 0 || ambiguous)
            return false;

        _actions[slotIndex] = action;
        _removedActionSlots.Remove(slotIndex);
        return true;
    }
}
