using System.Linq;
using Content.Server._Arcane.GameTicking;
using Content.Shared.GameTicking;
using Content.Shared.GameTicking.Components;
using Content.Shared.GameTicking.Prototypes;
using Robust.Shared.Enums;

namespace Content.Server.GameTicking;

public sealed partial class ServerGameTicker
{
    private const string CalmPreset = "TheGhost";
    private const string SecretPlusLowPreset = "SecretPlusLow";
    private const string SecretPlusMidPreset = "SecretPlusMid";
    private const string SecretPlusHighPreset = "SecretPlusHigh";
    private const int HighCalmRoundsRequired = 2;

    private int _consecutiveCalmRounds;

    public static bool IsSecretPlusHigh(GamePresetPrototype? preset)
    {
        return preset?.ID == SecretPlusHighPreset;
    }

    private static bool IsPopulationRestrictedSecretPlusPreset(GamePresetPrototype? preset)
    {
        return preset?.ID is SecretPlusMidPreset or SecretPlusHighPreset;
    }

    internal bool CanForceSecretPlusOnPreloadedMap(GamePresetPrototype? preset)
    {
        if (preset?.SecretTarget is { } target && ProtoMan.TryIndex(target, out var actual))
            preset = actual;

        return CanUsePreloadedMapForSecretPlus(preset, CurrentPreset);
    }

    private static bool CanUsePreloadedMapForSecretPlus(GamePresetPrototype? preset, GamePresetPrototype? loadedFor)
    {
        return !IsPopulationRestrictedSecretPlusPreset(preset) || loadedFor?.MapPool == null || loadedFor == preset;
    }

    public bool CanStartSecretPlusPreset(GamePresetPrototype? preset, int connectedPlayers)
    {
        if (!IsPopulationRestrictedSecretPlusPreset(preset))
            return true;

        return connectedPlayers >= (preset!.MinPlayers ?? 0) &&
            (!IsSecretPlusHigh(preset) || _consecutiveCalmRounds >= HighCalmRoundsRequired);
    }

    /// <summary>
    /// Counts participants admitted to the game, excluding waiting connections.
    /// </summary>
    public int GetSecretPlusAdmittedPlayerCount()
    {
        return _playerManager.Sessions.Count(session => session.Status == SessionStatus.InGame);
    }

    /// <summary>
    /// Counts ready players in full and unready admitted players at half weight.
    /// </summary>
    public int GetSecretPlusEffectiveReadyPlayerCount()
    {
        var ready = 0;
        var unready = 0;
        foreach (var (id, status) in _playerGameStatuses)
        {
            // Lobby statuses survive disconnects so a returning player can resume.
            if (!_playerManager.TryGetSessionById(id, out var session) || session.Status != SessionStatus.InGame)
                continue;

            if (LobbyEnabled && status == PlayerGameStatus.NotReadyToPlay)
                unready++;
            else
                ready++;
        }

        return ready + unready / 2;
    }

    // Use completed rounds: failed starts and direct lobby restarts do not count.
    private void OnSecretPlusPresetRunLevelChanged(GameRunLevelChangedEvent ev)
    {
        if (ev.Old != GameRunLevel.InRound || ev.New != GameRunLevel.PostRound)
            return;

        _consecutiveCalmRounds = CurrentPreset?.ID == CalmPreset
            ? Math.Min(_consecutiveCalmRounds + 1, HighCalmRoundsRequired)
            : 0;
    }

    private static string[] GetSecretPlusPopulationFallbacks(GamePresetPrototype? failedPreset)
    {
        return IsSecretPlusHigh(failedPreset)
            ? [SecretPlusMidPreset, SecretPlusLowPreset, CalmPreset]
            : [SecretPlusLowPreset, CalmPreset];
    }

    protected override bool CanActivateGameRule(Entity<GameRuleComponent> rule)
    {
        if (!TryComp<SecretPlusRulePopulationComponent>(rule, out var requirement))
            return true;

        var players = requirement.UseEffectiveReadiness ? GetSecretPlusEffectiveReadyPlayerCount() : GetSecretPlusAdmittedPlayerCount();
        if (players >= requirement.MinimumPlayers)
            return true;

        EndGameRule(rule.AsNullable());
        return false;
    }
}
