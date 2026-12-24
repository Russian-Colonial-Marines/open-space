using Content.Arcane.Shared.NanoGallery;
using Content.Arcane.Shared.PdaMessenger;
using Content.Client.UserInterface.Fragments;
using Content.Shared.CartridgeLoader;
using JetBrains.Annotations;
using Robust.Client.UserInterface;

namespace Content.Arcane.Client.PdaMessenger;

/// <summary>
/// Client cartridge UI fragment controller for Arcane PDA Messenger.
/// </summary>
[UsedImplicitly]
public sealed partial class PdaMessengerUi : UIFragment
{
    private BoundUserInterface? _userInterface;
    private PdaMessengerUiFragment? _fragment;

    /// <inheritdoc />
    public override Control GetUIFragmentRoot()
    {
        return _fragment!;
    }

    /// <inheritdoc />
    public override void Setup(BoundUserInterface userInterface, EntityUid? fragmentOwner)
    {
        if (_fragment is { Disposed: false } && ReferenceEquals(_userInterface, userInterface))
            return;

        _userInterface = userInterface;
        _fragment = new PdaMessengerUiFragment();
        var fragment = _fragment;
        fragment.OnSend += (recipientId, text, image, reply) =>
        {
            fragment.StopLocalTyping();
            Send(userInterface, new PdaMessengerSendMessage(recipientId, text, image, reply));
        };
        _fragment.OnAction += payload => Send(userInterface, payload);
        _fragment.OnMediaRequest += image => userInterface.SendMessage(new CartridgeUiMessage(new PdaMediaImageRequest(image)));
        _fragment.OnOpenConversation += conversationId =>
            Send(userInterface, new PdaMessengerOpenConversation(conversationId));
    }

    /// <inheritdoc />
    public override void UpdateState(BoundUserInterfaceState state)
    {
        if (state is PdaMessengerUiState messengerState)
            _fragment?.UpdateState(messengerState);
    }

    public override void ReceiveMessage(BoundUserInterfaceMessage message)
    {
        if (message is PdaMediaImageMessage image)
            _fragment?.UpdateMedia(image);
        else if (message is PdaMessengerForwardResult result)
            _fragment?.UpdateForward(result);
        else if (message is PdaMessengerEditResult edit)
            _fragment?.UpdateEdit(edit);
        else if (message is PdaMessengerGroupCreateResult groupCreate)
            _fragment?.UpdateGroupCreate(groupCreate);
        else if (message is PdaMessengerGroupEditResult groupEdit)
            _fragment?.UpdateGroupEdit(groupEdit);
        else if (message is PdaMessengerCommonGroupsReply groups)
            _fragment?.ReceiveCommonGroups(groups);
        else if (message is PdaMessengerTypingUiMessage typing)
            _fragment?.ReceiveTyping(typing);
    }

    private static void Send(BoundUserInterface userInterface, IPdaMessengerUiMessagePayload payload)
    {
        userInterface.SendMessage(new CartridgeUiMessage(new PdaMessengerUiMessageEvent(payload)));
    }
}
