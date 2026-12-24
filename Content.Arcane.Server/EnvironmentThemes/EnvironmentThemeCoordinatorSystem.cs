using Content.Arcane.Common.CCVar;
using Content.Arcane.Shared.EnvironmentThemes;
using Content.Shared.GameTicking;
using Content.Shared.GameTicking.Events;
using Robust.Server.Player;
using Robust.Shared.Configuration;
using Robust.Shared.Enums;
using Robust.Shared.Player;

namespace Content.Arcane.Server.EnvironmentThemes;

/// <summary>
/// Owns the shift's theme selection and synchronizes it across admission and reconnects.
/// </summary>
public sealed partial class EnvironmentThemeCoordinatorSystem : EntitySystem
{
    [Dependency] private IConfigurationManager _cfg = default!;
    [Dependency] private IPrototypeManager _prototypes = default!;
    [Dependency] private IPlayerManager _players = default!;

    private string _defaultEnvironment = string.Empty;

    public ProtoId<EnvironmentThemePrototype> ActiveEnvironmentTheme { get; private set; }
    public ProtoId<AirlockThemePrototype> ActiveAirlockTheme { get; private set; }
    public EnvironmentThemePolicy ActivePolicy { get; private set; } = EnvironmentThemePolicy.Force;
    public int RoundGeneration { get; private set; }
    internal uint ThemeRevision { get; private set; }

    public override void Initialize()
    {
        base.Initialize();
        _defaultEnvironment = _cfg.GetCVar(ArcaneCVars.EnvThemeDefaultEnvironment);
        (ActiveEnvironmentTheme, ActiveAirlockTheme) =
            EnvironmentThemeResolver.ResolveEffectivePair(_prototypes, _defaultEnvironment, null);
        Subs.CVar(_cfg, ArcaneCVars.EnvThemeDefaultEnvironment, value => _defaultEnvironment = value, true);
        Subs.CVar(_cfg, ArcaneCVars.EnvThemePolicy, OnPolicyChanged, true);
        SubscribeLocalEvent<RoundRestartCleanupEvent>(OnRoundRestart);
        SubscribeLocalEvent<PrototypesReloadedEventArgs>(OnPrototypesReloaded);
        _players.PlayerStatusChanged += OnPlayerStatusChanged;
    }

    public override void Shutdown()
    {
        _players.PlayerStatusChanged -= OnPlayerStatusChanged;
        base.Shutdown();
    }

    private void OnPolicyChanged(string value)
    {
        var policy = string.Equals(value, "personal", StringComparison.OrdinalIgnoreCase)
            ? EnvironmentThemePolicy.Personal
            : EnvironmentThemePolicy.Force;
        if (ActivePolicy == policy)
            return;
        ActivePolicy = policy;
        BroadcastState();
    }

    private void OnPrototypesReloaded(PrototypesReloadedEventArgs args)
    {
        if (!args.WasModified<EnvironmentThemePrototype>() && !args.WasModified<AirlockThemePrototype>())
            return;

        var pair = EnvironmentThemeResolver.ResolveEffectivePair(_prototypes, ActiveEnvironmentTheme.Id, ActiveAirlockTheme.Id);
        if (pair == (ActiveEnvironmentTheme, ActiveAirlockTheme))
            return;

        (ActiveEnvironmentTheme, ActiveAirlockTheme) = pair;
        ThemeRevision++;
        BroadcastState();
    }

    private void OnRoundRestart(RoundRestartCleanupEvent args)
    {
        RoundGeneration++;
        SetActiveTheme(_defaultEnvironment, null);
    }

    /// <summary>
    /// Commits a resolved theme pair without changing gameplay or the next-round default.
    /// </summary>
    public void SetActiveTheme(string? envId, string? airlockId = null)
    {
        (ActiveEnvironmentTheme, ActiveAirlockTheme) =
            EnvironmentThemeResolver.ResolveEffectivePair(_prototypes, envId, airlockId);
        ThemeRevision++;
        BroadcastState();
    }

    private EnvironmentThemeStateEvent GetState()
    {
        return new(ActiveEnvironmentTheme, ActiveAirlockTheme, ActivePolicy, RoundGeneration);
    }

    private void BroadcastState()
    {
        RaiseNetworkEvent(GetState(), Filter.Empty().AddPlayers(_players.NetworkedSessions));
    }

    private void OnPlayerStatusChanged(object? sender, SessionStatusEventArgs args)
    {
        if (args.NewStatus is SessionStatus.Connected or SessionStatus.InGame)
            RaiseNetworkEvent(GetState(), args.Session);
    }
}
