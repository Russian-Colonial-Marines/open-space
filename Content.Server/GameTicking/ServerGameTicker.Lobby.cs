// <Trauma>
using Content.Trauma.Common.GameTicking;
// </Trauma>
using System.Linq;
using Content.Shared.GameTicking;
using Robust.Shared.Network;
using Robust.Shared.Player;
using System.Text;
using Content.Shared.Station.Components;

// Arcane-Start
using Content.Server._Arcane.GameTicking.Events;
using Robust.Shared.Enums;
// Arcane-End

namespace Content.Server.GameTicking;

public sealed partial class ServerGameTicker
{
    [ViewVariables]
    private readonly Dictionary<NetUserId, PlayerGameStatus> _playerGameStatuses = new();

    [ViewVariables]
    private TimeSpan _roundStartTime;

    public TimeSpan? LobbyRoundStartTime => _roundStartTime == TimeSpan.Zero || _roundStartCountdownHasNotStartedYetDueToNoPlayers ? null : _roundStartTime; // Arcane

    /// <summary>
    /// How long before RoundStartTime do we load maps.
    /// </summary>
    [ViewVariables]
    public TimeSpan RoundPreloadTime { get; } = TimeSpan.FromSeconds(20); // Trauma - was 15, lavaland planet shitcode

    [ViewVariables]
    private TimeSpan _pauseTime;

    [ViewVariables]
    public new bool Paused { get; set; }

    [ViewVariables]
    private bool _roundStartCountdownHasNotStartedYetDueToNoPlayers;

    /// <summary>
    /// The game status of a players user Id. May contain disconnected players
    /// </summary>
    public IReadOnlyDictionary<NetUserId, PlayerGameStatus> PlayerGameStatuses => _playerGameStatuses;

    public void UpdateInfoText()
    {
        RaiseNetworkEvent(GetInfoMsg(), Filter.Empty().AddPlayers(_playerManager.NetworkedSessions));
        RaiseNetworkEvent(GetInGameInfoEvent(), Filter.Empty().AddPlayers(_playerManager.NetworkedSessions)); // Arcane-Edit: new TickerInGameInfoEvent(GetInfoText(true)) > GetInGameInfoEvent()
    }

    // TODO: You can move this to shared.
    // TODO: You *should* move this to shared >:)
    // TODO: If you are reading this, move this to shared!
    private string GetInfoText(
        bool isInGameInfo = false) // Trauma
    {
        // Arcane-Edit-Start: share unresolved status data with the separated HUD.
        var info = GetInfoData();
        if (info == null)
            return string.Empty;

        var gmTitle = Loc.GetString(info.GameModeTitle);
        var desc = Loc.GetString(info.GameModeDescription);
        var mapName = info.MapName ?? Loc.GetString("game-ticker-no-map-selected");
        // Arcane-Edit-End
        // <Trauma> override info text for separated hud
        var infoText = RunLevel == GameRunLevel.PreRoundLobby
            ? "game-ticker-get-info-preround-text"
            : "game-ticker-get-info-text";
        if (isInGameInfo)
            infoText = "game-ticker-get-ingame-info-text";
        // </Tauma>
        // Arcane-Edit-Start: format from the shared unresolved status data.
        return Loc.GetString(
            infoText, // Trauma - use var from above
            ("roundId", info.RoundId),
            ("playerCount", info.PlayerCount),
            ("readyCount", info.ReadyCount),
            ("mapName", mapName),
            ("gmTitle", gmTitle),
            ("desc", desc));
        // Arcane-Edit-End
    }

    // Arcane-Start
    private TickerInGameInfoEvent GetInGameInfoEvent()
    {
        var info = GetInfoData();
        return info == null
            ? new TickerInGameInfoEvent(0, 0, null, null, null)
            : new TickerInGameInfoEvent(
                info.RoundId,
                info.PlayerCount,
                info.MapName,
                info.GameModeTitle,
                info.GameModeDescription);
    }

    private GameInfoData? GetInfoData()
    {
        var preset = CurrentPreset ?? Preset;
        if (preset == null)
            return null;

        var stationNames = new StringBuilder();
        var query = EntityQueryEnumerator<StationJobsComponent, StationSpawningComponent, MetaDataComponent>();
        var foundOne = false;

        while (query.MoveNext(out _, out _, out var meta))
        {
            foundOne = true;
            if (stationNames.Length > 0)
                stationNames.Append('\n');

            stationNames.Append(meta.EntityName);
        }

        if (!foundOne)
            stationNames.Append(_gameMapManager.GetSelectedMap()?.MapName);

        var gameModeTitle = Decoy == null ? preset.ModeTitle : Decoy.ModeTitle;
        var gameModeDescription = Decoy == null ? preset.Description : Decoy.Description;
        var readyCount = _playerGameStatuses.Values.Count(x => x == PlayerGameStatus.ReadyToPlay);

        return new GameInfoData(
            RoundId,
            GetAdmittedPlayerCount(), // Arcane-Edit: connections > admitted players
            readyCount,
            stationNames.Length == 0 ? null : stationNames.ToString(),
            gameModeTitle,
            gameModeDescription);
    }

    private sealed record GameInfoData(
        int RoundId,
        int PlayerCount,
        int ReadyCount,
        string? MapName,
        LocId GameModeTitle,
        LocId GameModeDescription);
    // Arcane-End

    private TickerConnectionStatusEvent GetConnectionStatusMsg()
    {
        return new TickerConnectionStatusEvent(RoundStartTimeSpan);
    }

    private TickerLobbyStatusEvent GetStatusMsg(ICommonSession session)
    {
        _playerGameStatuses.TryGetValue(session.UserId, out var status);
        return new TickerLobbyStatusEvent(RunLevel != GameRunLevel.PreRoundLobby, LobbyBackground, status == PlayerGameStatus.ReadyToPlay, _roundStartTime, RoundPreloadTime, RoundStartTimeSpan, Paused);
    }

    private void SendStatusToAll()
    {
        foreach (var player in _playerManager.Sessions)
        {
            // Arcane-Start
            if (player.Status != SessionStatus.InGame)
                continue;
            // Arcane-End
            RaiseNetworkEvent(GetStatusMsg(player), player.Channel);
        }
    }

    private TickerLobbyInfoEvent GetInfoMsg()
    {
        return new(GetInfoText());
    }

    private void UpdateLateJoinStatus()
    {
        RaiseNetworkEvent(new TickerLateJoinStatusEvent(DisallowLateJoin));
    }

    public bool PauseStart(bool pause = true)
    {
        if (Paused == pause)
        {
            return false;
        }

        Paused = pause;

        if (pause)
        {
            _pauseTime = Timing.CurTime;
        }
        else if (_pauseTime != default)
        {
            _roundStartTime += Timing.CurTime - _pauseTime;
        }

        RaiseNetworkEvent(new TickerLobbyCountdownEvent(_roundStartTime, Paused));

        _chatManager.DispatchServerAnnouncement(Loc.GetString(Paused
            ? "game-ticker-pause-start"
            : "game-ticker-pause-start-resumed"));

        return true;
    }

    public bool TogglePause()
    {
        PauseStart(!Paused);
        return Paused;
    }

    public void ToggleReadyAll(bool ready)
    {
        var status = ready ? PlayerGameStatus.ReadyToPlay : PlayerGameStatus.NotReadyToPlay;
        foreach (var playerUserId in _playerGameStatuses.Keys)
        {
            if (!_playerManager.TryGetSessionById(playerUserId, out var playerSession) || playerSession.Status != SessionStatus.InGame) // Arcane-Edit: Only admitted sessions participate in round readiness.
                continue;
            _playerGameStatuses[playerUserId] = status; // Arcane-Edit: Moved after the admitted-session check.
            RaiseNetworkEvent(GetStatusMsg(playerSession), playerSession.Channel);
        }

        // Arcane-Start
        var readinessChanged = new LobbyReadinessChangedEvent();
        RaiseLocalEvent(ref readinessChanged);
        // Arcane-End
    }

    public void ToggleReady(ICommonSession player, bool ready)
    {
        // Arcane-Start
        if (player.Status != SessionStatus.InGame)
            return;
        // Arcane-End
        if (!_playerGameStatuses.ContainsKey(player.UserId))
            return;

        if (!_userDb.IsLoadComplete(player))
            return;

        if (RunLevel != GameRunLevel.PreRoundLobby)
        {
            return;
        }

        _playerGameStatuses[player.UserId] = ready ? PlayerGameStatus.ReadyToPlay : PlayerGameStatus.NotReadyToPlay;
        RaiseNetworkEvent(GetStatusMsg(player), player.Channel);
        // Arcane-Start
        var readinessChanged = new LobbyReadinessChangedEvent();
        RaiseLocalEvent(ref readinessChanged);
        // Arcane-End
        // update server info to reflect new ready count
        UpdateInfoText();
    }

    public override bool UserHasJoinedGame(NetUserId userId)
        => PlayerGameStatuses.TryGetValue(userId, out var status) && status == PlayerGameStatus.JoinedGame;
}
