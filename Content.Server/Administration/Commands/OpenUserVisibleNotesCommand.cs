using Content.Server.Administration.Notes;
using Content.Shared.Administration;
using Content.Shared.CCVar;
using Robust.Shared.Configuration;
using Robust.Shared.Console;
// Arcane-Start
using Robust.Shared.Network;
using Robust.Shared.Timing;
// Arcane-End

namespace Content.Server.Administration.Commands;

[AnyCommand]
public sealed partial class OpenUserVisibleNotesCommand : IConsoleCommand
{
    [Dependency] private IConfigurationManager _configuration = default!;
    [Dependency] private IAdminNotesManager _notes = default!;
    // Arcane-Start
    [Dependency] private IGameTiming _timing = default!;

    private static readonly TimeSpan Cooldown = TimeSpan.FromSeconds(2);
    private const int MaxTrackedUsers = 512;
    private readonly Dictionary<NetUserId, TimeSpan> _lastExecuted = new();
    // Arcane-End

    public const string CommandName = "adminremarks";

    public string Command => CommandName;
    public string Description => Loc.GetString("admin-remarks-command-description");
    public string Help => $"Usage: {Command}";

    public async void Execute(IConsoleShell shell, string argStr, string[] args)
    {
        if (!_configuration.GetCVar(CCVars.SeeOwnNotes))
        {
            shell.WriteError(Loc.GetString("admin-remarks-command-error"));
            return;
        }

        if (shell.Player is not { } player)
        {
            shell.WriteError(Loc.GetString("shell-cannot-run-command-from-server"));
            return;
        }

        // Arcane-Start: cooldown and exception guard for unprivileged DB command
        var now = _timing.RealTime;
        if (_lastExecuted.TryGetValue(player.UserId, out var last) && now - last < Cooldown)
            return;

        if (_lastExecuted.Count >= MaxTrackedUsers)
            _lastExecuted.Clear();

        _lastExecuted[player.UserId] = now;

        try
        {
            await _notes.OpenUserNotesEui(player);
        }
        catch (Exception ex)
        {
            Logger.GetSawmill("admin.notes").Error($"Error opening user notes EUI for {player.Name}: {ex}");
        }
        // Arcane-End
    }
}
