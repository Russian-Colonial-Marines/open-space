namespace Content.Arcane.Shared.PdaMessenger;

/// <summary>
/// A shared NanoMax group badge from a curated stock-sprite catalog, not a Gallery image or an arbitrary resource.
/// Wire values are stable and start at one; a null value restores the group's initials.
/// </summary>
[Serializable, NetSerializable]
public enum PdaMessengerGroupIcon : byte
{
    Cargo = 1,
    Engineering = 2,
    Medical = 3,
    Science = 4,
    Security = 5,
    Hydroponics = 6,
    Kitchen = 7,
    Telecoms = 8,
    Robotics = 9,
    Chemistry = 10,
    Library = 11,
    Arcade = 12,
    Bar = 13,
    Salvage = 14,
    Mail = 15,
    Arrivals = 16,
    Wrench = 17,
    Flashlight = 18,
    Guitar = 19,
    TwentySidedDie = 20,
    Grimoire = 21,
    ClownPda = 22,
    Mop = 23,
    PizzaBox = 24,
}
