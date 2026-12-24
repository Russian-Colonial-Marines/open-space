using System.Linq;
using Content.Arcane.Server.GameTicking;
using Content.Server.Chat.Managers;
using Content.Server.GameTicking;
using Content.Shared.GameTicking.Prototypes;
using Content.Server.Voting.Managers;
using Content.Arcane.Common.CCVar;
using Content.Shared.GameTicking;
using Content.Shared.Random.Helpers;
using Content.Shared.Voting;
using Robust.Server.Player;
using Robust.Shared.Configuration;
using Robust.Shared.Prototypes;
using Robust.Shared.Random;
using Robust.Shared.Timing;

namespace Content.Arcane.Server.AutoVoting;

public sealed partial class AutoVotingSystem : EntitySystem
{
    private const float SecretPlusHighAutomaticWeight = 0.1f;

    [Dependency] private IVoteManager _voteManager = default!;
    [Dependency] private IConfigurationManager _cfg = default!;
    [Dependency] private ServerGameTicker _ticker = default!;
    [Dependency] private IPrototypeManager _prototypes = default!;
    [Dependency] private IPlayerManager _players = default!;
    [Dependency] private IRobustRandom _random = default!;
    [Dependency] private IChatManager _chat = default!;
    [Dependency] private IGameTiming _timing = default!;

    private bool _enabled;
    private bool _useHistory;
    private readonly GamePresetHistory _history = new();
    private int _restartGeneration;

    public override void Initialize()
    {
        base.Initialize();

        Subs.CVar(_cfg, ArcaneCVars.AutoVotingEnabled, SetAutoVotingEnabled, true);
        Subs.CVar(_cfg, ArcaneCVars.AutoVotingPresetHistory, value =>
        {
            _useHistory = value;
            if (!value)
                _history.Clear();
        }, true);
        Subs.CVar(_cfg, ArcaneCVars.GamePresetHistorySize, size => _history.Capacity = size, true);

        SubscribeLocalEvent<RoundRestartCleanupEvent>(OnRoundRestart);
        SubscribeLocalEvent<GameRunLevelChangedEvent>(OnRoundStarted);
    }

    private void SetAutoVotingEnabled(bool value)
    {
        _enabled = value;
    }

    private void OnRoundStarted(GameRunLevelChangedEvent ev)
    {
        if (_useHistory && ev.Old != GameRunLevel.InRound && ev.New == GameRunLevel.InRound &&
            _ticker.CurrentPreset is { } preset)
            _history.Record(preset.ID);
    }

    private void OnRoundRestart(RoundRestartCleanupEvent args)
    {
        var generation = ++_restartGeneration;
        if (!_enabled || !_ticker.LobbyEnabled || _ticker.DummyTicker)
            return;

        Timer.Spawn(TimeSpan.FromSeconds(25), () =>
        {
            if (!_enabled || generation != _restartGeneration || _ticker.RunLevel != GameRunLevel.PreRoundLobby
                || _ticker.LobbyRoundStartTime is not { } startTime
                || startTime - _ticker.RoundPreloadTime <= _timing.CurTime)
                return;

            TrySelectGamePreset();
            if (_ticker.CanUpdateMap())
                _voteManager.CreateStandardVote(null, StandardVoteType.Map);
        });
    }

    private bool TrySelectGamePreset()
    {
        // Preserve the finite preset selected before the delayed automatic roll.
        if (!_ticker.CanUpdateMap() || _ticker.ResetCountdown is not null)
            return false;

        var weights = new Dictionary<GamePresetPrototype, float>();
        var players = _players.PlayerCount;
        foreach (var preset in _prototypes.EnumeratePrototypes<GamePresetPrototype>())
        {
            var isSecretPlusHigh = ServerGameTicker.IsSecretPlusHigh(preset);
            if ((!preset.ShowInVote && !isSecretPlusHigh) ||
                players < (preset.MinPlayers ?? int.MinValue) ||
                players > (preset.MaxPlayers ?? int.MaxValue) ||
                !_ticker.CanStartSecretPlusPreset(preset, players))
                continue;

            var weight = _history.GetWeight(preset.ID, preset.RepeatWeightMultiplier, preset.PreviousRoundWeightMultiplier);
            weights.Add(preset, isSecretPlusHigh ? weight * SecretPlusHighAutomaticWeight : weight);
        }

        if (weights.Count == 0)
            return false;

        var selected = _random.Pick(weights);
        _ticker.SetGamePreset(selected);

        _chat.DispatchServerAnnouncement(Loc.GetString("game-preset-random-selected",
            ("preset", Loc.GetString(selected.ModeTitle))));

        var totalWeight = weights.Values.Sum();
        var chances = weights.Select(entry => Loc.GetString("game-preset-random-chance",
            ("preset", Loc.GetString(entry.Key.ModeTitle)),
            ("chance", entry.Value / totalWeight * 100f)));

        _chat.DispatchServerAnnouncement(Loc.GetString("game-preset-random-chances",
            ("chances", string.Join("\n", chances))));

        return true;
    }
}
