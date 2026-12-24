using System.Linq;
using System.Threading;
using Content.Arcane.Common.CCVar;
using Content.Arcane.Shared.EnvironmentThemes;
using Content.Server.Chat.Managers;
using Content.Server.GameTicking;
using Content.Server.Voting;
using Content.Server.Voting.Managers;
using Content.Shared.GameTicking;
using Content.Shared.GameTicking.Events;
using Robust.Server.Player;
using Robust.Shared.Configuration;
using Robust.Shared.Enums;
using Robust.Shared.Player;
using Robust.Shared.Random;
using Robust.Shared.Timing;
using Timer = Robust.Shared.Timing.Timer;

namespace Content.Arcane.Server.EnvironmentThemes;

/// <summary>
/// Runs restart-scoped lobby votes and explicit administrator votes through the existing vote manager.
/// </summary>
public sealed partial class EnvironmentThemeVoteSystem : EntitySystem
{
    [Dependency] private IConfigurationManager _cfg = default!;
    [Dependency] private IPrototypeManager _prototypes = default!;
    [Dependency] private IPlayerManager _players = default!;
    [Dependency] private ServerGameTicker _ticker = default!;
    [Dependency] private IVoteManager _voteManager = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private IRobustRandom _random = default!;
    [Dependency] private IChatManager _chat = default!;
    [Dependency] private EnvironmentThemeCoordinatorSystem _coordinator = default!;

    private bool _voteEnabled;
    private TimeSpan _voteDelay;
    private TimeSpan _voteDuration;
    private TimeSpan _maxLobbyDelay;
    private TimeSpan _delayUsedThisLobby;
    private int _voteGeneration;
    private bool _voteStartedForGeneration;
    private bool _waitingForPlayersToStartVote;
    private bool _pendingStartOnNextTick;
    private bool _activeIsManual;
    private IVoteHandle? _activeVote;
    private string? _activeEnvironment;
    private uint _activeThemeRevision;
    private TimeSpan _activeVoteEndTime;
    private float _activeVoteTimeScale;
    private bool _recheckCountdownOnResume;
    private PendingVoteResult? _pendingResult;
    private CancellationTokenSource? _timerCancel;

    public bool VoteRunning => _activeVote != null || _pendingResult != null;

    private enum VoteStage : byte
    {
        Environment,
        Airlock,
    }

    private sealed record PendingVoteResult(
        VoteStage Stage,
        int Generation,
        uint ThemeRevision,
        bool IsManualAdminVote,
        int[] Votes,
        object[] Winners,
        ICommonSession? Initiator,
        string? Environment);

    public override void Initialize()
    {
        base.Initialize();
        Subs.CVar(_cfg, ArcaneCVars.EnvThemeVoteEnabled, value => _voteEnabled = value, true);
        Subs.CVar(_cfg, ArcaneCVars.EnvThemeVoteDelay, value =>
            _voteDelay = TimeSpan.FromSeconds(float.IsFinite(value) && value >= 0 && value <= int.MaxValue / 1000
                ? value : ArcaneCVars.EnvThemeVoteDelay.DefaultValue), true);
        Subs.CVar(_cfg, ArcaneCVars.EnvThemeVoteDuration, value => _voteDuration = TimeSpan.FromSeconds(Math.Max(1, value)), true);
        Subs.CVar(_cfg, ArcaneCVars.EnvThemeMaxLobbyDelay, value => _maxLobbyDelay = TimeSpan.FromSeconds(Math.Max(0, value)), true);
        SubscribeLocalEvent<RoundRestartCleanupEvent>(OnRoundRestart);
        SubscribeLocalEvent<RoundStartingEvent>(OnRoundStarting);
        SubscribeLocalEvent<GameRunLevelChangedEvent>(OnRunLevelChanged);
        _players.PlayerStatusChanged += OnPlayerStatusChanged;
    }

    public override void Shutdown()
    {
        _players.PlayerStatusChanged -= OnPlayerStatusChanged;
        CancelPendingWork();
        base.Shutdown();
    }

    private void OnRoundRestart(RoundRestartCleanupEvent args)
    {
        CancelPendingWork();
        _delayUsedThisLobby = TimeSpan.Zero;
        _voteStartedForGeneration = false;
        var generation = _voteGeneration;
        _timerCancel = new();
        Timer.Spawn(_voteDelay, () => TryStartLobbyVote(generation), _timerCancel.Token);
    }

    private void OnPlayerStatusChanged(object? sender, SessionStatusEventArgs args)
    {
        if (args.NewStatus == SessionStatus.InGame && _ticker.RunLevel == GameRunLevel.PreRoundLobby
            && _waitingForPlayersToStartVote && !_voteStartedForGeneration)
        {
            // The ticker may process this same event after us and only then start its countdown.
            _pendingStartOnNextTick = true;
        }
    }

    private void TryStartLobbyVote(int generation)
    {
        if (generation != _voteGeneration || !_voteEnabled || !_ticker.LobbyEnabled || _ticker.DummyTicker
            || _ticker.RunLevel != GameRunLevel.PreRoundLobby || _ticker.IsStartingRound
            || _voteStartedForGeneration || VoteRunning)
            return;

        if (_ticker.LobbyRoundStartTime == null || !_players.Sessions.Any(session => session.Status == SessionStatus.InGame))
        {
            _waitingForPlayersToStartVote = true;
            return;
        }

        StartEnvironmentVote(null, false);
    }

    /// <summary>
    /// Starts an explicit vote in the lobby or during a round, independently of automatic voting policy.
    /// </summary>
    public bool TryStartManualVote(ICommonSession? initiator)
    {
        if (_ticker.RunLevel is not (GameRunLevel.PreRoundLobby or GameRunLevel.InRound) || VoteRunning)
            return false;
        StartEnvironmentVote(initiator, true);
        return true;
    }

    private void StartEnvironmentVote(ICommonSession? initiator, bool isManual)
    {
        if (!TryPrepareCountdown(requireCompletion: !isManual))
            return;

        var options = CreateOptions("env-theme-vote-title", initiator);
        foreach (var theme in _prototypes.EnumeratePrototypes<EnvironmentThemePrototype>()
                     .OrderBy(theme => theme.SortOrder).ThenBy(theme => theme.ID, StringComparer.Ordinal))
            options.Options.Add((GetEnvironmentThemeLabel(theme.Name), theme.ID));

        _waitingForPlayersToStartVote = false;
        _voteStartedForGeneration = true;
        StartVote(options, VoteStage.Environment, isManual, null);
    }

    private string GetEnvironmentThemeLabel(LocId name)
    {
        return Loc.TryGetString($"{name.Id}.theme", out var label) ? label : Loc.GetString(name);
    }

    private VoteOptions CreateOptions(LocId title, ICommonSession? initiator)
    {
        return new()
        {
            Title = Loc.GetString(title),
            InitiatorPlayer = initiator,
            InitiatorText = initiator?.Name ?? Loc.GetString("env-theme-vote-initiator-server"),
            Duration = _voteDuration,
        };
    }

    private void StartVote(VoteOptions options, VoteStage stage, bool isManual, string? environment)
    {
        var generation = _voteGeneration;
        var themeRevision = _coordinator.ThemeRevision;
        var handle = _voteManager.CreateVote(options);
        _activeVote = handle;
        _activeIsManual = isManual;
        _activeEnvironment = environment;
        _activeThemeRevision = themeRevision;
        _activeVoteEndTime = _timing.RealTime + options.Duration;
        _activeVoteTimeScale = _timing.TimeScale;
        _recheckCountdownOnResume = _ticker.RunLevel == GameRunLevel.PreRoundLobby && _ticker.Paused;
        handle.OnFinished += (sender, args) =>
        {
            if (!ReferenceEquals(_activeVote, sender))
                return;
            _pendingResult = new(stage, generation, themeRevision, isManual, args.Votes.ToArray(), args.Winners.ToArray(),
                options.InitiatorPlayer, environment);
            _activeVote = null;
            _activeEnvironment = null;
            _recheckCountdownOnResume = false;
        };
        handle.OnCancelled += sender =>
        {
            if (ReferenceEquals(_activeVote, sender))
            {
                _activeVote = null;
                _activeEnvironment = null;
                _recheckCountdownOnResume = false;
            }
        };
    }

    private bool TryPrepareCountdown(bool requireCompletion, TimeSpan? duration = null)
    {
        if (_ticker.RunLevel != GameRunLevel.PreRoundLobby || _ticker.Paused || _ticker.LobbyRoundStartTime is not { } startTime)
            return true;

        // Ballots use real uptime; the lobby deadline and DelayStart use simulation time.
        // Robust's TimeScale is inverse speed (0.5 runs the simulation twice as fast).
        var voteDuration = (duration ?? _voteDuration) / _timing.TimeScale;
        var remaining = startTime - _timing.CurTime;
        var budget = _maxLobbyDelay - _delayUsedThisLobby;
        // VoteManager finishes the ballot before our next update can apply its result.
        var minimum = voteDuration + _timing.TickPeriod;
        if (requireCompletion && remaining <= minimum && remaining + budget <= minimum)
            return false;

        var needed = voteDuration + TimeSpan.FromSeconds(5) / _timing.TimeScale - remaining;
        var extension = RequestLobbyDelay(needed, budget, _ticker.DelayStart);
        _delayUsedThisLobby += extension;
        return !requireCompletion || remaining + extension > minimum;
    }

    /// <summary>
    /// Returns only the extension actually accepted by the ticker, bounded by the remaining lobby budget.
    /// </summary>
    internal static TimeSpan RequestLobbyDelay(TimeSpan needed, TimeSpan budget, Func<TimeSpan, bool> delayStart)
    {
        var delta = needed < budget ? needed : budget;
        return delta > TimeSpan.Zero && delayStart(delta) ? delta : TimeSpan.Zero;
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);
        // The airlock ballot cannot replace a newer choice of environment, even with its captured fallback.
        if (_activeEnvironment != null && _activeThemeRevision != _coordinator.ThemeRevision)
            CancelPendingWork();
        RecheckLobbyVoteCountdown();
        if (_pendingStartOnNextTick && _waitingForPlayersToStartVote && !_voteStartedForGeneration
            && _ticker.RunLevel == GameRunLevel.PreRoundLobby && _ticker.LobbyRoundStartTime != null)
        {
            _pendingStartOnNextTick = false;
            _waitingForPlayersToStartVote = false;
            TryStartLobbyVote(_voteGeneration);
        }

        if (_pendingResult is not { } result)
            return;
        _pendingResult = null;
        if (result.Generation != _voteGeneration || _ticker.RunLevel == GameRunLevel.PostRound
            || !result.IsManualAdminVote && _ticker.RunLevel != GameRunLevel.PreRoundLobby
            || result.Stage == VoteStage.Airlock && result.ThemeRevision != _coordinator.ThemeRevision)
            return;
        if (result.Votes.All(v => v == 0))
        {
            if (result.Stage == VoteStage.Environment)
            {
                _chat.DispatchServerAnnouncement(Loc.GetString("env-theme-vote-cancelled",
                    ("theme", GetEnvironmentThemeLabel(_prototypes.Index(_coordinator.ActiveEnvironmentTheme).Name))));
            }
            else
            {
                AnnounceSelectedTheme();
            }

            return;
        }

        var winner = (string) _random.Pick(result.Winners);
        var environmentId = result.Stage == VoteStage.Environment ? winner : result.Environment;
        if (environmentId == null || !_prototypes.TryIndex<EnvironmentThemePrototype>(environmentId, out var environment))
            return;

        if (result.Stage == VoteStage.Environment && environment.AllowsAlternateAirlockThemes)
        {
            var airlocks = _prototypes.EnumeratePrototypes<AirlockThemePrototype>()
                .Where(theme => theme.SelectableAsAlternate || theme.ID == environment.DefaultAirlockTheme.Id)
                .OrderBy(theme => theme.SortOrder).ThenBy(theme => theme.ID, StringComparer.Ordinal).ToArray();
            if (airlocks.Length > 1 && TryPrepareCountdown(requireCompletion: true))
            {
                var options = CreateOptions("env-theme-airlock-vote-title", result.Initiator);
                foreach (var theme in airlocks)
                    options.Options.Add((Loc.GetString(theme.Name), theme.ID));
                // The optional airlock ballot must not discard the environment winner if it is cancelled.
                _coordinator.SetActiveTheme(environment.ID);
                StartVote(options, VoteStage.Airlock, result.IsManualAdminVote, environment.ID);
                return;
            }
        }

        _coordinator.SetActiveTheme(environment.ID, result.Stage == VoteStage.Airlock ? winner : null);
        AnnounceSelectedTheme();
    }

    private void AnnounceSelectedTheme()
    {
        _chat.DispatchServerAnnouncement(Loc.GetString("env-theme-vote-selected",
            ("theme", GetEnvironmentThemeLabel(_prototypes.Index(_coordinator.ActiveEnvironmentTheme).Name))));
    }

    private void RecheckLobbyVoteCountdown()
    {
        if (_activeVote == null || _ticker.RunLevel != GameRunLevel.PreRoundLobby || _ticker.IsStartingRound)
            return;
        if (_ticker.Paused)
        {
            _recheckCountdownOnResume = true;
            return;
        }
        if (!_recheckCountdownOnResume && _activeVoteTimeScale == _timing.TimeScale)
            return;

        _recheckCountdownOnResume = false;
        _activeVoteTimeScale = _timing.TimeScale;
        var remaining = _activeVoteEndTime - _timing.RealTime;
        if (remaining < TimeSpan.Zero)
            remaining = TimeSpan.Zero;
        if (TryPrepareCountdown(requireCompletion: !_activeIsManual || _activeEnvironment != null, duration: remaining))
            return;

        var hasEnvironmentWinner = _activeEnvironment != null;
        CancelPendingWork();
        if (hasEnvironmentWinner)
            AnnounceSelectedTheme();
    }

    private void OnRoundStarting(RoundStartingEvent args)
    {
        CancelPendingWork();
    }

    private void OnRunLevelChanged(GameRunLevelChangedEvent args)
    {
        if (args.New == GameRunLevel.PostRound || args.New != GameRunLevel.PreRoundLobby
            && (!_activeIsManual && _activeVote != null || _pendingResult is { IsManualAdminVote: false }
                || _waitingForPlayersToStartVote || _pendingStartOnNextTick))
            CancelPendingWork();
    }

    private void CancelPendingWork()
    {
        _voteGeneration++;
        _timerCancel?.Cancel();
        _timerCancel?.Dispose();
        _timerCancel = null;
        _activeVote?.Cancel();
        _activeVote = null;
        _activeEnvironment = null;
        _activeThemeRevision = 0;
        _activeVoteEndTime = TimeSpan.Zero;
        _recheckCountdownOnResume = false;
        _pendingResult = null;
        _waitingForPlayersToStartVote = false;
        _pendingStartOnNextTick = false;
    }
}
