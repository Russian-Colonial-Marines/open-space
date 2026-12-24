using System.Linq;
using Content.Server.Administration;
using Content.Server.Administration.Managers;
using Content.Server.Discord.WebhookMessages;
using Content.Server.GameTicking;
using Content.Server.Roles;
using Content.Server.RoundEnd;
using Content.Shared.CCVar;
using Content.Shared.Chat;
using Content.Shared.Database;
using Content.Shared.GameTicking;
using Content.Shared.GameTicking.Prototypes;
using Content.Shared.Maps;
using Content.Shared.Players;
using Content.Shared.Players.PlayTimeTracking;
using Content.Shared.Voting;
using Robust.Shared.Configuration;
using Robust.Shared.Enums;
using Robust.Shared.Player;
using Robust.Shared.Random;

namespace Content.Server.Voting.Managers
{
    public sealed partial class VoteManager
    {
        [Dependency] private IPlayerLocator _locator = default!;
        [Dependency] private ILogManager _logManager = default!;
        [Dependency] private IBanManager _bans = default!;
        [Dependency] private VoteWebhooks _voteWebhooks = default!;

        private VotingSystem? _votingSystem;
        private RoleSystem? _roleSystem;
        private ServerGameTicker? _gameTicker;

        private static readonly Dictionary<StandardVoteType, CVarDef<bool>> VoteTypesToEnableCVars = new()
        {
            {StandardVoteType.Restart, CCVars.VoteRestartEnabled},
            {StandardVoteType.Preset, CCVars.VotePresetEnabled},
            {StandardVoteType.Map, CCVars.VoteMapEnabled},
            {StandardVoteType.Votekick, CCVars.VotekickEnabled}
        };

        public void CreateStandardVote(ICommonSession? initiator, StandardVoteType voteType, string[]? args = null)
        {
            // Arcane-Start
            if (voteType == StandardVoteType.Map)
            {
                CloseUnavailableLobbyMapVote();
                if (!CanStartMapVote())
                    return;
            }
            // Arcane-End

            if (initiator != null && args == null)
                _adminLogger.Add(LogType.Vote, LogImpact.Medium, $"{initiator} initiated a {voteType.ToString()} vote");
            else if (initiator != null && args != null)
                _adminLogger.Add(LogType.Vote, LogImpact.Extreme, $"{initiator} initiated a {voteType.ToString()} vote with the arguments: {String.Join(",", args)}");
            else
                _adminLogger.Add(LogType.Vote, LogImpact.Medium, $"Initiated a {voteType.ToString()} vote");

            _gameTicker = _entityManager.EntitySysManager.GetEntitySystem<ServerGameTicker>();

            bool timeoutVote = true;

            switch (voteType)
            {
                case StandardVoteType.Restart:
                    CreateRestartVote(initiator);
                    break;
                case StandardVoteType.Preset:
                    // Arcane-Edit-Start: A rejected ballot must not consume the standard cooldown.
                    if (!CreatePresetVote(initiator))
                        return;
                    // Arcane-Edit-End
                    break;
                case StandardVoteType.Map:
                    CreateMapVote(initiator);
                    break;
                case StandardVoteType.Votekick:
                    timeoutVote = false; // Allows the timeout to be updated manually in the create method
                    CreateVotekickVote(initiator, args);
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(voteType), voteType, null);
            }
            _gameTicker.UpdateInfoText();
            if (timeoutVote)
                TimeoutStandardVote(voteType);
        }

        private void CreateRestartVote(ICommonSession? initiator)
        {

            var playerVoteMaximum = _cfg.GetCVar(CCVars.VoteRestartMaxPlayers);
            var totalPlayers = _playerManager.Sessions.Count(session => session.Status != SessionStatus.Disconnected);

            var ghostVotePercentageRequirement = _cfg.GetCVar(CCVars.VoteRestartGhostPercentage);
            var ghostVoterPercentage = CalculateEligibleVoterPercentage(VoterEligibility.Ghost);

            if (totalPlayers <= playerVoteMaximum || ghostVoterPercentage >= ghostVotePercentageRequirement)
            {
                StartVote(initiator);
            }
            else
            {
                NotifyNotEnoughGhostPlayers(ghostVotePercentageRequirement, ghostVoterPercentage);
            }
        }

        /// <summary>
        /// Gives the current percentage of players eligible to vote, rounded to nearest percentage point.
        /// </summary>
        /// <param name="eligibility">The eligibility requirement to vote.</param>
        public int CalculateEligibleVoterPercentage(VoterEligibility eligibility)
        {
            var eligibleCount = CalculateEligibleVoterNumber(eligibility);
            var totalPlayers = _playerManager.Sessions.Count(session => session.Status != SessionStatus.Disconnected);

            var eligiblePercentage = 0.0;
            if (totalPlayers > 0)
            {
                eligiblePercentage = ((double)eligibleCount / totalPlayers) * 100;
            }

            var roundedEligiblePercentage = (int)Math.Round(eligiblePercentage);

            return roundedEligiblePercentage;
        }

        /// <summary>
        /// Gives the current number of players eligible to vote.
        /// </summary>
        /// <param name="eligibility">The eligibility requirement to vote.</param>
        public int CalculateEligibleVoterNumber(VoterEligibility eligibility)
        {
            var eligibleCount = 0;

            foreach (var player in _playerManager.Sessions)
            {
                _playerManager.UpdateState(player);
                if (player.Status != SessionStatus.Disconnected && CheckVoterEligibility(player, eligibility))
                {
                    eligibleCount++;
                }
            }

            return eligibleCount;
        }

        private void StartVote(ICommonSession? initiator)
        {
            var alone = _playerManager.PlayerCount == 1 && initiator != null;
            var options = new VoteOptions
            {
                Title = Loc.GetString("ui-vote-restart-title"),
                Options =
                {
                    (Loc.GetString("ui-vote-restart-yes"), "yes"),
                    (Loc.GetString("ui-vote-restart-no"), "no"),
                    (Loc.GetString("ui-vote-restart-abstain"), "abstain")
                },
                Duration = alone
                    ? TimeSpan.FromSeconds(_cfg.GetCVar(CCVars.VoteTimerAlone))
                    : TimeSpan.FromSeconds(_cfg.GetCVar(CCVars.VoteTimerRestart)),
                InitiatorTimeout = TimeSpan.FromMinutes(5)
            };

            if (alone)
                options.InitiatorTimeout = TimeSpan.FromSeconds(10);

            WirePresetVoteInitiator(options, initiator);

            var vote = CreateVote(options);

            vote.OnFinished += (_, _) =>
            {
                var votesYes = vote.VotesPerOption["yes"];
                var votesNo = vote.VotesPerOption["no"];
                var total = votesYes + votesNo;

                var ratioRequired = _cfg.GetCVar(CCVars.VoteRestartRequiredRatio);
                if (total > 0 && votesYes / (float) total >= ratioRequired)
                {
                    // Check if an admin is online, and ignore the passed vote if the cvar is enabled
                    if (_cfg.GetCVar(CCVars.VoteRestartNotAllowedWhenAdminOnline) && _adminMgr.ActiveAdmins.Count() != 0)
                    {
                        _adminLogger.Add(LogType.Vote, LogImpact.Medium, $"Restart vote attempted to pass, but an admin was online. {votesYes}/{votesNo}");
                    }
                    else // If the cvar is disabled or there's no admins on, proceed as normal
                    {
                        _adminLogger.Add(LogType.Vote, LogImpact.Medium, $"Restart vote succeeded: {votesYes}/{votesNo}");
                        _chatManager.DispatchServerAnnouncement(Loc.GetString("ui-vote-restart-succeeded"));
                        var roundEnd = _entityManager.EntitySysManager.GetEntitySystem<RoundEndSystem>();
                        roundEnd.EndRound();
                    }
                }
                else
                {
                    _adminLogger.Add(LogType.Vote, LogImpact.Medium, $"Restart vote failed: {votesYes}/{votesNo}");
                    _chatManager.DispatchServerAnnouncement(
                        Loc.GetString("ui-vote-restart-failed", ("ratio", ratioRequired)));
                }
            };

            if (initiator != null)
            {
                // Cast yes vote if created the vote yourself.
                vote.CastVote(initiator, 0);
            }

            foreach (var player in _playerManager.Sessions)
            {
                if (player != initiator)
                {
                    // Everybody else defaults to an abstain vote to say they don't mind.
                    vote.CastVote(player, 2);
                }
            }
        }

        private void NotifyNotEnoughGhostPlayers(int ghostPercentageRequirement, int roundedGhostPercentage)
        {
            // Logic to notify that there are not enough ghost players to start a vote
            _adminLogger.Add(LogType.Vote, LogImpact.Medium, $"Restart vote failed: Current Ghost player percentage:{roundedGhostPercentage.ToString()}% does not meet {ghostPercentageRequirement.ToString()}%");
            _chatManager.DispatchServerAnnouncement(
                Loc.GetString("ui-vote-restart-fail-not-enough-ghost-players", ("ghostPlayerRequirement", ghostPercentageRequirement)));
        }

        private bool CreatePresetVote(ICommonSession? initiator) // Arcane-Edit: void > bool
        {
            // Arcane-Start
            CloseUnavailableLobbyPresetVote();
            var ticker = _entityManager.System<ServerGameTicker>();
            var duration = GetPresetVoteDuration(initiator != null);
            if (initiator != null ? !CanCallVote(initiator, StandardVoteType.Preset) : !CanStartPresetVote(duration, ticker))
                return false;

            var startedRound = ticker.RoundId;
            // Arcane-End
            var presets = GetGamePresets();
            // Arcane-Start
            if (presets.Count == 0)
                return false;
            // Arcane-End

            var alone = _playerManager.PlayerCount == 1 && initiator != null;
            var options = new VoteOptions
            {
                Title = Loc.GetString("ui-vote-gamemode-title"),
                // Arcane-Edit-Start: Use the same configured duration for admission and the ballot.
                Duration = duration
                // Arcane-Edit-End
            };
            options.DisplayVotes = false; // Arcane

            if (alone)
                options.InitiatorTimeout = TimeSpan.FromSeconds(10);

            foreach (var (k, v) in presets)
            {
                options.Options.Add((Loc.GetString(v), k));
            }

            WirePresetVoteInitiator(options, initiator);

            var vote = CreateVote(options);
            _lobbyPresetVote = (vote, startedRound); // Arcane

            vote.OnFinished += (_, args) =>
            {
                // Arcane-Edit-Start: Apply and announce only a still-eligible winner for this lobby.
                if (ticker.RoundId != startedRound || !CanApplyPresetVote(ticker))
                    return;

                var picked = (string) (args.Winner ?? _random.Pick(args.Winners));
                if (!GetGamePresets().TryGetValue(picked, out var title))
                    return;

                ticker.SetGamePreset(picked, resetDelay: 1);
                var message = args.Winner == null
                    ? Loc.GetString("ui-vote-gamemode-tie", ("picked", Loc.GetString(title)))
                    : Loc.GetString("ui-vote-gamemode-win", ("winner", Loc.GetString(title)));
                _chatManager.DispatchServerAnnouncement(message);
                _adminLogger.Add(LogType.Vote, LogImpact.Medium, $"Preset vote finished: {picked}");
                // Arcane-Edit-End
            };
            return true; // Arcane
        }

        // Arcane-Start
        private TimeSpan GetPresetVoteDuration(bool playerCalled)
        {
            var timer = playerCalled && _playerManager.PlayerCount == 1 ? CCVars.VoteTimerAlone : CCVars.VoteTimerPreset;
            return TimeSpan.FromSeconds(_cfg.GetCVar(timer));
        }

        private bool CanStartPresetVote(TimeSpan? duration = null, ServerGameTicker? ticker = null)
        {
            ticker ??= _entityManager.System<ServerGameTicker>();
            if (!CanApplyPresetVote(ticker) ||
                (_lobbyPresetVote is { } ballot && ballot.RoundId == ticker.RoundId && !ballot.Handle.Finished))
                return false;

            var voteDuration = duration ?? GetPresetVoteDuration(playerCalled: true);
            if (voteDuration <= TimeSpan.Zero || GetLobbyVoteRealTicksLeft(ticker) < voteDuration.Ticks)
                return false;

            // Finish before an existing map ballot so it can check its winner against the new preset.
            if (GetActiveLobbyMapVote(ticker) is not { } map)
                return true;

            var tick = _timing.TickPeriod.Ticks * (double) _timing.TimeScale;
            return (map.EndTime - _timing.RealTime).Ticks - tick >= voteDuration.Ticks;
        }

        private bool CanApplyPresetVote(ServerGameTicker ticker)
        {
            return _lastAppliedMapVoteRound != ticker.RoundId &&
                ticker.CanUpdateMap() && ticker.LobbyRoundStartTime != null;
        }

        private void CloseUnavailableLobbyPresetVote()
        {
            if (_lobbyPresetVote is not { } ballot)
                return;

            var ticker = _entityManager.System<ServerGameTicker>();
            if (!ballot.Handle.Finished && ballot.RoundId == ticker.RoundId && CanApplyPresetVote(ticker))
                return;

            _lobbyPresetVote = null;
            if (!ballot.Handle.Finished)
                ballot.Handle.Cancel();
        }

        private VoteReg? GetActiveLobbyMapVote(ServerGameTicker? ticker = null)
        {
            ticker ??= _entityManager.System<ServerGameTicker>();
            return _lobbyMapVote is { } map && map.RoundId == ticker.RoundId
                && _votes.TryGetValue(map.Handle.Id, out var vote) && !vote.Finished ? vote : null;
        }

        private bool CanStartMapVote(ServerGameTicker? ticker = null)
        {
            ticker ??= _entityManager.System<ServerGameTicker>();
            return _lastAppliedMapVoteRound != ticker.RoundId
                && CanApplyMapVote(ticker)
                && GetLobbyVoteRealTicksLeft(ticker) >= 1
                && (_lobbyMapVote is not { } ballot || ballot.RoundId != ticker.RoundId || ballot.Handle.Finished);
        }

        private bool CanApplyMapVote(ServerGameTicker ticker)
        {
            return ticker.CanUpdateMap() && string.IsNullOrEmpty(_cfg.GetCVar(CCVars.GameMap));
        }

        private double GetLobbyVoteRealTicksLeft(ServerGameTicker ticker)
        {
            if (!ticker.CanUpdateMap() || ticker.LobbyRoundStartTime is not { } startTime)
                return 0;

            // Leave a simulation tick before preload, then convert to the ballot's real uptime.
            var timeLeft = startTime - ticker.RoundPreloadTime - _timing.CurTime - _timing.TickPeriod;
            return timeLeft.Ticks * (double) _timing.TimeScale;
        }

        private void CloseUnavailableLobbyMapVote()
        {
            if (_lobbyMapVote is not { } ballot)
                return;

            var ticker = _entityManager.System<ServerGameTicker>();
            if (!ballot.Handle.Finished && ballot.RoundId == ticker.RoundId && CanApplyMapVote(ticker))
                return;

            _lobbyMapVote = null;
            if (!ballot.Handle.Finished)
                ballot.Handle.Cancel();
        }

        private void AnnounceMapVoteWinner(GameMapPrototype picked, bool tied)
        {
            var message = tied
                ? Loc.GetString("ui-vote-map-tie", ("picked", picked.MapName))
                : Loc.GetString("ui-vote-map-win", ("winner", picked.MapName));
            _chatManager.DispatchServerAnnouncement(message);
            _adminLogger.Add(LogType.Vote, LogImpact.Medium, $"Map vote finished: {picked.MapName}");
        }
        // Arcane-End

        private void CreateMapVote(ICommonSession? initiator)
        {
            // Arcane-Start
            var ticker = _entityManager.System<ServerGameTicker>();
            if (!CanStartMapVote(ticker))
                return;

            var startedRound = ticker.RoundId;
            // Arcane-End

            var alone = _playerManager.PlayerCount == 1 && initiator != null;
            var options = new VoteOptions
            {
                Title = Loc.GetString("ui-vote-map-title"),
                Duration = alone
                    ? TimeSpan.FromSeconds(_cfg.GetCVar(CCVars.VoteTimerAlone))
                    : TimeSpan.FromSeconds(_cfg.GetCVar(CCVars.VoteTimerMap))
            };
            options.DisplayVotes = false; // Arcane

            if (alone)
                options.InitiatorTimeout = TimeSpan.FromSeconds(10);

            // Arcane-Edit-Start
            var realTicksLeft = GetLobbyVoteRealTicksLeft(ticker);
            if (realTicksLeft < options.Duration.Ticks)
            {
                options.InitiatorTimeout ??= options.Duration * 2;
                options.Duration = TimeSpan.FromTicks((long) realTicksLeft);
            }

            var maps = GetMapVoteCandidates(_gameMapManager.CurrentlyEligibleMaps(), ticker.PlayedMapVoteHistory);
            if (maps.Length == 0)
                return;

            if (maps.Length > byte.MaxValue)
            {
                _logManager.GetSawmill("vote").Error("Too many eligible maps for the map vote.");
                return;
            }

            var carryover = new long[maps.Length];
            for (var i = 0; i < maps.Length; i++)
            {
                var map = maps[i];
                carryover[i] = _mapVoteCarryover.GetValueOrDefault(map.ID);
                var name = carryover[i] > 0 ? $"{map.MapName} [+{carryover[i]}]" : map.MapName;
                options.Options.Add((name, map));
            }
            // Arcane-Edit-End

            WirePresetVoteInitiator(options, initiator);

            var vote = CreateVote(options);
            _lobbyMapVote = (vote, startedRound); // Arcane

            vote.OnFinished += (_, args) =>
            {
                // Arcane-Edit-Start
                if (ticker.RoundId != startedRound || _lastAppliedMapVoteRound == startedRound || !CanApplyMapVote(ticker))
                    return;

                var scores = GetMapVoteScores(maps, carryover, args.Votes);
                var max = scores.Max(entry => entry.Total);
                var winners = scores.Where(entry => entry.Total == max).Select(entry => entry.Map).ToArray();
                var tied = winners.Length > 1;
                var picked = tied ? _random.Pick(winners) : winners[0];

                // Preset changes may invalidate the ballot's original map pool.
                if (!_gameMapManager.CurrentlyEligibleMaps().Any(map => map.ID == picked.ID))
                {
                    _chatManager.DispatchServerAnnouncement(Loc.GetString("ui-vote-map-invalid", ("winner", picked.MapName)));
                    return;
                }

                _gameMapManager.SelectMap(picked.ID);
                if (_gameMapManager.GetSelectedMap()?.ID != picked.ID)
                    return;

                SaveMapVoteCarryover(scores, picked.ID, startedRound);
                ticker.UpdateInfoText();
                AnnounceMapVoteWinner(picked, tied);
                // Arcane-Edit-End
            };
        }

        private async void CreateVotekickVote(ICommonSession? initiator, string[]? args)
        {
            if (args == null || args.Length <= 1)
            {
                return;
            }

            if (_roleSystem == null)
                _roleSystem = _entityManager.SystemOrNull<RoleSystem>();
            if (_votingSystem == null)
                _votingSystem = _entityManager.SystemOrNull<VotingSystem>();

            // Check that the initiator is actually allowed to do a votekick.
            if (_votingSystem != null && !_votingSystem.CheckVotekickInitEligibility(initiator))
            {
                _logManager.GetSawmill("admin.votekick").Warning($"User {initiator} attempted a votekick, despite not being eligible to!");
                _adminLogger.Add(LogType.Vote, LogImpact.Extreme, $"Votekick attempted by {initiator}, but they are not eligible to votekick!");
                DirtyCanCallVoteAll();
                return;
            }



            var voterEligibility = _cfg.GetCVar(CCVars.VotekickVoterGhostRequirement) ? VoterEligibility.GhostMinimumPlaytime : VoterEligibility.MinimumPlaytime;
            if (_cfg.GetCVar(CCVars.VotekickIgnoreGhostReqInLobby) && _gameTicker!.RunLevel == GameRunLevel.PreRoundLobby)
                voterEligibility = VoterEligibility.MinimumPlaytime;

            var eligibleVoterNumberRequirement = _cfg.GetCVar(CCVars.VotekickEligibleNumberRequirement);
            var eligibleVoterNumber = CalculateEligibleVoterNumber(voterEligibility);

            string target = args[0];
            string reason = args[1];

            // Start by getting all relevant target data
            var located = await _locator.LookupIdByNameOrIdAsync(target);
            if (located == null)
            {
                _logManager.GetSawmill("admin.votekick")
                    .Warning($"Votekick attempted for player {target} but they couldn't be found!");
                _adminLogger.Add(LogType.Vote, LogImpact.Extreme, $"Votekick attempted by {initiator} for player string {target}, but they could not be found!");
                DirtyCanCallVoteAll();
                return;
            }
            var targetUid = located.UserId;
            var targetHWid = located.LastHWId;
            var targetIP = located.LastAddress;

            if (!_playerManager.TryGetSessionById(located.UserId, out ICommonSession? targetSession))
            {
                _logManager.GetSawmill("admin.votekick")
                    .Warning($"Votekick attempted for player {target} but their session couldn't be found!");
                _adminLogger.Add(LogType.Vote, LogImpact.Extreme, $"Votekick attempted by {initiator} for player string {target}, but they could not be found!");
                DirtyCanCallVoteAll();
                return;
            }

            string targetEntityName = located.Username; // Target's player-facing name when voting; uses the player's username as fallback if no entity name is found
            if (targetSession.AttachedEntity is { Valid: true } attached && _votingSystem != null)
                targetEntityName = _votingSystem.GetPlayerVoteListName(attached);

            var isAntagSafe = false;
            var targetMind = targetSession.GetMind();
            var playtime = _playtimeManager.GetPlayTimes(targetSession);

            // Check whether the target is an antag, and if they are, give them protection against the Raider votekick if they have the requisite hours.
            if (targetMind != null &&
                _roleSystem != null &&
                _roleSystem.MindIsAntagonist(targetMind) &&
                playtime.TryGetValue(PlayTimeTrackingShared.TrackerOverall, out TimeSpan overallTime) &&
                overallTime >= TimeSpan.FromHours(_cfg.GetCVar(CCVars.VotekickAntagRaiderProtection)))
            {
                isAntagSafe = true;
            }


            // Don't let a user votekick themselves
            if (initiator == targetSession)
            {
                _adminLogger.Add(LogType.Vote, LogImpact.Extreme, $"Votekick attempted by {initiator} for themselves? Votekick cancelled.");
                DirtyCanCallVoteAll();
                return;
            }

            // Cancels the vote if there's not enough voters; only the person initiating the vote gets a return message.
            if (eligibleVoterNumber < eligibleVoterNumberRequirement)
            {
                _adminLogger.Add(LogType.Vote, LogImpact.Extreme, $"Votekick attempted by {initiator} for player {targetSession}, but there were not enough ghost roles! {eligibleVoterNumberRequirement} required, {eligibleVoterNumber} found.");
                if (initiator != null)
                {
                    var message = Loc.GetString("ui-vote-votekick-not-enough-eligible", ("voters", eligibleVoterNumber.ToString()), ("requirement", eligibleVoterNumberRequirement.ToString()));
                    var wrappedMessage = Loc.GetString("chat-manager-server-wrap-message", ("message", message));
                    _chatManager.ChatMessageToOne(ChatChannel.Server, message, wrappedMessage, default, false, initiator.Channel);
                }
                DirtyCanCallVoteAll();
                return;
            }

            // Check for stuff like the target being an admin. These targets shouldn't show up in the UI, but it's necessary to doublecheck in case someone writes the command in console.
            if (_votingSystem != null && !_votingSystem.CheckVotekickTargetEligibility(targetSession))
            {
                _adminLogger.Add(LogType.Vote, LogImpact.Extreme, $"Votekick attempted by {initiator} for player {targetSession}, but they are not eligible to be votekicked!");
                DirtyCanCallVoteAll();
                return;
            }

            // Create the vote object

            string voteTitle = "";
            NetEntity? targetNetEntity = _entityManager.GetNetEntity(targetSession.AttachedEntity);
            var initiatorName = initiator != null ? initiator.Name : Loc.GetString("ui-vote-votekick-unknown-initiator");

            voteTitle = Loc.GetString("ui-vote-votekick-title", ("initiator", initiatorName), ("targetEntity", targetEntityName), ("reason", reason));

            var options = new VoteOptions
            {
                Title = voteTitle,
                Options =
                {
                    (Loc.GetString("ui-vote-votekick-yes"), "yes"),
                    (Loc.GetString("ui-vote-votekick-no"), "no"),
                    (Loc.GetString("ui-vote-votekick-abstain"), "abstain")
                },
                Duration = TimeSpan.FromSeconds(_cfg.GetCVar(CCVars.VotekickTimer)),
                InitiatorTimeout = TimeSpan.FromSeconds(_cfg.GetCVar(CCVars.VotekickTimeout)),
                VoterEligibility = voterEligibility,
                DisplayVotes = false,
                TargetEntity = targetNetEntity
            };

            WirePresetVoteInitiator(options, initiator);

            var vote = CreateVote(options);
            _adminLogger.Add(LogType.Vote, LogImpact.Extreme, $"Votekick for {located.Username} ({targetEntityName}) due to {reason} started, initiated by {initiator}.");

            // Create Discord webhook
            var webhookState = _voteWebhooks.CreateWebhookIfConfigured(options, _cfg.GetCVar(CCVars.DiscordVotekickWebhook), Loc.GetString("votekick-webhook-name"), options.Title + "\n" + Loc.GetString("votekick-webhook-description", ("initiator", initiatorName), ("target", targetSession)));

            // Time out the vote now that we know it will happen
            TimeoutStandardVote(StandardVoteType.Votekick, TimeSpan.FromSeconds(_cfg.GetCVar(CCVars.VotekickTimeout)));

            vote.OnFinished += (_, eventArgs) =>
            {

                var votesYes = vote.VotesPerOption["yes"];
                var votesNo = vote.VotesPerOption["no"];
                var total = votesYes + votesNo;

                // Get the voters, for logging purposes.
                List<ICommonSession> yesVoters = new();
                List<ICommonSession> noVoters = new();
                foreach (var (voter, castVote) in vote.CastVotes)
                {
                    if (castVote == 0)
                    {
                        yesVoters.Add(voter);
                    }
                    if (castVote == 1)
                    {
                        noVoters.Add(voter);
                    }
                }
                var yesVotersString = string.Join(", ", yesVoters);
                var noVotersString = string.Join(", ", noVoters);

                var ratioRequired = _cfg.GetCVar(CCVars.VotekickRequiredRatio);
                if (total > 0 && votesYes / (float)total >= ratioRequired)
                {
                    // Some conditions that cancel the vote want to let the vote run its course first and then cancel it
                    // so we check for that here

                    // Check if an admin is online, and ignore the vote if the cvar is enabled
                    if (_cfg.GetCVar(CCVars.VotekickNotAllowedWhenAdminOnline) && _adminMgr.ActiveAdmins.Count() != 0)
                    {
                        _adminLogger.Add(LogType.Vote, LogImpact.Extreme, $"Votekick for {located.Username} attempted to pass, but an admin was online. Yes: {votesYes} / No: {votesNo}. Yes: {yesVotersString} / No: {noVotersString}");
                        AnnounceCancelledVotekickForVoters(targetEntityName);
                        _voteWebhooks.UpdateCancelledWebhookIfConfigured(webhookState, Loc.GetString("votekick-webhook-cancelled-admin-online"));
                        return;
                    }
                    // Check if the target is an antag and the vote reason is raiding (this is to prevent false positives)
                    else if (isAntagSafe && reason == VotekickReasonType.Raiding.ToString())
                    {
                        _adminLogger.Add(LogType.Vote, LogImpact.Extreme, $"Votekick for {located.Username} due to {reason} finished, created by {initiator}, but was cancelled due to the target being an antagonist.");
                        AnnounceCancelledVotekickForVoters(targetEntityName);
                        _voteWebhooks.UpdateCancelledWebhookIfConfigured(webhookState, Loc.GetString("votekick-webhook-cancelled-antag-target"));
                        return;
                    }
                    // Check if the target is an admin/de-admined admin
                    else if (targetSession.AttachedEntity != null && _adminMgr.IsAdmin(targetSession.AttachedEntity.Value, true))
                    {
                        _adminLogger.Add(LogType.Vote, LogImpact.Extreme, $"Votekick for {located.Username} due to {reason} finished, created by {initiator}, but was cancelled due to the target being a de-admined admin.");
                        AnnounceCancelledVotekickForVoters(targetEntityName);
                        _voteWebhooks.UpdateCancelledWebhookIfConfigured(webhookState, Loc.GetString("votekick-webhook-cancelled-admin-target"));
                        return;
                    }
                    else
                    {
                        _adminLogger.Add(LogType.Vote, LogImpact.Extreme, $"Votekick for {located.Username} succeeded:  Yes: {votesYes} / No: {votesNo}. Yes: {yesVotersString} / No: {noVotersString}");
                        _chatManager.DispatchServerAnnouncement(Loc.GetString("ui-vote-votekick-success", ("target", targetEntityName), ("reason", reason)));

                        if (!Enum.TryParse(_cfg.GetCVar(CCVars.VotekickBanDefaultSeverity), out NoteSeverity severity))
                        {
                            _logManager.GetSawmill("admin.votekick")
                                .Warning("Votekick ban severity could not be parsed from config! Defaulting to high.");
                            severity = NoteSeverity.High;
                        }

                        // Discord webhook, success
                        _voteWebhooks.UpdateWebhookIfConfigured(webhookState, eventArgs);

                        uint minutes = (uint)_cfg.GetCVar(CCVars.VotekickBanDuration);

                        var banInfo = new CreateServerBanInfo(Loc.GetString("votekick-ban-reason", ("reason", reason)));
                        banInfo.AddUser(targetUid, target);
                        banInfo.AddHWId(targetHWid);
                        banInfo.AddAddress(targetIP);
                        banInfo.WithSeverity(severity);
                        if (minutes > 0)
                            banInfo.WithMinutes(minutes);

                        _bans.CreateServerBan(banInfo);
                    }
                }
                else
                {

                    // Discord webhook, failure
                    _voteWebhooks.UpdateWebhookIfConfigured(webhookState, eventArgs);

                    _adminLogger.Add(LogType.Vote, LogImpact.Extreme, $"Votekick failed: Yes: {votesYes} / No: {votesNo}. Yes: {yesVotersString} / No: {noVotersString}");
                    _chatManager.DispatchServerAnnouncement(Loc.GetString("ui-vote-votekick-failure", ("target", targetEntityName), ("reason", reason)));
                }
            };

            if (initiator != null)
            {
                // Cast yes vote if created the vote yourself.
                vote.CastVote(initiator, 0);
            }
        }

        private void AnnounceCancelledVotekickForVoters(string target)
        {
            foreach (var player in _playerManager.Sessions)
            {
                if (CheckVoterEligibility(player, VoterEligibility.GhostMinimumPlaytime))
                {
                    var message = Loc.GetString("ui-vote-votekick-server-cancelled", ("target", target));
                    var wrappedMessage = Loc.GetString("chat-manager-server-wrap-message", ("message", message));
                    _chatManager.ChatMessageToOne(ChatChannel.Server, message, wrappedMessage, default, false, player.Channel);
                }
            }
        }

        private void TimeoutStandardVote(StandardVoteType type, TimeSpan? timeoutOverride = null)
        {
            var timeout = timeoutOverride ?? TimeSpan.FromSeconds(_cfg.GetCVar(CCVars.VoteSameTypeTimeout));
            _standardVoteTimeout[type] = _timing.RealTime + timeout;
            DirtyCanCallVoteAll();
        }

        private Dictionary<string, string> GetGamePresets()
        {
            var presets = new Dictionary<string, string>();

            foreach (var preset in _prototypeManager.EnumeratePrototypes<GamePresetPrototype>())
            {
                if(!preset.ShowInVote)
                    continue;

                if(_playerManager.PlayerCount < (preset.MinPlayers ?? int.MinValue))
                    continue;

                if(_playerManager.PlayerCount > (preset.MaxPlayers ?? int.MaxValue))
                    continue;

                presets[preset.ID] = preset.ModeTitle;
            }
            return presets;
        }
    }
}
