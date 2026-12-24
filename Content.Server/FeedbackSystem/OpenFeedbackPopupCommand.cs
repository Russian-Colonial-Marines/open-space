using Content.Shared.Administration;
using Content.Shared.FeedbackSystem;
using Robust.Shared.Console; // Arcane-Edit: Robust.Shared.Toolshed > Robust.Shared.Console

namespace Content.Server.FeedbackSystem;

/// <summary>
/// Opens the feedback popup window for the executing session
/// </summary>
[AnyCommand]
// Arcane-Edit-Start: Use IConsoleCommand instead of ToolshedCommand to prevent semicolon chaining
public sealed partial class OpenFeedbackPopupCommand : IConsoleCommand
{
    [Dependency] private ISharedFeedbackManager _feedback = null!;

    public string Command => "openfeedbackpopup";
    public string Description => Loc.GetString("command-description-openfeedbackpopup");
    public string Help => $"Usage: {Command}";

    public void Execute(IConsoleShell shell, string argStr, string[] args)
    {
        if (shell.Player is not { } session)
            return;

        _feedback.OpenForSession(session);
    }
}
// Arcane-Edit-End
