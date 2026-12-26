using System.Linq;
using Content.Shared.CartridgeLoader;
using Content.Shared.Containers.ItemSlots;

namespace Content.Arcane.Server.PdaMessenger;

public sealed partial class PdaMessengerCartridgeSystem
{
    private const string NanoMaxCartridge = "NanoChatCartridge";
    private const string MessengerCompatibilityCartridge = "PdaMessengerCartridge";

    private void OnMessengerInstall(ref ProgramInstallationAttempt args)
    {
        if (args.Prototype is NanoMaxCartridge or MessengerCompatibilityCartridge &&
            HasMessengerOnDisk(args.LoaderUid))
            args.Cancelled = true;
    }

    private void OnMessengerInsert(Entity<CartridgeLoaderComponent> loader, ref ItemSlotInsertAttemptEvent args)
    {
        if (ReferenceEquals(args.Slot, loader.Comp.CartridgeSlot) &&
            HasComp<PdaMessengerCartridgeComponent>(args.Item) && HasMessengerOnDisk(loader))
            args.Cancelled = true;
    }

    private bool HasMessengerOnDisk(EntityUid loader)
        => _cartridgeLoader.GetDiskPrograms(loader).Any(program => HasComp<PdaMessengerCartridgeComponent>(program));
}
