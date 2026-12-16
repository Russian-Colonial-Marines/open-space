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
using Content.Server.Voting;
using Content.Server.Voting.Managers;
using Content.Shared.CCVar;
using Content.Shared.GameTicking;
using Moq;
using NUnit.Framework.Interfaces;
using Robust.Client;
using Robust.Server.Player;
using Robust.Shared.Configuration;
using Robust.Shared.Console;
using Robust.Shared.Enums;
using Robust.Shared.IoC;
using Robust.Shared.Localization;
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
            _manager = Server.ResolveDependency<IVoteManager>();
            _ticker.RestartRound();
            _ticker.Paused = false;

            // VoteManager uses real uptime. Substitute only its clock through the supported dependency
            // collection so every finish occurs deterministically, without sleeping or bypassing vote callbacks.
            _voteTime = SGameTiming.CurTime;
            var clock = new Mock<IGameTiming>();
            clock.SetupGet(timing => timing.RealTime).Returns(() => _voteTime);
            var dependencies = IDependencyCollection.CreateFrom(SEntMan.EntitySysManager.DependencyCollection);
            dependencies.RegisterInstance<IGameTiming>(clock.Object);
            dependencies.BuildGraph();
            Assert.That(dependencies.Resolve<IGameTiming>(), Is.SameAs(clock.Object));
            dependencies.InjectDependencies(_manager, oneOff: true);
        });
    }

    public override async Task DoTeardown()
    {
        var failed = TestContext.CurrentContext.Result.Outcome.Status == TestStatus.Failed;
        var failure = TestContext.CurrentContext.Result.Message;
        if (failed)
            TestContext.Out.WriteLine(failure + Environment.NewLine + TestContext.CurrentContext.Result.StackTrace);
        if (Pair != null)
        {
            await Server.WaitPost(() =>
            {
                foreach (var vote in _manager.ActiveVotes.ToArray())
                    vote.Cancel();
                SEntMan.EntitySysManager.DependencyCollection.InjectDependencies(_manager, oneOff: true);
            });
        }
        await base.DoTeardown();
        if (failed)
            Assert.Fail(failure);
    }

    [Test]
    public async Task EmptyRestartWithAStaleCountdownWaitsBeyond25SecondsThenStartsOnceAfterAdmission()
    {
        TimeSpan? previousStart = null;
        await Server.WaitAssertion(() =>
        {
            previousStart = _ticker.LobbyRoundStartTime;
            Assert.That(previousStart, Is.Not.Null);
            _ticker.SetGamePreset("sandbox");
            _ticker.StartRound(force: true);
            Assert.That(_ticker.RunLevel, Is.EqualTo(GameRunLevel.InRound));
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
    public async Task ZeroVotesKeepEitherCurrentThemeDespiteAllOptionsBeingWinners()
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

    [TestCase(false)]
    [TestCase(true)]
    public async Task StageTwoIsCreatedOnlyAfterVoteManagerFinishesItsEnumeration(bool castAirlockVote)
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
            Assert.That(_votes.TryStartManualVote(ServerSession), Is.True);
            var first = _manager.ActiveVotes.Single();
            Assert.That(first.InitiatorText, Is.EqualTo(ServerSession!.Name));
            VoteFor(first, "OldArcane");
            FinishVote();
            Assert.That(_manager.ActiveVotes, Is.Empty, "OnFinished cannot add stage two to VoteManager's active dictionary.");
            Assert.That(_coordinator.ActiveEnvironmentTheme.Id, Is.EqualTo("NewArcane"));
            _votes.Update(0f);
            var second = _manager.ActiveVotes.Single();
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

    [TestCase(false)]
    [TestCase(true)]
    public async Task AdminSelectionAndPolicyApplyDuringAVoteAndSurviveAnEmptyResult(bool castVote)
    {
        await Server.WaitAssertion(() =>
        {
            Assert.That(_votes.TryStartManualVote(null), Is.True);
            var vote = _manager.ActiveVotes.Single();
            var host = Server.ResolveDependency<IConsoleHost>();
            host.ExecuteCommand("envtheme_set OldArcane");
            host.ExecuteCommand("envtheme_policy personal");
            Assert.That(_coordinator.ActiveEnvironmentTheme.Id, Is.EqualTo("OldArcane"));
            Assert.That(_coordinator.ActivePolicy, Is.EqualTo(EnvironmentThemePolicy.Personal));
            Assert.That(_manager.ActiveVotes.Single(), Is.SameAs(vote));
            if (castVote)
                VoteFor(vote, "NewArcane");
            FinishVote();
            _votes.Update(0f);
            Assert.That(_coordinator.ActiveEnvironmentTheme.Id, Is.EqualTo(castVote ? "NewArcane" : "OldArcane"));
            Assert.That(_coordinator.ActivePolicy, Is.EqualTo(EnvironmentThemePolicy.Personal));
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
            var command = host.AvailableCommands["envtheme_vote"];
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

    [Test]
    public void RejectedDelayRequestsConsumeNoBudgetAndPositiveRequestsCannotExceedIt()
    {
        var used = TimeSpan.Zero;
        var limit = TimeSpan.FromSeconds(60);
        var requested = TimeSpan.Zero;
        used += EnvironmentThemeVoteSystem.RequestLobbyDelay(TimeSpan.FromSeconds(100), limit - used, delta =>
        {
            requested = delta;
            return false;
        });
        Assert.That(requested, Is.EqualTo(limit));
        Assert.That(used, Is.EqualTo(TimeSpan.Zero));
        used += EnvironmentThemeVoteSystem.RequestLobbyDelay(TimeSpan.FromSeconds(100), limit - used, _ => true);
        Assert.That(used, Is.EqualTo(limit));
        used += EnvironmentThemeVoteSystem.RequestLobbyDelay(TimeSpan.FromSeconds(100), limit - used, _ => throw new AssertionException("Exhausted budget must not reach DelayStart."));
        Assert.That(used, Is.EqualTo(limit));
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
