using Content.Arcane.Shared.NanoGallery;
using Content.Client.UserInterface.Fragments;
using Content.Shared.CartridgeLoader;
using JetBrains.Annotations;
using Robust.Client.UserInterface;

namespace Content.Arcane.Client.NanoGallery;

/// <summary>
/// Hosts the gallery and routes requests through the currently active PDA cartridge.
/// </summary>
[UsedImplicitly]
public sealed partial class NanoGalleryUi : UIFragment
{
    private BoundUserInterface? _userInterface;
    private NanoGalleryFragment? _fragment;

    public override Control GetUIFragmentRoot() => _fragment!;

    public override void Setup(BoundUserInterface userInterface, EntityUid? fragmentOwner)
    {
        // The loader calls Setup again when only its installed programs change.
        if (_fragment is { Disposed: false } && ReferenceEquals(_userInterface, userInterface))
            return;

        _userInterface = userInterface;
        _fragment = new NanoGalleryFragment(message => userInterface.SendMessage(new CartridgeUiMessage(message)));
    }

    public override void UpdateState(BoundUserInterfaceState state)
    {
        if (state is NanoGalleryUiState gallery)
            _fragment?.ApplyState(gallery);
    }

    public override void ReceiveMessage(BoundUserInterfaceMessage message)
    {
        if (message is PdaMediaImageMessage image)
            _fragment?.ApplyImage(image);
    }
}
