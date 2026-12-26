using Content.Arcane.Shared.PdaMessenger;
using Content.Shared.Administration;
using Robust.Shared.Console;

namespace Content.Arcane.Server.PdaMessenger;

/// <summary>
/// Opens the authorized NanoMax conversation associated with a private game chat notification.
/// </summary>
[AnyCommand]
public sealed partial class PdaMessengerChatReplyCommand : LocalizedEntityCommands
{
    public const string CommandName = PdaMessengerPrivateChatEvent.ReplyCommand;

    [Dependency] private PdaMessengerCartridgeSystem _messenger = default!;

    public override string Command => CommandName;

    public override void Execute(IConsoleShell shell, string argStr, string[] args)
    {
        if (args.Length != 1 || !Guid.TryParseExact(args[0], "N", out var token) ||
            shell.Player is not { } player || !_messenger.TryOpenChatReply(player, token))
            shell.WriteError(Loc.GetString("pda-messenger-chat-reply-unavailable"));
    }
}
