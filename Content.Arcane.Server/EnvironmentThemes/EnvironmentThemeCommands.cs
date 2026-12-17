using Content.Arcane.Common.CCVar;
using Content.Arcane.Shared.EnvironmentThemes;
using Content.Server.Administration;
using Content.Server.Administration.Logs;
using Content.Server.GameTicking;
using Content.Shared.Administration;
using Content.Shared.Database;
using Content.Shared.GameTicking;
using Robust.Shared.Configuration;
using Robust.Shared.Console;

namespace Content.Arcane.Server.EnvironmentThemes;

[AdminCommand(AdminFlags.Server | AdminFlags.Round)]
public sealed partial class EnvironmentThemeSetCommand : LocalizedEntityCommands
{
    [Dependency] private IPrototypeManager _prototypes = default!;
    [Dependency] private EnvironmentThemeCoordinatorSystem _coordinator = default!;
    [Dependency] private IAdminLogManager _adminLog = default!;

    public override string Command => "themeset";
    public override string Description => Loc.GetString("cmd-envtheme-set-desc");
    public override string Help => Loc.GetString("cmd-envtheme-set-help");

    public override void Execute(IConsoleShell shell, string argStr, string[] args)
    {
        if (args.Length != 1)
        {
            shell.WriteError(Help);
            return;
        }
        var id = args[0].ToLowerInvariant() switch
        {
            "new" => "NewArcane",
            "old" => "OldArcane",
            _ => null,
        };
        if (id == null || !_prototypes.TryIndex<EnvironmentThemePrototype>(id, out var theme))
        {
            shell.WriteError(Loc.GetString("cmd-envtheme-unknown-theme", ("id", args[0])));
            return;
        }

        _coordinator.SetActiveTheme(theme.ID);
        _adminLog.Add(LogType.AdminMessage, LogImpact.Medium,
            $"{shell.Player?.Name ?? "Console"} set environment theme to {args[0].ToLowerInvariant()}.");
        shell.WriteLine(Loc.GetString("cmd-envtheme-applied",
            ("env", Loc.GetString(theme.Name))));
    }

    public override CompletionResult GetCompletion(IConsoleShell shell, string[] args)
    {
        return args.Length == 1 ? CompletionResult.FromOptions(new[] { "new", "old" }) : CompletionResult.Empty;
    }
}

[AdminCommand(AdminFlags.Server | AdminFlags.Round)]
public sealed partial class EnvironmentThemePolicyCommand : LocalizedEntityCommands
{
    [Dependency] private IConfigurationManager _cfg = default!;
    [Dependency] private IAdminLogManager _adminLog = default!;

    public override string Command => "themeforce";
    public override string Description => Loc.GetString("cmd-envtheme-policy-desc");
    public override string Help => Loc.GetString("cmd-envtheme-policy-help");

    public override void Execute(IConsoleShell shell, string argStr, string[] args)
    {
        if (args.Length != 1 || !bool.TryParse(args[0], out var force))
        {
            shell.WriteError(Help);
            return;
        }

        _cfg.SetCVar(ArcaneCVars.EnvThemePolicy, force ? "force" : "personal");
        var value = force ? "true" : "false";
        _adminLog.Add(LogType.AdminMessage, LogImpact.Medium,
            $"{shell.Player?.Name ?? "Console"} set forced environment theme to {value}.");
        shell.WriteLine(Loc.GetString("cmd-envtheme-policy-applied", ("force", value)));
    }

    public override CompletionResult GetCompletion(IConsoleShell shell, string[] args)
    {
        return args.Length == 1 ? CompletionResult.FromOptions(new[] { "true", "false" }) : CompletionResult.Empty;
    }
}

[AdminCommand(AdminFlags.Server | AdminFlags.Round)]
public sealed partial class EnvironmentThemeVoteCommand : LocalizedEntityCommands
{
    [Dependency] private ServerGameTicker _ticker = default!;
    [Dependency] private EnvironmentThemeVoteSystem _votes = default!;
    [Dependency] private IAdminLogManager _adminLog = default!;

    public override string Command => "themevote";
    public override string Description => Loc.GetString("cmd-envtheme-vote-desc");
    public override string Help => Loc.GetString("cmd-envtheme-vote-help");

    public override void Execute(IConsoleShell shell, string argStr, string[] args)
    {
        if (args.Length != 0)
        {
            shell.WriteError(Help);
            return;
        }
        if (_ticker.RunLevel == GameRunLevel.PostRound)
        {
            shell.WriteError(Loc.GetString("cmd-envtheme-vote-post-round"));
            return;
        }
        if (_votes.VoteRunning || !_votes.TryStartManualVote(shell.Player))
        {
            shell.WriteError(Loc.GetString("cmd-envtheme-vote-already-running"));
            return;
        }
        _adminLog.Add(LogType.Vote, LogImpact.Medium,
            $"{shell.Player?.Name ?? "Console"} started an environment theme vote.");
    }

    public override CompletionResult GetCompletion(IConsoleShell shell, string[] args) => CompletionResult.Empty;
}
