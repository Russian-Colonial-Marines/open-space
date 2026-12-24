using Content.Arcane.Shared.PdaMessenger;
using Content.Shared.CartridgeLoader;
using Content.Shared.PDA;
using Robust.Shared.Player;

namespace Content.Arcane.Server.PdaMessenger;

public sealed partial class PdaMessengerCartridgeSystem
{
    private void RelayTyping(Entity<PdaMessengerCartridgeComponent> program, EntityUid loader, EntityUid actor,
        string user, PdaMessengerTypingRequest request)
    {
        if (!request.Active)
        {
            StopTyping(program.Owner, actor);
            return;
        }

        if (request.ConversationId is not { Length: > 0 and <= 64 } conversation ||
            request.PeerId is not { Length: > 0 and <= 64 } peer ||
            program.Comp.OpenConversation != conversation || program.Comp.Server is not { } address ||
            (conversation.StartsWith(PdaMessengerConversation.GroupPrefix, StringComparison.Ordinal)
                ? peer != conversation
                : PdaMessengerConversation.GetId(user, peer) != conversation) ||
            !CanTypeFrom(loader, user, conversation, address, program.Owner, actor))
            return;

        var ev = new PdaMessengerTypingRelayEvent(program.Owner, actor,
            new PdaMessengerTypingSource(loader, user, address, conversation, peer));
        RaiseLocalEvent(ref ev);
    }

    private void StopTyping(EntityUid program, EntityUid actor)
    {
        var ev = new PdaMessengerTypingRelayEvent(program, actor, null);
        RaiseLocalEvent(ref ev);
    }

    internal bool CanTypeFrom(EntityUid loader, string user, string conversation, string address, EntityUid program, EntityUid actor)
        => GetSendBlock(actor) == null && TryCard(loader, out var card) && card.Listed &&
           _ui.IsUiOpen(loader, PdaUiKey.Key, actor) &&
           TryTypingView(loader, user, conversation, address, out var current) && current == program;

    private bool TryTypingView(EntityUid loader, string user, string conversation, string address, out EntityUid program)
    {
        program = default;
        if (!_enabled || TerminatingOrDeleted(loader) || !TryCard(loader, out var card) || card.UserId != user ||
            !TryComp<CartridgeLoaderComponent>(loader, out var device) || device.ActiveProgram is not { } current ||
            !TryComp<PdaMessengerCartridgeComponent>(current, out var messenger) ||
            messenger.User?.UserId != user || messenger.Server != address || messenger.OpenConversation != conversation ||
            !_ui.IsUiOpen(loader, PdaUiKey.Key))
            return false;

        program = current;
        return true;
    }

    internal EntityUid? GetTypingViewer(EntityUid loader, string user, string conversation, string address)
    {
        if (!TryTypingView(loader, user, conversation, address, out _))
            return null;

        // PDA UI is single-user. Send an ephemeral message to its actual viewer, not to the loader's PVS.
        foreach (var actor in _ui.GetActors(loader, PdaUiKey.Key))
        {
            if (TryComp<ActorComponent>(actor, out var session) && session.PlayerSession.AttachedEntity == actor)
                return actor;
        }

        return null;
    }

    internal void DeliverTyping(EntityUid loader, EntityUid actor, PdaMessengerTypingUiMessage message)
        => _ui.ServerSendUiMessage(loader, PdaUiKey.Key, message, actor);
}

internal readonly record struct PdaMessengerTypingSource(EntityUid Loader, string User, string Address, string Conversation, string Peer);

/// <summary>
/// A validated open-cartridge input signal. A missing source stops the actor's current pulse.
/// This event never leaves the server.
/// </summary>
[ByRefEvent]
internal readonly record struct PdaMessengerTypingRelayEvent(EntityUid Program, EntityUid Actor, PdaMessengerTypingSource? Source);
