using Content.Shared.Containers;
using Content.Shared.Weapons.Ranged.Components;
using Content.Shared.Weapons.Ranged.Events;

namespace Content.Shared.Weapons.Ranged.Systems;

public partial class SharedGunSystem
{
    [Dependency] private SlotBasedConnectedContainerSystem _slotBasedContainers = default!; // Arcane

    private void InitializeClothing()
    {
        SubscribeLocalEvent<ClothingSlotAmmoProviderComponent, TakeAmmoEvent>(OnClothingTakeAmmo);
        SubscribeLocalEvent<ClothingSlotAmmoProviderComponent, GetAmmoCountEvent>(OnClothingAmmoCount);
    }

    private void OnClothingTakeAmmo(EntityUid uid, ClothingSlotAmmoProviderComponent component, TakeAmmoEvent args)
    {
        // Arcane-Edit-Start: Use the configured ammo slot priority.
        if (GetClothingAmmoContainer(uid, component, args.FireCostMultiplier) is { } container)
            RaiseLocalEvent(container, args);
        // Arcane-Edit-End
    }

    private void OnClothingAmmoCount(EntityUid uid, ClothingSlotAmmoProviderComponent component, ref GetAmmoCountEvent args)
    {
        // Arcane-Edit-Start: Match the container used when firing.
        if (GetClothingAmmoContainer(uid, component, args.FireCostMultiplier) is { } container)
            RaiseLocalEvent(container, ref args);
        // Arcane-Edit-End
    }

    // Arcane-Start
    private EntityUid? GetClothingAmmoContainer(EntityUid uid, ClothingSlotAmmoProviderComponent component, float fireCostMultiplier)
    {
        if (component.PreferredAmmoSlot is not { } preferredSlot)
        {
            var ev = new GetConnectedContainerEvent();
            RaiseLocalEvent(uid, ref ev);
            return ev.ContainerEntity;
        }

        _slotBasedContainers.TryGetConnectedContainer(uid, out var preferred, preferredSlot);
        if (preferred is { } primary && HasClothingAmmo(primary, fireCostMultiplier))
            return primary;

        _slotBasedContainers.TryGetConnectedContainer(uid, out var alternative, ~preferredSlot);
        if (alternative is { } secondary && HasClothingAmmo(secondary, fireCostMultiplier))
            return secondary;

        // A connected empty container still provides the capacity for the ammo display.
        return preferred ?? alternative;
    }

    private bool HasClothingAmmo(EntityUid container, float fireCostMultiplier)
    {
        var count = new GetAmmoCountEvent { FireCostMultiplier = fireCostMultiplier };
        RaiseLocalEvent(container, ref count);
        return count.Count > 0;
    }
    // Arcane-End
}
