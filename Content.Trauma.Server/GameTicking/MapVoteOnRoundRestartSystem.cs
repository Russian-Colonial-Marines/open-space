// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.Server.Voting.Managers;
using Content.Shared.CCVar;
using Content.Shared.GameTicking;
using Content.Shared.Voting;
using Content.Trauma.Common.CCVar;
using Robust.Shared.Configuration;
using Robust.Shared.Timing;
using Content.Server.GameTicking; // Arcane

namespace Content.Trauma.Server.GameTicking;

/// <summary>
/// Starts a map vote at the end of every round, if enabled in the configs
/// </summary>
public sealed partial class MapVoteOnRoundRestartSystem : EntitySystem
{
    [Dependency] private IConfigurationManager _cfg = default!;
    [Dependency] private IVoteManager _vote = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private ServerGameTicker _ticker = default!; // Arcane

    private bool _voteEnabled;
    private bool _lobbyEnabled;
    private TimeSpan _delayOnRestart;
    private TimeSpan? _voteDelay;

    public override void Initialize()
    {
        base.Initialize();

        Subs.CVar(_cfg, TraumaCVars.AutomaticMapVote, value => _voteEnabled = value, true);
        Subs.CVar(_cfg, TraumaCVars.AutoMapVoteDelay, value => _delayOnRestart = value, true);
        Subs.CVar(_cfg, CCVars.GameLobbyEnabled, value => _lobbyEnabled = value, true);
    }

    [SubscribeLocalEvent]
    private void OnRunLevelChanged(GameRunLevelChangedEvent args)
    {
        _voteDelay = null; // Arcane
        if (!_voteEnabled ||
            !_lobbyEnabled ||
            args.New != GameRunLevel.PreRoundLobby)
            return;

        // if map votes are enabled you probably didn't intend to force a map permanently
        _cfg.SetCVar(CCVars.GameMap, string.Empty);

        // If the server has just started, delay the vote.
        if (_timing.CurTime < TimeSpan.FromMinutes(2))
        {
            _voteDelay = _timing.CurTime + _delayOnRestart;
            return;
        }
        _voteDelay = _timing.CurTime; // Arcane-Edit: immediate vote > defer until RestartRound has completed
    }

    public override void Update (float frameTime)
    {
        if (_voteDelay is not { } delay || _timing.CurTime < delay) return;

        // Arcane-Start
        if (!_voteEnabled || !_lobbyEnabled || _ticker.RunLevel != GameRunLevel.PreRoundLobby)
        {
            _voteDelay = null;
            return;
        }

        if (_ticker.LobbyRoundStartTime == null)
            return;
        // Arcane-End

        // Arcane-Edit-Start
        _voteDelay = null;
        _vote.CreateStandardVote(null, StandardVoteType.Map);
        // Arcane-Edit-End
    }
}
