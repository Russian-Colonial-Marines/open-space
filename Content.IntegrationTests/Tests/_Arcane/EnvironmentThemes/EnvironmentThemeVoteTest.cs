#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using Content.Arcane.Common.CCVar;
using Content.Arcane.Server.EnvironmentThemes;
using Content.Arcane.Shared.EnvironmentThemes;
using Content.Goobstation.Common.CCVar;
using Content.IntegrationTests.Fixtures;
using Content.Server.GameTicking;
using Content.Server.Maps;
using Content.Server.Voting;
using Content.Server.Voting.Managers;
using Content.Shared.CCVar;
using Content.Shared.GameTicking;
using Content.Shared.GameTicking.Prototypes;
using Content.Shared.Maps;
using Content.Shared.Voting;
using Moq;
using NUnit.Framework.Interfaces;
using Robust.Client;
using Robust.Server.Player;
using Robust.Shared;
using Robust.Shared.Configuration;
using Robust.Shared.Console;
using Robust.Shared.Enums;
using Robust.Shared.IoC;
using Robust.Shared.Localization;
using Robust.Shared.Map;
using Robust.Shared.Network;
using Robust.Shared.Player;
using Robust.Shared.Prototypes;
using Robust.Shared.Random;
using Robust.Shared.Timing;

namespace Content.IntegrationTests.Tests._Arcane.EnvironmentThemes;

public sealed class EnvironmentThemeVoteTest : GameTest
{
    public override PoolSettings PoolSettings => new() { InLobby = true, Dirty = true };

    private TimeSpan _voteTime;
    private IVoteManager _manager = default!;
    private EnvironmentThemeVoteSystem _votes = default!;
    private EnvironmentThemeCoordinatorSystem _coordinator = default!;
    private ServerGameTicker _ticker = default!;

    public override async Task DoSetup()
    {
        await base.DoSetup();
        await Server.WaitPost(() =>
        {
            var cfg = Server.ResolveDependency<IConfigurationManager>();
            cfg.SetCVar(CCVars.GameLobbyEnabled, true);
            cfg.SetCVar(CCVars.GameLobbyDuration, 300);
            cfg.SetCVar(GoobCVars.QueueEnabled, false);
            cfg.SetCVar(ArcaneCVars.AutoVotingEnabled, false);
            cfg.SetCVar(ArcaneCVars.EnvThemeVoteEnabled, false);
            cfg.SetCVar(ArcaneCVars.EnvThemeVoteDuration, 30);
            cfg.SetCVar(ArcaneCVars.EnvThemeMaxLobbyDelay, 60);
            cfg.SetCVar(ArcaneCVars.EnvThemeDefaultEnvironment, "NewArcane");
            _ticker = SEntMan.System<ServerGameTicker>();
            _votes = SEntMan.System<EnvironmentThemeVoteSystem>();
            _coordinator = SEntMan.System<EnvironmentThemeCoordinatorSystem>();
            _ticker.RestartRound();
            _ticker.Paused = false;

            // VoteManager uses real uptime. Substitute only its clock through the supported dependency
            // collection so every finish occurs deterministically, without sleeping or bypassing vote callbacks.
            _voteTime = SGameTiming.CurTime;
            var clock = new Mock<IGameTiming>();
            clock.SetupGet(timing => timing.RealTime).Returns(() => _voteTime);
            clock.SetupGet(timing => timing.CurTime).Returns(() => SGameTiming.CurTime);
            clock.SetupGet(timing => timing.TickPeriod).Returns(() => SGameTiming.TickPeriod);
            clock.SetupGet(timing => timing.TimeScale).Returns(() => SGameTiming.TimeScale);
            var dependencies = IDependencyCollection.CreateFrom(SEntMan.EntitySysManager.DependencyCollection);
            dependencies.RegisterInstance<IGameTiming>(clock.Object);
            dependencies.BuildGraph();
            Assert.That(dependencies.Resolve<IGameTiming>(), Is.SameAs(clock.Object));
            var manager = Server.ResolveDependency<IVoteManager>();
            dependencies.InjectDependencies(manager, oneOff: true);
            dependencies.InjectDependencies(_votes, oneOff: true);
            _manager = manager;
        });
    }

    public override async Task DoTeardown()
    {
        var failed = TestContext.CurrentContext.Result.Outcome.Status == TestStatus.Failed;
        var failure = TestContext.CurrentContext.Result.Message;
        if (failed)
            TestContext.Out.WriteLine(failure + Environment.NewLine + TestContext.CurrentContext.Result.StackTrace);
        if (Pair == null)
            return;

        try
        {
            if (_manager != null)
            {
                await Server.WaitPost(() =>
                {
                    try
                    {
                        foreach (var vote in _manager.ActiveVotes.ToArray())
                            vote.Cancel();
                    }
                    finally
                    {
                        SEntMan.EntitySysManager.DependencyCollection.InjectDependencies(_manager, oneOff: true);
                        SEntMan.EntitySysManager.DependencyCollection.InjectDependencies(_votes, oneOff: true);
                    }
                });
            }
        }
        finally
        {
            await base.DoTeardown();
        }
        if (failed)
            Assert.Fail(failure);
    }

    [Test]
    public async Task LateVoteKeepsPreloadedMapLockedAndEmptyRestartWaitsForAdmission()
    {
        await Server.WaitAssertion(() =>
        {
            var cfg = Server.ResolveDependency<IConfigurationManager>();
            cfg.SetCVar(ArcaneCVars.EnvThemeVoteDelay, 1f);
            cfg.SetCVar(ArcaneCVars.EnvThemeVoteEnabled, true);
            _ticker.RestartRound();
            _ticker.SetGamePreset("sandbox");
            Assert.That(_ticker.CanUpdateMap(), Is.True);
            var start = _ticker.LobbyRoundStartTime!.Value;
            Assert.That(_ticker.DelayStart(SGameTiming.CurTime + TimeSpan.FromSeconds(15) - start), Is.True);
        });
        await Server.WaitRunTicks(1);
        await Server.WaitAssertion(() =>
        {
            Assert.That(SEntMan.System<SharedMapSystem>().MapExists(_ticker.DefaultMap), Is.True);
            Assert.That(_votes.VoteRunning, Is.False);
        });
        await PumpUntil(() => _votes.VoteRunning);
        await Server.WaitAssertion(() =>
        {
            Assert.That(_ticker.LobbyRoundStartTime!.Value - SGameTiming.CurTime, Is.GreaterThan(_ticker.RoundPreloadTime));
            Assert.That(_ticker.CanUpdateMap(), Is.False, "A later deadline cannot reopen map selection after preload.");
            var vote = _manager.ActiveVotes.Single();
            _ticker.StartRound(force: true);
            Assert.That(_ticker.RunLevel, Is.EqualTo(GameRunLevel.InRound));
            Assert.That(vote.Cancelled, Is.True);
            Assert.That(_votes.VoteRunning, Is.False);
        });
        var name = ServerSession!.Name;
        await Client.WaitPost(() => Client.ResolveDependency<IClientNetManager>().ClientDisconnect("Empty lobby regression"));
        await PumpUntil(() => Server.ResolveDependency<IPlayerManager>().PlayerCount == 0);
        await Server.WaitAssertion(() =>
        {
            var cfg = Server.ResolveDependency<IConfigurationManager>();
            cfg.SetCVar(ArcaneCVars.EnvThemeVoteDelay, 25f);
            cfg.SetCVar(ArcaneCVars.EnvThemeVoteEnabled, true);
            _ticker.RestartRound();
            Assert.That(_ticker.LobbyRoundStartTime, Is.Null,
                "Restart leaves a nonzero previous countdown; the no-players flag must hide it.");
        });
        await Server.WaitRunTicks(Pair.SecondsToTicks(26));
        var sawAdmission = false;
        EventHandler<SessionStatusEventArgs> observer = (_, args) =>
        {
            if (args.NewStatus != SessionStatus.InGame)
                return;
            sawAdmission = true;
            Assert.That(_votes.VoteRunning, Is.False, "The status callback must only arm the next update.");
        };
        await Server.WaitAssertion(() =>
        {
            Assert.That(_manager.ActiveVotes, Is.Empty);
            Assert.That(_ticker.LobbyRoundStartTime, Is.Null);
            Server.ResolveDependency<IPlayerManager>().PlayerStatusChanged += observer;
        });
        try
        {
            Client.SetConnectTarget(Server);
            await Client.WaitPost(() =>
            {
                var client = Client.ResolveDependency<IBaseClient>();
                client.PlayerNameOverride = name;
                client.ConnectToServer("localhost", 0);
            });
            await PumpUntil(() => _votes.VoteRunning);
            var voteId = 0;
            await Server.WaitAssertion(() =>
            {
                Assert.That(sawAdmission, Is.True);
                Assert.That(_ticker.LobbyRoundStartTime, Is.Not.Null);
                Assert.That(_ticker.CanUpdateMap(), Is.True, "Restart cleared the preloaded map.");
                voteId = _manager.ActiveVotes.Single().Id;
            });
            await Pair.ReallyBeIdle(10);
            await Server.WaitAssertion(() => Assert.That(_manager.ActiveVotes.Single().Id, Is.EqualTo(voteId)));
        }
        finally
        {
            await Server.WaitPost(() => Server.ResolveDependency<IPlayerManager>().PlayerStatusChanged -= observer);
        }
    }

    [Test]
    public async Task EmptyResultsAndRemovedWinnersKeepTheCurrentTheme()
    {
        await Server.WaitAssertion(() =>
        {
            foreach (var current in new[] { "OldArcane", "NewArcane" })
            {
                _coordinator.SetActiveTheme(current);
                Assert.That(_votes.TryStartManualVote(null), Is.True);
                var vote = _manager.ActiveVotes.Single();
                FinishVote();
                Assert.That(vote.VotesPerOption.Values.All(count => count == 0), Is.True);
                Assert.That(_coordinator.ActiveEnvironmentTheme.Id, Is.EqualTo(current));
                Assert.That(_votes.VoteRunning, Is.True, "A completed result remains pending until Update.");
                _votes.Update(0f);
                Assert.That(_coordinator.ActiveEnvironmentTheme.Id, Is.EqualTo(current));
                Assert.That(_votes.VoteRunning, Is.False);
            }

            const string theme = """
                - type: environmentTheme
                  id: RemovedVoteWinner
                  name: environment-theme-old-arcane
                  defaultAirlockTheme: NewArcaneAirlocks
                  rules: []
                """;
            var changed = new Dictionary<Type, HashSet<string>>();
            SProtoMan.LoadString(theme, changed: changed);
            SProtoMan.ReloadPrototypes(changed);
            _coordinator.SetActiveTheme("RemovedVoteWinner");
            Assert.That(_votes.TryStartManualVote(null), Is.True);
            VoteFor(_manager.ActiveVotes.Single(), "RemovedVoteWinner");
            SProtoMan.RemoveString(theme);
            SProtoMan.ReloadPrototypes(new(), new() { [typeof(EnvironmentThemePrototype)] = ["RemovedVoteWinner"] });
            Assert.That(_coordinator.ActiveEnvironmentTheme.Id, Is.EqualTo("NewArcane"));
            _coordinator.SetActiveTheme("OldArcane");
            FinishVote();
            _votes.Update(0f);
            Assert.That(_votes.VoteRunning, Is.False);
            Assert.That(_coordinator.ActiveEnvironmentTheme.Id, Is.EqualTo("OldArcane"));
        });
    }

    [Test]
    public async Task TiesChooseAmongLeadersUsingTheServerRandomSource()
    {
        await Server.WaitAssertion(() =>
        {
            Server.ResolveDependency<IRobustRandom>().SetSeed(321);
            var selected = new HashSet<string>();
            for (var attempt = 0; attempt < 12; attempt++)
            {
                Assert.That(_votes.TryStartManualVote(null), Is.True);
                var vote = _manager.ActiveVotes.Single();
                var ids = vote.VotesPerOption.Keys.Cast<string>().ToArray();
                vote.CastVote(new Mock<ICommonSession>().Object, Array.IndexOf(ids, "NewArcane"));
                vote.CastVote(new Mock<ICommonSession>().Object, Array.IndexOf(ids, "OldArcane"));
                FinishVote();
                _votes.Update(0f);
                selected.Add(_coordinator.ActiveEnvironmentTheme.Id);
            }
            Assert.That(selected, Is.EquivalentTo(new[] { "NewArcane", "OldArcane" }));
        });
    }

    [Test]
    public async Task StageTwoIsCreatedOnlyAfterVoteManagerFinishesItsEnumeration()
    {
        const string alternate = """
            - type: airlockTheme
              id: EnvironmentThemeVoteTestAirlocks
              name: airlock-theme-new-arcane
              selectableAsAlternate: true
              sortOrder: -1
              airlockRules: []
            """;
        await Server.WaitAssertion(() =>
        {
            var changes = new Dictionary<Type, HashSet<string>>();
            SProtoMan.LoadString(alternate, changed: changes);
            SProtoMan.ReloadPrototypes(changes);
            foreach (var castAirlockVote in new[] { false, true })
            {
                Assert.That(_votes.TryStartManualVote(ServerSession), Is.True);
                var first = _manager.ActiveVotes.Single();
                Assert.That(first.InitiatorText, Is.EqualTo(ServerSession!.Name));
                VoteFor(first, "OldArcane");
                FinishVote();
                Assert.That(_manager.ActiveVotes, Is.Empty, "OnFinished cannot add stage two to VoteManager's active dictionary.");
                Assert.That(_coordinator.ActiveEnvironmentTheme.Id, Is.EqualTo("NewArcane"));
                _votes.Update(0f);
                var second = _manager.ActiveVotes.Single();
                Assert.That(_coordinator.ActiveEnvironmentTheme.Id, Is.EqualTo("OldArcane"));
                Assert.That(_coordinator.ActiveAirlockTheme.Id, Is.EqualTo("OldArcaneAirlocks"));
                Assert.That(second.Id, Is.Not.EqualTo(first.Id));
                Assert.That(second.Title, Is.EqualTo(Server.ResolveDependency<ILocalizationManager>().GetString("env-theme-airlock-vote-title")));
                Assert.That(second.InitiatorText, Is.EqualTo(ServerSession.Name));
                Assert.That(second.VotesPerOption.Keys.First(), Is.EqualTo("EnvironmentThemeVoteTestAirlocks"));
                if (castAirlockVote)
                    VoteFor(second, "EnvironmentThemeVoteTestAirlocks");
                FinishVote();
                _votes.Update(0f);
                Assert.That(_coordinator.ActiveEnvironmentTheme.Id, Is.EqualTo("OldArcane"));
                Assert.That(_coordinator.ActiveAirlockTheme.Id, Is.EqualTo(castAirlockVote ? "EnvironmentThemeVoteTestAirlocks" : "OldArcaneAirlocks"));
                _coordinator.SetActiveTheme("NewArcane");
            }

            Server.ResolveDependency<IConfigurationManager>().SetCVar(ArcaneCVars.EnvThemeMaxLobbyDelay, 5);
            var start = _ticker.LobbyRoundStartTime!.Value;
            _ticker.DelayStart(SGameTiming.CurTime + TimeSpan.FromSeconds(40) - start);
            Assert.That(_votes.TryStartManualVote(null), Is.True);
            VoteFor(_manager.ActiveVotes.Single(), "OldArcane");
            _ticker.DelayStart(TimeSpan.FromSeconds(-30));
            var deadline = _ticker.LobbyRoundStartTime;
            FinishVote();
            _votes.Update(0f);
            Assert.That(_votes.VoteRunning, Is.False, "The remaining delay budget cannot fit another stage.");
            Assert.That(_ticker.LobbyRoundStartTime, Is.EqualTo(deadline));
            Assert.That(_coordinator.ActiveEnvironmentTheme.Id, Is.EqualTo("OldArcane"));
            Assert.That(_coordinator.ActiveAirlockTheme.Id, Is.EqualTo("OldArcaneAirlocks"));
            SProtoMan.RemoveString(alternate);
        });
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task EarlyRoundStartCancelsTheHandleAndDiscardsAnAlreadyPendingResult(bool finished)
    {
        await Server.WaitAssertion(() =>
        {
            Assert.That(_votes.TryStartManualVote(null), Is.True);
            var vote = _manager.ActiveVotes.Single();
            VoteFor(vote, "OldArcane");
            if (finished)
                FinishVote();
            _ticker.SetGamePreset("sandbox");
            _ticker.StartRound(force: true);
            Assert.That(_ticker.RunLevel, Is.EqualTo(GameRunLevel.InRound));
            if (!finished)
                Assert.That(vote.Cancelled, Is.True);
            Assert.That(_votes.VoteRunning, Is.False);
            _votes.Update(0f);
            Assert.That(_coordinator.ActiveEnvironmentTheme.Id, Is.EqualTo("NewArcane"));
        });
    }

    [TestCase(false, false)]
    [TestCase(true, false)]
    [TestCase(true, true)]
    public async Task CancellingStageTwoPreservesTheEnvironmentWinnerAndItsDefaultAirlocks(bool startRound, bool finished)
    {
        const string alternate = """
            - type: airlockTheme
              id: EnvironmentThemeInterruptedAirlocksTest
              name: airlock-theme-new-arcane
              selectableAsAlternate: true
              airlockRules: []
            """;
        await Server.WaitAssertion(() =>
        {
            var changed = new Dictionary<Type, HashSet<string>>();
            SProtoMan.LoadString(alternate, changed: changed);
            SProtoMan.ReloadPrototypes(changed);
            Assert.That(_votes.TryStartManualVote(null), Is.True);
            VoteFor(_manager.ActiveVotes.Single(), "OldArcane");
            FinishVote();
            _votes.Update(0f);
            var second = _manager.ActiveVotes.Single();
            Assert.That(_coordinator.ActiveEnvironmentTheme.Id, Is.EqualTo("OldArcane"));
            Assert.That(_coordinator.ActiveAirlockTheme.Id, Is.EqualTo("OldArcaneAirlocks"));
            VoteFor(second, "EnvironmentThemeInterruptedAirlocksTest");
            if (finished)
                FinishVote();
            if (startRound)
            {
                _ticker.SetGamePreset("sandbox");
                _ticker.StartRound(force: true);
                Assert.That(_ticker.RunLevel, Is.EqualTo(GameRunLevel.InRound));
            }
            else
            {
                second.Cancel();
            }
            if (!finished)
                Assert.That(second.Cancelled, Is.True);
            Assert.That(_votes.VoteRunning, Is.False);
            _votes.Update(0f);
            Assert.That(_coordinator.ActiveEnvironmentTheme.Id, Is.EqualTo("OldArcane"));
            Assert.That(_coordinator.ActiveAirlockTheme.Id, Is.EqualTo("OldArcaneAirlocks"));
            SProtoMan.RemoveString(alternate);
            SProtoMan.ReloadPrototypes(new(), new() { [typeof(AirlockThemePrototype)] = ["EnvironmentThemeInterruptedAirlocksTest"] });
        });
    }

    [Test]
    public async Task AdminSelectionAndPolicyApplyDuringAVoteAndSurviveAnEmptyResult()
    {
        await Server.WaitAssertion(() =>
        {
            foreach (var castVote in new[] { false, true })
            {
                _coordinator.SetActiveTheme("NewArcane");
                Server.ResolveDependency<IConfigurationManager>().SetCVar(ArcaneCVars.EnvThemePolicy, "force");
                Assert.That(_votes.TryStartManualVote(null), Is.True);
                var vote = _manager.ActiveVotes.Single();
                var host = Server.ResolveDependency<IConsoleHost>();
                host.ExecuteCommand("themeset old");
                host.ExecuteCommand("themeforce false");
                Assert.That(_coordinator.ActiveEnvironmentTheme.Id, Is.EqualTo("OldArcane"));
                Assert.That(_coordinator.ActivePolicy, Is.EqualTo(EnvironmentThemePolicy.Personal));
                Assert.That(_manager.ActiveVotes.Single(), Is.SameAs(vote));
                if (castVote)
                    VoteFor(vote, "NewArcane");
                FinishVote();
                _votes.Update(0f);
                Assert.That(_coordinator.ActiveEnvironmentTheme.Id, Is.EqualTo(castVote ? "NewArcane" : "OldArcane"));
                Assert.That(_coordinator.ActivePolicy, Is.EqualTo(EnvironmentThemePolicy.Personal));
            }
        });
    }

    [TestCase("new", false, false, false)]
    [TestCase("new", true, false, false)]
    [TestCase("new", true, true, false)]
    [TestCase("old", true, true, false)]
    [TestCase("new", false, true, true)]
    [TestCase("old", false, true, true)]
    public async Task AirlockBallotsCannotOverwriteANewerManualTheme(string selection, bool finished, bool castVote, bool resume)
    {
        const string alternateId = "EnvironmentThemeSupersededAirlocksTest";
        const string alternate = """
            - type: airlockTheme
              id: EnvironmentThemeSupersededAirlocksTest
              name: airlock-theme-new-arcane
              selectableAsAlternate: true
              airlockRules: []
            """;
        await Server.WaitAssertion(() =>
        {
            var changed = new Dictionary<Type, HashSet<string>>();
            SProtoMan.LoadString(alternate, changed: changed);
            SProtoMan.ReloadPrototypes(changed);
            try
            {
                _ticker.Paused = resume;
                Assert.That(_votes.TryStartManualVote(null), Is.True);
                VoteFor(_manager.ActiveVotes.Single(), "OldArcane");
                FinishVote();
                _votes.Update(0f);
                var airlocks = _manager.ActiveVotes.Single();
                Assert.That(_coordinator.ActiveEnvironmentTheme.Id, Is.EqualTo("OldArcane"));
                if (castVote)
                    VoteFor(airlocks, alternateId);
                if (finished)
                    FinishVote();

                Server.ResolveDependency<IConsoleHost>().ExecuteCommand($"themeset {selection}");
                if (resume)
                {
                    Server.ResolveDependency<IConfigurationManager>().SetCVar(ArcaneCVars.EnvThemeMaxLobbyDelay, 0);
                    Assert.That(_ticker.DelayStart(SGameTiming.CurTime + TimeSpan.FromSeconds(5) - _ticker.LobbyRoundStartTime!.Value), Is.True);
                    _ticker.Paused = false;
                }
                var deadline = _ticker.LobbyRoundStartTime;
                _votes.Update(0f);
                Assert.That(_votes.VoteRunning, Is.False, "A superseded airlock ballot cannot keep authority over the environment.");
                if (!finished)
                    Assert.That(airlocks.Cancelled, Is.True);
                FinishVote();
                _votes.Update(0f);
                Assert.That(_coordinator.ActiveEnvironmentTheme.Id, Is.EqualTo(selection == "new" ? "NewArcane" : "OldArcane"));
                Assert.That(_coordinator.ActiveAirlockTheme.Id, Is.EqualTo(selection == "new" ? "NewArcaneAirlocks" : "OldArcaneAirlocks"));
                Assert.That(_ticker.LobbyRoundStartTime, Is.EqualTo(deadline));
            }
            finally
            {
                SProtoMan.RemoveString(alternate);
                SProtoMan.ReloadPrototypes(new(), new() { [typeof(AirlockThemePrototype)] = [alternateId] });
            }
        });
    }

    [Test]
    public async Task LobbyExtensionsAreBoundedAndManualInRoundVotesNeverExtendTheCountdown()
    {
        await Server.WaitAssertion(() =>
        {
            var start = _ticker.LobbyRoundStartTime!.Value;
            Assert.That(_ticker.DelayStart(SGameTiming.CurTime + TimeSpan.FromSeconds(21) - start), Is.True);
            Server.ResolveDependency<IConfigurationManager>().SetCVar(ArcaneCVars.EnvThemeVoteDuration, 120);
            Assert.That(_votes.TryStartManualVote(null), Is.True);
            Assert.That(_ticker.LobbyRoundStartTime, Is.EqualTo(SGameTiming.CurTime + TimeSpan.FromSeconds(81)));
            _manager.ActiveVotes.Single().Cancel();
            _manager.Update();
            Assert.That(_votes.TryStartManualVote(null), Is.True);
            Assert.That(_ticker.LobbyRoundStartTime, Is.EqualTo(SGameTiming.CurTime + TimeSpan.FromSeconds(81)), "A second vote cannot exceed the same lobby's budget.");
            _manager.ActiveVotes.Single().Cancel();
            _manager.Update();

            _ticker.SetGamePreset("sandbox");
            _ticker.StartRound(force: true);
            var inRoundStart = _ticker.LobbyRoundStartTime;
            var host = Server.ResolveDependency<IConsoleHost>();
            var command = host.AvailableCommands["themevote"];
            var shell = new Mock<IConsoleShell>();
            shell.SetupGet(value => value.Player).Returns(ServerSession);
            command.Execute(shell.Object, "", []);
            var manual = _manager.ActiveVotes.Single();
            Assert.That(manual.InitiatorText, Is.EqualTo(ServerSession!.Name));
            Assert.That(_ticker.LobbyRoundStartTime, Is.EqualTo(inRoundStart));
            command.Execute(shell.Object, "", []);
            Assert.That(_manager.ActiveVotes.Single(), Is.SameAs(manual));
            var loc = Server.ResolveDependency<ILocalizationManager>();
            shell.Verify(value => value.WriteError(loc.GetString("cmd-envtheme-vote-already-running")), Times.Once);
            _ticker.EndRound();
            Assert.That(manual.Cancelled, Is.True);
            command.Execute(shell.Object, "", []);
            Assert.That(_votes.TryStartManualVote(ServerSession), Is.False);
            shell.Verify(value => value.WriteError(loc.GetString("cmd-envtheme-vote-post-round")), Times.Once);
            Assert.That(_coordinator.ActiveEnvironmentTheme.Id, Is.EqualTo("NewArcane"));
        });
    }

    [TestCase(0.5f, 60, 70)]
    [TestCase(2f, 60, 21)]
    [TestCase(0.5f, 10, 31)]
    public async Task LobbyExtensionsConvertRealBallotDurationToSimulationTime(float timeScale, int budget, int expectedSeconds)
    {
        await Server.WaitAssertion(() =>
        {
            var cfg = Server.ResolveDependency<IConfigurationManager>();
            cfg.SetCVar(CVars.GameTimeScale, timeScale);
            cfg.SetCVar(ArcaneCVars.EnvThemeMaxLobbyDelay, budget);
            Assert.That(_ticker.DelayStart(SGameTiming.CurTime + TimeSpan.FromSeconds(21) - _ticker.LobbyRoundStartTime!.Value), Is.True);
            Assert.That(_votes.TryStartManualVote(null), Is.True);
            Assert.That(_ticker.LobbyRoundStartTime, Is.EqualTo(SGameTiming.CurTime + TimeSpan.FromSeconds(expectedSeconds)));
            Assert.That(_manager.ActiveVotes.Single().Cancelled, Is.False);
            cfg.SetCVar(CVars.GameTimeScale, 1f);
        });
    }

    [TestCase(false, 60, 1f)]
    [TestCase(false, 0, 1f)]
    [TestCase(true, 60, 1f)]
    [TestCase(true, 0, 1f)]
    [TestCase(false, 60, 0.5f)]
    [TestCase(true, 60, 0.5f)]
    [TestCase(false, 60, 2f)]
    [TestCase(true, 0, 2f)]
    public async Task ResumingLobbyUsesTheRemainingBallotTimeAndPreservesStageOneWinner(bool stageTwo, int budget, float timeScale)
    {
        await Server.WaitAssertion(() =>
        {
            var cfg = Server.ResolveDependency<IConfigurationManager>();
            cfg.SetCVar(ArcaneCVars.EnvThemeMaxLobbyDelay, budget);
            cfg.SetCVar(CVars.GameTimeScale, timeScale);
            var alternateId = "EnvironmentThemePausedAirlocks" + budget + (int) (timeScale * 10) + "Test";
            var alternate = $"""
                - type: airlockTheme
                  id: {alternateId}
                  name: airlock-theme-new-arcane
                  selectableAsAlternate: true
                  airlockRules: []
                """;
            if (stageTwo)
            {
                var changed = new Dictionary<Type, HashSet<string>>();
                SProtoMan.LoadString(alternate, changed: changed);
                SProtoMan.ReloadPrototypes(changed);
            }
            Assert.That(_ticker.DelayStart(SGameTiming.CurTime + TimeSpan.FromSeconds(10) - _ticker.LobbyRoundStartTime!.Value), Is.True);
            _ticker.PauseStart();
            Assert.That(_ticker.Paused, Is.True);
            Assert.That(_votes.TryStartManualVote(null), Is.True);
            if (stageTwo)
            {
                VoteFor(_manager.ActiveVotes.Single(), "OldArcane");
                FinishVote();
                _votes.Update(0f);
            }
            var vote = _manager.ActiveVotes.Single();
            Assert.That(_coordinator.ActiveEnvironmentTheme.Id, Is.EqualTo(stageTwo ? "OldArcane" : "NewArcane"));
            _voteTime += TimeSpan.FromSeconds(7);
            _ticker.PauseStart(false);
            Assert.That(_ticker.Paused, Is.False);
            _votes.Update(0f);
            if (stageTwo && budget == 0)
            {
                Assert.That(vote.Cancelled, Is.True);
                Assert.That(_votes.VoteRunning, Is.False);
                Assert.That(_coordinator.ActiveEnvironmentTheme.Id, Is.EqualTo("OldArcane"));
                Assert.That(_coordinator.ActiveAirlockTheme.Id, Is.EqualTo("OldArcaneAirlocks"));
                Assert.That(_ticker.LobbyRoundStartTime, Is.EqualTo(SGameTiming.CurTime + TimeSpan.FromSeconds(10)));
            }
            else
            {
                Assert.That(vote.Cancelled, Is.False);
                var seconds = budget > 0 ? Math.Max(10, 28 / timeScale) : 10;
                Assert.That(_ticker.LobbyRoundStartTime, Is.EqualTo(SGameTiming.CurTime + TimeSpan.FromSeconds(seconds)),
                    "Resume must reserve only 23 remaining seconds plus the five-second margin, without exceeding budget.");
                Assert.That(_votes.VoteRunning, Is.True);
            }
            if (stageTwo)
            {
                SProtoMan.RemoveString(alternate);
                SProtoMan.ReloadPrototypes(new(), new() { [typeof(AirlockThemePrototype)] = [alternateId] });
            }
            cfg.SetCVar(CVars.GameTimeScale, 1f);
        });
    }

    [Test]
    public async Task PreloadedRoundRejectsNewMapVotesAndAutomaticPresetChanges()
    {
        const string presets = """
            - type: gamePreset
              id: EnvironmentThemePreloadedPresetTest
              name: environment-theme-new-arcane
              description: environment-theme-new-arcane
              rules: []
            - type: gamePreset
              id: EnvironmentThemeAutomaticPresetTest
              name: environment-theme-old-arcane
              description: environment-theme-old-arcane
              showInVote: true
              rules: []
            """;
        await Server.WaitAssertion(() =>
        {
            var changed = new Dictionary<Type, HashSet<string>>();
            SProtoMan.LoadString(presets, changed: changed);
            SProtoMan.ReloadPrototypes(changed);
            var cfg = Server.ResolveDependency<IConfigurationManager>();
            cfg.SetCVar(ArcaneCVars.AutoVotingEnabled, true);
            cfg.SetCVar(ArcaneCVars.EnvThemeVoteDuration, 120);
            _ticker.RestartRound();
            _ticker.SetGamePreset("EnvironmentThemePreloadedPresetTest");
            Assert.That(_ticker.DelayStart(SGameTiming.CurTime + TimeSpan.FromSeconds(15) - _ticker.LobbyRoundStartTime!.Value), Is.True);
        });
        await Server.WaitRunTicks(1);
        var map = default(MapId);
        await Server.WaitAssertion(() =>
        {
            map = _ticker.DefaultMap;
            Assert.That(SEntMan.System<SharedMapSystem>().MapExists(map), Is.True);
            Assert.That(_votes.TryStartManualVote(null), Is.True);
            Assert.That(_ticker.CanUpdateMap(), Is.False);
        });
        await Pair.RunSeconds(26);
        await Server.WaitAssertion(() =>
        {
            Assert.That(_ticker.Preset!.ID, Is.EqualTo("EnvironmentThemePreloadedPresetTest"),
                "AutoVoting cannot select or announce a different preset after rules and map have loaded.");
            Assert.That(_ticker.CurrentPreset!.ID, Is.EqualTo("EnvironmentThemePreloadedPresetTest"));
            Assert.That(_ticker.DefaultMap, Is.EqualTo(map));
            Assert.That(_ticker.CanUpdateMap(), Is.False);
            Assert.That(_manager.ActiveVotes.Count(), Is.EqualTo(1), "The automatic map ballot remains blocked after preload.");
            _manager.ActiveVotes.Single().Cancel();
            _manager.Update();
            var cfg = Server.ResolveDependency<IConfigurationManager>();
            cfg.SetCVar(CCVars.VoteEnabled, true);
            cfg.SetCVar(CCVars.VoteMapEnabled, true);
            var player = new Mock<ICommonSession>();
            player.SetupGet(session => session.UserId).Returns(new NetUserId(Guid.NewGuid()));
            player.SetupGet(session => session.Name).Returns("theme-map-admission-test");
            Assert.That(_manager.CanCallVote(player.Object, StandardVoteType.Map), Is.False);
            Assert.That(_manager.CanCallVote(ServerSession!, StandardVoteType.Map), Is.False);
            _manager.CreateStandardVote(player.Object, StandardVoteType.Map);
            _manager.CreateStandardVote(ServerSession, StandardVoteType.Map);
            _manager.CreateStandardVote(null, StandardVoteType.Map);
            Assert.That(_manager.ActiveVotes, Is.Empty, "Player and host calls must reject an inapplicable map ballot.");
            cfg.SetCVar(ArcaneCVars.AutoVotingEnabled, false);
            _ticker.RestartRound();
            Assert.That(_ticker.CanUpdateMap(), Is.True);
            Assert.That(_manager.CanCallVote(player.Object, StandardVoteType.Map), Is.True,
                "A rejected request must not start a cooldown that survives into the next lobby.");
            _ticker.SetGamePreset("sandbox");
            SProtoMan.RemoveString(presets);
            SProtoMan.ReloadPrototypes(new(), new()
            {
                [typeof(GamePresetPrototype)] = ["EnvironmentThemePreloadedPresetTest", "EnvironmentThemeAutomaticPresetTest"],
            });
        });
    }

    [Test]
    public async Task AMapBallotFromAnEarlierLobbyCannotSelectTheNextLobbysMap()
    {
        await Server.WaitAssertion(() =>
        {
            var cfg = Server.ResolveDependency<IConfigurationManager>();
            cfg.SetCVar(CCVars.GameMap, string.Empty);
            _manager.CreateStandardVote(null, StandardVoteType.Map);
            var vote = _manager.ActiveVotes.Single();
            Assert.That(vote.VotesPerOption, Is.Not.Empty);
            vote.CastVote(ServerSession!, 0);
            var previousRound = _ticker.RoundId;
            _ticker.RestartRound();
            Assert.That(_ticker.RoundId, Is.Not.EqualTo(previousRound));
            Assert.That(_ticker.CanUpdateMap(), Is.True);
            var maps = Server.ResolveDependency<IGameMapManager>();
            maps.ClearSelectedMap();
            Assert.That(maps.GetSelectedMap(), Is.Null);
            FinishVote();
            Assert.That(maps.GetSelectedMap(), Is.Null, "A stale lobby ballot must not overwrite the next round's map selection.");
        });
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task MapBallotRevalidatesItsWinnerAfterThePresetChanges(bool keepWinner)
    {
        const string replacementMapId = "EnvironmentThemeReplacementMapTest";
        const string poolId = "EnvironmentThemeChangedPoolTest";
        const string presetId = "EnvironmentThemeChangedPoolPresetTest";
        await Server.WaitAssertion(() =>
        {
            Server.ResolveDependency<IConfigurationManager>().SetCVar(CCVars.GameMap, string.Empty);
            var maps = Server.ResolveDependency<IGameMapManager>();
            _manager.CreateStandardVote(null, StandardVoteType.Map);
            var vote = _manager.ActiveVotes.Single();
            var picked = (GameMapPrototype) vote.VotesPerOption.Keys.First();
            vote.CastVote(ServerSession!, 0);
            var poolMap = keepWinner ? picked.ID : replacementMapId;
            var prototypes = $$"""
                - type: gameMap
                  id: {{replacementMapId}}
                  mapName: Theme map pool regression
                  mapPath: {{picked.MapPath}}
                  minPlayers: 0
                  stations: {}
                - type: gameMapPool
                  id: {{poolId}}
                  maps: [{{poolMap}}]
                - type: gamePreset
                  id: {{presetId}}
                  name: environment-theme-new-arcane
                  description: environment-theme-new-arcane
                  supportedMaps: {{poolId}}
                  rules: []
                """;
            var changed = new Dictionary<Type, HashSet<string>>();
            SProtoMan.LoadString(prototypes, changed: changed);
            SProtoMan.ReloadPrototypes(changed);
            try
            {
                _ticker.SetGamePreset(presetId);
                Assert.That(maps.CurrentlyEligibleMaps().Select(map => map.ID), Does.Contain(poolMap));
                maps.ClearSelectedMap();
                Assert.That(_ticker.CanUpdateMap(), Is.True);
                FinishVote();
                Assert.That(maps.GetSelectedMap()?.ID, Is.EqualTo(keepWinner ? picked.ID : null),
                    "Only a winner still eligible under the current preset may be committed.");
            }
            finally
            {
                // The pooled manager must not retain a cooldown from this temporary clock.
                var timeout = Server.ResolveDependency<IConfigurationManager>().GetCVar(CCVars.VoteSameTypeTimeout);
                _voteTime += TimeSpan.FromSeconds(timeout) + SGameTiming.TickPeriod;
                _manager.Update();
                maps.ClearSelectedMap();
                _ticker.SetGamePreset("sandbox");
                SProtoMan.RemoveString(prototypes);
                SProtoMan.ReloadPrototypes(new(), new()
                {
                    [typeof(GameMapPrototype)] = [replacementMapId],
                    [typeof(GameMapPoolPrototype)] = [poolId],
                    [typeof(GamePresetPrototype)] = [presetId],
                });
            }
        });
    }

    private void VoteFor(IVoteHandle vote, string id)
    {
        vote.CastVote(ServerSession!, Array.IndexOf(vote.VotesPerOption.Keys.Cast<string>().ToArray(), id));
    }

    private void FinishVote()
    {
        _voteTime += TimeSpan.FromSeconds(121);
        _manager.Update();
    }

    private async Task PumpUntil(Func<bool> condition)
    {
        for (var attempt = 0; attempt < 200; attempt++)
        {
            await Pair.ReallyBeIdle(2);
            var done = false;
            await Server.WaitPost(() => done = condition());
            if (done)
                return;
        }
        Assert.Fail("Environment theme voting lifecycle did not converge.");
    }
}
