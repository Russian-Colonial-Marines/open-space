using Content.Shared.Inventory; // Arcane
using Content.Shared.Weapons.Ranged.Systems;
using Robust.Shared.GameStates;

namespace Content.Shared.Weapons.Ranged.Components;

/// <summary>
/// This is used for relaying ammo events
/// to an entity in the user's clothing slot.
/// </summary>
[RegisterComponent, NetworkedComponent, Access(typeof(SharedGunSystem))]
public sealed partial class ClothingSlotAmmoProviderComponent : AmmoProviderComponent // Arcane-Edit: Configure an optional ammo slot priority.
{
    // Arcane-Start
    /// <summary>
    /// Slot preferred when it can supply ammunition. Other linked slots are used when it cannot.
    /// </summary>
    [DataField]
    public SlotFlags? PreferredAmmoSlot;
    // Arcane-End
}
