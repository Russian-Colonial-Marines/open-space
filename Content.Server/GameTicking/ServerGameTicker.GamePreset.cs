using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Threading.Tasks;
using Content.Server._Arcane.GameTicking;
using Content.Shared.CCVar;
using Content.Shared.GameTicking.Prototypes;
using Content.Shared.Maps;
using Robust.Shared.Player;

namespace Content.Server.GameTicking;

public sealed partial class ServerGameTicker
{
    public const float PresetFailedCooldownIncrease = 30f;

    /// <summary>
    /// The selected preset that will be used at the start of the next round.
    /// </summary>
    public GamePresetPrototype? Preset { get; private set; }

    /// <summary>
    /// The preset that's currently active.
    /// </summary>
    public GamePresetPrototype? CurrentPreset { get; private set; }

    // Arcane-Start
    private GamePresetPrototype? _activePublicPreset;
    private GamePresetPrototype? _pendingPublicPreset;

    /// <summary>
    /// The preset shown to players. Once the round starts, selecting the next preset does not change it.
    /// </summary>
    public GamePresetPrototype? PublicPreset => _activePublicPreset ?? _pendingPublicPreset;
    // Arcane-End

    /// <summary>
    /// Countdown to the preset being reset to the server default.
    /// </summary>
    public int? ResetCountdown;

    private bool StartPreset(ICommonSession[] origReadyPlayers, bool force, bool populationRejected) // Arcane-Edit: Pass the pre-activation population result.
    {
        Log.Info($"Attempting to start preset '{CurrentPreset?.ID}'");
        var startAttempt = new RoundStartAttemptEvent(origReadyPlayers, force);
        // Arcane-Edit-Start: Ineligible presets never run start-attempt handlers.
        if (!populationRejected)
        {
            RaiseLocalEvent(startAttempt);
            if (!startAttempt.Cancelled)
                return true;
        }
        // Arcane-Edit-End

        var shownPreset = PublicPreset; // Arcane
        var presetTitle = shownPreset != null ? Loc.GetString(shownPreset.ModeTitle) : string.Empty; // Arcane-Edit: Use the public preset title

        void FailedPresetRestart()
        {
            SendServerMessage(Loc.GetString("game-ticker-start-round-cannot-start-game-mode-restart",
                ("failedGameMode", presetTitle)));
            RestartRound();
            DelayStart(TimeSpan.FromSeconds(PresetFailedCooldownIncrease));
        }

        if (populationRejected || Cfg.GetCVar(CCVars.GameLobbyFallbackEnabled)) // Arcane-Edit: Try lighter Secret+ presets after a population rejection.
        {
            // Arcane-Edit-Start
            var loadedFor = CurrentPreset;
            var fallbackPresets = populationRejected
                ? GetSecretPlusPopulationFallbacks(loadedFor)
                : Cfg.GetCVar(CCVars.GameLobbyFallbackPreset).Split(",");
            // Arcane-Edit-End
            var startFailed = true;

            Log.Info($"Fallback - Failed to start round, attempting to start fallback presets.");
            foreach (var preset in fallbackPresets)
            {
                Log.Info($"Fallback - Clearing up gamerules");
                ClearGameRules();
                Log.Info($"Fallback - Attempting to start '{preset}'");
                // Arcane-Edit-Start: Ignore invalid fallbacks instead of attempting the previous preset again.
                if (FindGamePreset(preset) is not { } fallback)
                    continue;

                // A population fallback applies to the preloaded round, not a future admin selection.
                var roundOverride = populationRejected ? fallback : null;
                if (roundOverride == null)
                    SetGamePreset(fallback, resetDelay: 1);

                var actual = roundOverride ?? Preset;
                if (!CanUsePreloadedMapForSecretPlus(actual, loadedFor) ||
                    (!force && !CanStartSecretPlusPreset(actual, _playerManager.PlayerCount)))
                    continue;

                AddGamePresetRules(roundOverride);
                // Arcane-Edit-End
                StartGamePresetRules();

                startAttempt.Uncancel();
                RaiseLocalEvent(startAttempt);

                if (!startAttempt.Cancelled)
                {
                    _chatManager.SendAdminAnnouncement(
                        Loc.GetString("game-ticker-start-round-cannot-start-game-mode-fallback",
                            ("failedGameMode", presetTitle),
                            ("fallbackMode", preset))); // Trauma - no loc string it's a protoid
                    RefreshLateJoinAllowed();
                    startFailed = false;
                    break;
                }
                Log.Info($"Fallback - '{preset}' failed to start.");
            }

            if (startFailed)
            {
                FailedPresetRestart();
                return false;
            }
        }

        else
        {
            Log.Info($"Fallback - Failed to start preset but fallbacks are disabled. Returning to Lobby.");
            FailedPresetRestart();
            return false;
        }

        return true;
    }

    private void InitializeGamePreset()
    {
        SetGamePreset(LobbyEnabled ? Cfg.GetCVar(CCVars.GameLobbyDefaultPreset) : "sandbox");
    }

    public void SetGamePreset(GamePresetPrototype? preset, bool force = false, GamePresetPrototype? decoy = null, int? resetDelay = null)
    {
        // Do nothing if this game ticker is a dummy!
        if (DummyTicker)
            return;

        // Arcane-Start: Reuse the real preset's rules, maps, and player requirements.
        if (preset?.SecretTarget is { } targetId)
        {
            if (!ProtoMan.TryIndex(targetId, out var target) || target.SecretTarget != null)
            {
                Log.Error($"Invalid real preset {targetId} for hidden preset {preset.ID}.");
                return;
            }

            decoy ??= preset;
            preset = target;
        }
        // Arcane-End

        // Arcane-Start
        if (force && !CanForceSecretPlusOnPreloadedMap(preset))
            return;
        // Arcane-End

        if (resetDelay is not null)
        {
            ResetCountdown = resetDelay.Value;
            // Reset counter is checked and changed at the end of each round
            // So if the game is in the lobby, the first requested round will happen before the check, and we need one less check
            if (CurrentPreset is null)
                ResetCountdown = resetDelay.Value - 1;
        }
        else
        {
            ResetCountdown = null;
        }

        Preset = preset;
        _pendingPublicPreset = decoy ?? preset; // Arcane: Publish a single preset reference to the status thread
        ValidateMap();
        UpdateInfoText();

        if (force)
        {
            // Arcane-Start: Force the requested Secret+ preset even if a compatible map already preloaded another preset.
            if (IsPopulationRestrictedSecretPlusPreset(Preset) && CurrentPreset is { MapPool: null } &&
                CurrentPreset != Preset)
            {
                ClearGameRules();
                AddGamePresetRules();
            }
            // Arcane-End

            StartRound(true);
        }
    }

    public void SetGamePreset(string preset, bool force = false, int? resetDelay = null)
    {
        var proto = FindGamePreset(preset);
        if (proto != null)
            SetGamePreset(proto, force, null, resetDelay);
    }

    public GamePresetPrototype? FindGamePreset(string preset)
    {
        if (ProtoMan.TryIndex(preset, out GamePresetPrototype? presetProto))
            return presetProto;

        foreach (var proto in ProtoMan.EnumeratePrototypes<GamePresetPrototype>())
        {
            foreach (var alias in proto.Alias)
            {
                if (preset.Equals(alias, StringComparison.InvariantCultureIgnoreCase))
                    return proto;
            }
        }

        return null;
    }

    public bool TryFindGamePreset(string preset, [NotNullWhen(true)] out GamePresetPrototype? prototype)
    {
        prototype = FindGamePreset(preset);

        return prototype != null;
    }

    public bool IsMapEligible(GameMapPrototype map)
    {
        if (Preset == null)
            return true;

        if (Preset.MapPool == null || !ProtoMan.TryIndex<GameMapPoolPrototype>(Preset.MapPool, out var pool))
            return true;

        return pool.Maps.Contains(map.ID);
    }

    private void ValidateMap()
    {
        if (Preset == null || _gameMapManager.GetSelectedMap() is not { } map)
            return;

        if (Preset.MapPool == null ||
            !ProtoMan.TryIndex<GameMapPoolPrototype>(Preset.MapPool, out var pool))
            return;

        if (pool.Maps.Contains(map.ID))
            return;

        _gameMapManager.SelectMapRandom();
    }

    private bool AddGamePresetRules(GamePresetPrototype? roundOverride = null) // Arcane-Edit
    {
        // Arcane-Edit-Start: Preserve the configured preset, disguise and countdown for future rounds.
        var actual = roundOverride ?? Preset;
        if (DummyTicker || actual == null)
            return false;

        _activePublicPreset = roundOverride ?? _pendingPublicPreset;
        CurrentPreset = actual;
        // Arcane-Edit-End
        foreach (var rule in actual.Rules) // Arcane-Edit
        {
            AddGameRule(rule);
        }

        return true;
    }

    private void TryResetPreset()
    {
        if (ResetCountdown is null || ResetCountdown-- > 0)
            return;

        InitializeGamePreset();
        ResetCountdown = null;
    }

    public void StartGamePresetRules()
    {
        // May be touched by the preset during init.
        // Arcane: the Secret+ scheduler starts its own preloaded children once, including delayed rules.
        var rules = GetAddedGameRules().Where(uid =>
            !TryComp<SecretPlusRulePopulationComponent>(uid, out var population) || !population.PendingRoundstart).ToList();
        foreach (var rule in rules)
        {
            StartGameRule(rule);
        }
    }

    private void IncrementRoundNumber()
    {
        var playerIds = _playerGameStatuses.Keys.Select(player => player.UserId).ToArray();

        // TODO FIXME AAAAAAAAAAAAAAAAAAAH THIS IS BROKEN
        // Task.Run as a terrible dirty workaround to avoid synchronization context deadlock from .Result here.
        // This whole setup logic should be made asynchronous so we can properly wait on the DB AAAAAAAAAAAAAH
        var task = Task.Run(async () =>
        {
            var server = await _dbEntryManager.ServerEntity;
            return await _db.AddNewRound(server, playerIds);
        });

        _taskManager.BlockWaitOnTask(task);
        RoundId = task.GetAwaiter().GetResult();
    }
}
