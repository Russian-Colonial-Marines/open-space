using System.Linq;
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

    public override string Command => "envtheme_set";
    public override string Description => Loc.GetString("cmd-envtheme-set-desc");
    public override string Help => Loc.GetString("cmd-envtheme-set-help");

    public override void Execute(IConsoleShell shell, string argStr, string[] args)
    {
        if (args.Length is not (1 or 2))
        {
            shell.WriteError(Help);
            return;
        }
        if (!_prototypes.HasIndex<EnvironmentThemePrototype>(args[0]))
        {
            shell.WriteError(Loc.GetString("cmd-envtheme-unknown-theme", ("id", args[0])));
            return;
        }
        if (args.Length == 2 && !_prototypes.HasIndex<AirlockThemePrototype>(args[1]))
        {
            shell.WriteError(Loc.GetString("cmd-envtheme-unknown-theme", ("id", args[1])));
            return;
        }

        if (args.Length == 2 && !IsCompatible(args[0], args[1]))
        {
            shell.WriteError(Help);
            return;
        }

        _coordinator.SetActiveTheme(args[0], args.Length == 2 ? args[1] : null);
        _adminLog.Add(LogType.AdminMessage, LogImpact.Medium,
            $"{shell.Player?.Name ?? "Console"} set environment theme to {_coordinator.ActiveEnvironmentTheme.Id} (airlocks: {_coordinator.ActiveAirlockTheme.Id}).");
        shell.WriteLine(Loc.GetString("cmd-envtheme-applied",
            ("env", _coordinator.ActiveEnvironmentTheme.Id), ("airlock", _coordinator.ActiveAirlockTheme.Id)));
    }

    private bool IsCompatible(string environment, string airlock)
    {
        return EnvironmentThemeResolver.ResolveEffectivePair(_prototypes, environment, airlock).Airlock.Id == airlock;
    }

    public override CompletionResult GetCompletion(IConsoleShell shell, string[] args)
    {
        return args.Length switch
        {
            1 => CompletionResult.FromOptions(CompletionHelper.PrototypeIDs<EnvironmentThemePrototype>(true, _prototypes)),
            2 when _prototypes.HasIndex<EnvironmentThemePrototype>(args[0]) => CompletionResult.FromOptions(
                CompletionHelper.PrototypeIDs<AirlockThemePrototype>(true, _prototypes)
                    .Where(option => IsCompatible(args[0], option.Value))),
            _ => CompletionResult.Empty,
        };
    }
}

[AdminCommand(AdminFlags.Server | AdminFlags.Round)]
public sealed partial class EnvironmentThemePolicyCommand : LocalizedEntityCommands
{
    [Dependency] private IConfigurationManager _cfg = default!;
    [Dependency] private IAdminLogManager _adminLog = default!;

    public override string Command => "envtheme_policy";
    public override string Description => Loc.GetString("cmd-envtheme-policy-desc");
    public override string Help => Loc.GetString("cmd-envtheme-policy-help");

    public override void Execute(IConsoleShell shell, string argStr, string[] args)
    {
        if (args.Length != 1 || !string.Equals(args[0], "force", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(args[0], "personal", StringComparison.OrdinalIgnoreCase))
        {
            shell.WriteError(Help);
            return;
        }

        var policy = args[0].ToLowerInvariant();
        _cfg.SetCVar(ArcaneCVars.EnvThemePolicy, policy);
        _adminLog.Add(LogType.AdminMessage, LogImpact.Medium,
            $"{shell.Player?.Name ?? "Console"} set environment theme policy to {policy}.");
        shell.WriteLine(Loc.GetString("cmd-envtheme-policy-applied", ("policy", policy)));
    }

    public override CompletionResult GetCompletion(IConsoleShell shell, string[] args)
    {
        return args.Length == 1 ? CompletionResult.FromOptions(new[] { "force", "personal" }) : CompletionResult.Empty;
    }
}

[AdminCommand(AdminFlags.Server | AdminFlags.Round)]
public sealed partial class EnvironmentThemeVoteCommand : LocalizedEntityCommands
{
    [Dependency] private ServerGameTicker _ticker = default!;
    [Dependency] private EnvironmentThemeVoteSystem _votes = default!;
    [Dependency] private IAdminLogManager _adminLog = default!;

    public override string Command => "envtheme_vote";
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
