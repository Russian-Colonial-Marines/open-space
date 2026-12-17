#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using Content.Arcane.Client.EnvironmentThemes;
using Content.Arcane.Client.Options.UI.Tabs;
using Content.Arcane.Common.CCVar;
using Content.Arcane.Server.EnvironmentThemes;
using Content.Arcane.Shared.EnvironmentThemes;
using Content.Client.Options.UI;
using Content.Goobstation.Common.CCVar;
using Content.IntegrationTests.Fixtures;
using Content.Server.Administration;
using Content.Server.Administration.Managers;
using Content.Server.GameTicking;
using Content.Shared.Administration;
using Content.Shared.CCVar;
using Moq;
using NUnit.Framework.Interfaces;
using Robust.Client;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Client.UserInterface.CustomControls;
using Robust.Server.Console;
using Robust.Server.Player;
using Robust.Shared.Configuration;
using Robust.Shared.Console;
using Robust.Shared.Enums;
using Robust.Shared.Input;
using Robust.Shared.Localization;
using Robust.Shared.Network;
using Robust.Shared.Player;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests._Arcane.EnvironmentThemes;

public sealed class EnvironmentThemeNetworkTest : GameTest
{
    public override PoolSettings PoolSettings => new() { Connected = false, DummyTicker = false, Dirty = true };

    public override async Task DoSetup()
    {
        await base.DoSetup();
        await Server.WaitPost(() =>
        {
            var cfg = Server.ResolveDependency<IConfigurationManager>();
            cfg.SetCVar(CCVars.ConsoleLoginLocal, false);
            cfg.SetCVar(CCVars.GameLobbyEnabled, true);
            cfg.SetCVar(CCVars.GameLobbyDuration, 300);
            cfg.SetCVar(GoobCVars.QueueEnabled, false);
            cfg.SetCVar(ArcaneCVars.AutoVotingEnabled, false);
            cfg.SetCVar(ArcaneCVars.EnvThemeVoteEnabled, false);
            cfg.SetCVar(ArcaneCVars.EnvThemeDefaultEnvironment, "NewArcane");
            cfg.SetCVar(ArcaneCVars.EnvThemePolicy, "force");
            var ticker = SEntMan.System<ServerGameTicker>();
            ticker.RestartRound();
            ticker.PauseStart();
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
            await Client.WaitPost(() =>
            {
                var net = Client.ResolveDependency<IClientNetManager>();
                if (net.ServerChannel is { IsConnected: true })
                    net.ClientDisconnect("Environment theme test cleanup");
            });
            await Pair.ReallyBeIdle(3);
        }
        finally
        {
            await base.DoTeardown();
        }
        if (failed)
            Assert.Fail(failure);
    }

    [Test]
    public async Task DefaultChangesAffectTheNextGenerationWithoutOverwritingTheActiveSelection()
    {
        await Connect();
        var generation = 0;
        await Server.WaitAssertion(() =>
        {
            var coordinator = SEntMan.System<EnvironmentThemeCoordinatorSystem>();
            generation = coordinator.RoundGeneration;
            Server.ResolveDependency<IConfigurationManager>().SetCVar(ArcaneCVars.EnvThemeDefaultEnvironment, "OldArcane");
            Assert.That(coordinator.ActiveEnvironmentTheme.Id, Is.EqualTo("NewArcane"));
            SEntMan.System<ServerGameTicker>().RestartRound();
            Assert.That(coordinator.RoundGeneration, Is.EqualTo(generation + 1));
            Assert.That(coordinator.ActiveEnvironmentTheme.Id, Is.EqualTo("OldArcane"));
        });
        await WaitForClient(() => Themes.ServerRoundGeneration == generation + 1 && Themes.EnvironmentTheme.Id == "OldArcane");
        await Server.WaitAssertion(() =>
        {
            var cfg = Server.ResolveDependency<IConfigurationManager>();
            cfg.SetCVar(ArcaneCVars.EnvThemeDefaultEnvironment, "missing-environment");
            Assert.That(SEntMan.System<EnvironmentThemeCoordinatorSystem>().ActiveEnvironmentTheme.Id, Is.EqualTo("OldArcane"));
            SEntMan.System<ServerGameTicker>().RestartRound();
        });
        await WaitForClient(() => Themes.ServerRoundGeneration == generation + 2 && Themes.EnvironmentTheme.Id == "NewArcane");
    }

    [Test]
    public async Task ConnectedAndInGameBothSynchronizeAndReconnectClearsThePreviousServerState()
    {
        var received = new List<EnvironmentThemeStateEvent>();
        EventHandler<object> capture = (_, message) =>
        {
            if (message is EnvironmentThemeStateEvent state)
                received.Add(state);
        };
        await Client.WaitPost(() => CEntMan.EntityNetManager!.ReceivedSystemMessage += capture);
        await Server.WaitPost(() =>
        {
            var cfg = Server.ResolveDependency<IConfigurationManager>();
            cfg.SetCVar(GoobCVars.QueueEnabled, true);
            cfg.SetCVar(CCVars.SoftMaxPlayers, 0);
            cfg.SetCVar(CCVars.AdminBypassMaxPlayers, false);
            cfg.SetCVar(ArcaneCVars.EnvThemePolicy, "personal");
            SEntMan.System<EnvironmentThemeCoordinatorSystem>().SetActiveTheme("OldArcane");
        });
        var name = await Connect(SessionStatus.Connected);
        // Connected sessions receive no game states. The engine queues tick-stamped entity messages until
        // admission, so verify the initial snapshot and the fresh InGame snapshot after that queue drains.
        await Server.WaitPost(() => SEntMan.System<EnvironmentThemeCoordinatorSystem>().SetActiveTheme("NewArcane"));
        await Server.WaitPost(() => Server.ResolveDependency<IConfigurationManager>().SetCVar(CCVars.SoftMaxPlayers, 1));
        await WaitForServer(() => Session(name)?.Status == SessionStatus.InGame);
        await WaitForClient(() => Themes.EnvironmentTheme.Id == "NewArcane" && received.Count >= 3);
        await Client.WaitAssertion(() =>
        {
            Assert.That(received.First().EnvironmentTheme.Id, Is.EqualTo("OldArcane"));
            Assert.That(received.Count(state => state.EnvironmentTheme.Id == "NewArcane"), Is.GreaterThanOrEqualTo(2),
                "A Connected broadcast cannot replace the independent InGame resynchronization.");
            CEntMan.EntityNetManager!.ReceivedSystemMessage -= capture;
        });

        EnvironmentThemeSystem previous = null!;
        await Client.WaitPost(() =>
        {
            previous = Themes;
            Client.ResolveDependency<IClientNetManager>().ClientDisconnect("Theme reconnect regression");
        });
        await Pair.ReallyBeIdle(5);
        await Client.WaitAssertion(() =>
        {
            Assert.That(previous.ActivePolicy, Is.EqualTo(EnvironmentThemePolicy.Force));
            Assert.That(previous.ServerRoundGeneration, Is.Zero);
            Assert.That(previous.ServerEnvironmentTheme.Id, Is.EqualTo("NewArcane"));
            Assert.That(previous.ServerAirlockTheme.Id, Is.EqualTo("NewArcaneAirlocks"));
        });
        await WaitForServer(() => Session(name) == null);
        await Server.WaitPost(() => SEntMan.System<EnvironmentThemeCoordinatorSystem>().SetActiveTheme("OldArcane"));
        await Connect(SessionStatus.InGame, name);
        await WaitForClient(() => Themes.ServerEnvironmentTheme.Id == "OldArcane" && Themes.EnvironmentTheme.Id == "OldArcane");
    }

    [Test]
    public async Task PolicyAndPreferencesUpdateLiveEvenWhenTheEffectiveThemeDoesNotChange()
    {
        await Connect();
        var notifications = 0;
        Action changed = () => notifications++;
        await Client.WaitPost(() =>
        {
            Themes.OnStateChanged += changed;
            var shell = new Mock<IConsoleShell>();
            var preview = Client.ResolveDependency<IConsoleHost>().AvailableCommands["envtheme_preview"];
            preview.Execute(shell.Object, "OldArcane", ["OldArcane"]);
            shell.Verify(value => value.WriteError(It.IsAny<string>()), Times.Once);
            Assert.That(Themes.EnvironmentTheme.Id, Is.EqualTo("NewArcane"));
            Client.ResolveDependency<IConfigurationManager>().SetCVar(ArcaneCVars.EnvThemeClientEnvironment, "OldArcane");
            Assert.That(Themes.EnvironmentTheme.Id, Is.EqualTo("NewArcane"));
        });
        try
        {
            await SetPolicy("PeRsOnAl");
            await WaitForClient(() => Themes.ActivePolicy == EnvironmentThemePolicy.Personal && Themes.EnvironmentTheme.Id == "OldArcane");
            var before = notifications;
            await Server.WaitPost(() => SEntMan.System<EnvironmentThemeCoordinatorSystem>().SetActiveTheme("OldArcane"));
            await WaitForClient(() => Themes.ServerEnvironmentTheme.Id == "OldArcane");
            await Client.WaitAssertion(() => Assert.That(notifications, Is.GreaterThan(before)));
            before = notifications;
            await SetPolicy("force");
            await WaitForClient(() => Themes.ActivePolicy == EnvironmentThemePolicy.Force);
            await Client.WaitAssertion(() => Assert.That(notifications, Is.GreaterThan(before)));
            await SetPolicy("personal");
            await WaitForClient(() => Themes.ActivePolicy == EnvironmentThemePolicy.Personal);
            await Client.WaitPost(() => Client.ResolveDependency<IConfigurationManager>().SetCVar(ArcaneCVars.EnvThemeClientEnvironment, "ServerVote"));
            await Server.WaitPost(() => SEntMan.System<EnvironmentThemeCoordinatorSystem>().SetActiveTheme("NewArcane"));
            await WaitForClient(() => Themes.EnvironmentTheme.Id == "NewArcane");
            await SetPolicy("invalid-policy");
            await WaitForClient(() => Themes.ActivePolicy == EnvironmentThemePolicy.Force);
        }
        finally
        {
            await Client.WaitPost(() => Themes.OnStateChanged -= changed);
        }
    }

    [Test]
    public async Task PersonalDefaultAirlocksFollowTheServerOnlyForTheSameEnvironment()
    {
        const string alternate = """
            - type: airlockTheme
              id: EnvironmentThemeNetworkTestAirlocks
              name: airlock-theme-new-arcane
              selectableAsAlternate: true
              airlockRules: []
            """;
        await Connect();
        await Server.WaitPost(() =>
        {
            var changed = new Dictionary<Type, HashSet<string>>();
            SProtoMan.LoadString(alternate, changed: changed);
            SProtoMan.ReloadPrototypes(changed);
        });
        await Client.WaitPost(() =>
        {
            var changed = new Dictionary<Type, HashSet<string>>();
            CProtoMan.LoadString(alternate, changed: changed);
            CProtoMan.ReloadPrototypes(changed);
        });
        try
        {
            await Server.WaitPost(() => SEntMan.System<EnvironmentThemeCoordinatorSystem>()
                .SetActiveTheme("OldArcane", "EnvironmentThemeNetworkTestAirlocks"));
            await SetPolicy("personal");
            await WaitForClient(() => Themes.AirlockTheme.Id == "EnvironmentThemeNetworkTestAirlocks");
            await Client.WaitPost(() =>
            {
                var cfg = Client.ResolveDependency<IConfigurationManager>();
                cfg.SetCVar(ArcaneCVars.EnvThemeClientEnvironment, "NewArcane");
                Assert.That(Themes.AirlockTheme.Id, Is.EqualTo("NewArcaneAirlocks"));
                cfg.SetCVar(ArcaneCVars.EnvThemeClientEnvironment, "OldArcane");
                Assert.That(Themes.AirlockTheme.Id, Is.EqualTo("EnvironmentThemeNetworkTestAirlocks"));
                cfg.SetCVar(ArcaneCVars.EnvThemeClientAirlock, "OldArcaneAirlocks");
                Assert.That(Themes.AirlockTheme.Id, Is.EqualTo("OldArcaneAirlocks"));
                using var tab = new CustomizationTab();
                Assert.That(tab.FindControl<OptionDropDown>("AirlockThemeDropDown").Visible, Is.True);
            });
            await SetPolicy("force");
            await WaitForClient(() => Themes.ActivePolicy == EnvironmentThemePolicy.Force
                                      && Themes.AirlockTheme.Id == "EnvironmentThemeNetworkTestAirlocks");
        }
        finally
        {
            await Server.WaitPost(() => SEntMan.System<EnvironmentThemeCoordinatorSystem>().SetActiveTheme("NewArcane"));
            await WaitForClient(() => Themes.ServerEnvironmentTheme.Id == "NewArcane");
            await Server.WaitPost(() => SProtoMan.RemoveString(alternate));
            await Client.WaitPost(() => CProtoMan.RemoveString(alternate));
        }
    }

    [Test]
    public async Task PrototypeReloadReconcilesServerStateAndArchivedPreferencesWithAnOpenTab()
    {
        const string themeId = "EnvironmentThemeNetworkReloadTest";
        const string theme = """
            - type: environmentTheme
              id: EnvironmentThemeNetworkReloadTest
              name: environment-theme-old-arcane
              defaultAirlockTheme: NewArcaneAirlocks
              rules: []
            """;
        await Connect();
        await Server.WaitPost(() =>
        {
            var changed = new Dictionary<Type, HashSet<string>>();
            SProtoMan.LoadString(theme, changed: changed);
            SProtoMan.ReloadPrototypes(changed);
        });
        await Client.WaitPost(() =>
        {
            var changed = new Dictionary<Type, HashSet<string>>();
            CProtoMan.LoadString(theme, changed: changed);
            CProtoMan.ReloadPrototypes(changed);
        });
        await Server.WaitPost(() => SEntMan.System<EnvironmentThemeCoordinatorSystem>().SetActiveTheme(themeId));
        await WaitForClient(() => Themes.ServerEnvironmentTheme.Id == themeId && Themes.EnvironmentTheme.Id == themeId);
        CustomizationTab tab = null!;
        await Client.WaitPost(() =>
        {
            tab = new();
            Client.ResolveDependency<IUserInterfaceManager>().StateRoot.AddChild(tab);
        });
        try
        {
            await Client.WaitAssertion(() =>
            {
                RemoveClientTheme();
                Assert.That(Themes.ServerEnvironmentTheme.Id, Is.EqualTo("NewArcane"));
                Assert.That(Themes.ServerAirlockTheme.Id, Is.EqualTo("NewArcaneAirlocks"));
                Assert.That(Themes.EnvironmentTheme.Id, Is.EqualTo("NewArcane"));
                var loc = Client.ResolveDependency<ILocalizationManager>();
                Assert.That(tab.FindControl<RichTextLabel>("EnvironmentThemePolicyNote").Text,
                    Is.EqualTo(loc.GetString("ui-options-environment-theme-forced", ("theme", loc.GetString("environment-theme-new-arcane")))));
            });
            CheckBox runechat = null!;
            await Client.WaitAssertion(() =>
            {
                var cfg = Client.ResolveDependency<IConfigurationManager>();
                cfg.SetCVar(ArcaneCVars.EnvThemeClientEnvironment, themeId);
                cfg.SetCVar(ArcaneCVars.EnvThemeClientAirlock, "missing-airlock");
                tab.Control.ReloadValues();
                runechat = tab.FindControl<CheckBox>("UseRunechat");
            });
            await Click(runechat);
            await Apply(tab);
            await Client.WaitAssertion(() =>
            {
                var cfg = Client.ResolveDependency<IConfigurationManager>();
                Assert.That(cfg.GetCVar(ArcaneCVars.EnvThemeClientEnvironment), Is.EqualTo(themeId));
                Assert.That(cfg.GetCVar(ArcaneCVars.EnvThemeClientAirlock), Is.EqualTo("missing-airlock"));
                Assert.That(cfg.GetCVar(ArcaneCVars.ChatRunechat), Is.EqualTo(tab.FindControl<CheckBox>("UseRunechat").Pressed));
            });
            await Server.WaitPost(() => SEntMan.System<EnvironmentThemeCoordinatorSystem>().SetActiveTheme("NewArcane"));
            await SetPolicy("personal");
            await WaitForClient(() => Themes.ActivePolicy == EnvironmentThemePolicy.Personal);
            await Client.WaitAssertion(() =>
            {
                var cfg = Client.ResolveDependency<IConfigurationManager>();
                var button = tab.FindControl<OptionDropDown>("EnvironmentThemeDropDown").Button;
                Assert.That(button.SelectedMetadata, Is.EqualTo(themeId));
                Assert.That(button.IsItemDisabled(button.GetIdx(button.SelectedId)), Is.True);
                Assert.That(Themes.EnvironmentTheme.Id, Is.EqualTo("NewArcane"));
                Assert.That(Themes.AirlockTheme.Id, Is.EqualTo("NewArcaneAirlocks"));
                var changed = new Dictionary<Type, HashSet<string>>();
                CProtoMan.LoadString(theme, changed: changed);
                CProtoMan.ReloadPrototypes(changed);
                Assert.That(Themes.EnvironmentTheme.Id, Is.EqualTo(themeId), "Reload must reevaluate archived personal preferences.");
                Assert.That(button.SelectedMetadata, Is.EqualTo(themeId));
                Assert.That(button.IsItemDisabled(button.GetIdx(button.SelectedId)), Is.False);
                RemoveClientTheme();
                Assert.That(button.IsItemDisabled(button.GetIdx(button.SelectedId)), Is.True);
                Assert.That(Themes.EnvironmentTheme.Id, Is.EqualTo("NewArcane"));
                Assert.That(cfg.GetCVar(ArcaneCVars.EnvThemeClientEnvironment), Is.EqualTo(themeId));
            });
        }
        finally
        {
            await Client.WaitPost(() =>
            {
                tab.Orphan();
                tab.Dispose();
                if (CProtoMan.HasIndex<EnvironmentThemePrototype>(themeId))
                    RemoveClientTheme();
            });
            await Server.WaitPost(() =>
            {
                SEntMan.System<EnvironmentThemeCoordinatorSystem>().SetActiveTheme("NewArcane");
                SProtoMan.RemoveString(theme);
            });
        }

        void RemoveClientTheme()
        {
            CProtoMan.RemoveString(theme);
            CProtoMan.ReloadPrototypes(new(), new() { [typeof(EnvironmentThemePrototype)] = [themeId] });
        }
    }

    [Test]
    public async Task CustomizationControlsWorkInTheMainMenuAndRefreshPolicyAndCultureWithoutLosingAChoice()
    {
        await Client.WaitAssertion(() =>
        {
            using var menu = new CustomizationTab();
            Assert.That(menu.FindControl<OptionDropDown>("EnvironmentThemeDropDown").Button.Disabled, Is.True);
            Assert.That(menu.FindControl<OptionDropDown>("AirlockThemeDropDown").Visible, Is.False);
        });
        await Connect();
        CustomizationTab tab = null!;
        CultureInfo previousCulture = null!;
        await Client.WaitPost(() =>
        {
            previousCulture = Client.ResolveDependency<ILocalizationManager>().DefaultCulture
                ?? throw new InvalidOperationException("Client localization must be initialized before testing customization.");
            tab = new();
            Client.ResolveDependency<IUserInterfaceManager>().StateRoot.AddChild(tab);
        });
        try
        {
            await SetPolicy("personal");
            await WaitForClient(() => !tab.FindControl<OptionDropDown>("EnvironmentThemeDropDown").Button.Disabled);
            await Client.WaitAssertion(() =>
            {
                var environment = tab.FindControl<OptionDropDown>("EnvironmentThemeDropDown");
                var airlock = tab.FindControl<OptionDropDown>("AirlockThemeDropDown");
                Assert.That(airlock.Button.Disabled, Is.False);
                Assert.That(tab.FindControl<RichTextLabel>("EnvironmentThemePolicyNote").Visible, Is.False);
            });
            await SelectEnvironmentTheme(tab, "OldArcane");
            await SetPolicy("force");
            await WaitForClient(() => tab.FindControl<OptionDropDown>("EnvironmentThemeDropDown").Button.Disabled);
            await Client.WaitAssertion(() =>
            {
                var loc = Client.ResolveDependency<ILocalizationManager>();
                loc.SetCulture(CultureInfo.GetCultureInfo("ru-RU"));
                tab.ReloadLocalization();
                Assert.That(tab.FindControl<OptionDropDown>("EnvironmentThemeDropDown").Button.SelectedMetadata, Is.EqualTo("OldArcane"));
                Assert.That(tab.FindControl<OptionDropDown>("AirlockThemeDropDown").Button.Disabled, Is.True);
                var note = tab.FindControl<RichTextLabel>("EnvironmentThemePolicyNote");
                Assert.That(note.Visible, Is.True);
                Assert.That(note.Text, Is.EqualTo(loc.GetString("ui-options-environment-theme-forced", ("theme", loc.GetString("environment-theme-new-arcane")))));
                loc.SetCulture(CultureInfo.GetCultureInfo("en-US"));
                tab.ReloadLocalization();
                Assert.That(note.Text, Is.EqualTo(loc.GetString("ui-options-environment-theme-forced", ("theme", loc.GetString("environment-theme-new-arcane")))));
                Assert.That(tab.FindControl<OptionDropDown>("EnvironmentThemeDropDown").Button.SelectedMetadata, Is.EqualTo("OldArcane"));
            });
            await Server.WaitPost(() => SEntMan.System<EnvironmentThemeCoordinatorSystem>().SetActiveTheme("OldArcane"));
            await WaitForClient(() => Themes.ServerEnvironmentTheme.Id == "OldArcane");
            await Client.WaitAssertion(() =>
            {
                var loc = Client.ResolveDependency<ILocalizationManager>();
                Assert.That(tab.FindControl<RichTextLabel>("EnvironmentThemePolicyNote").Text,
                    Is.EqualTo(loc.GetString("ui-options-environment-theme-forced", ("theme", loc.GetString("environment-theme-old-arcane")))));
                tab.Orphan();
            });
            await SetPolicy("personal");
            await WaitForClient(() => Themes.ActivePolicy == EnvironmentThemePolicy.Personal);
            await Client.WaitAssertion(() =>
            {
                Assert.That(tab.FindControl<OptionDropDown>("EnvironmentThemeDropDown").Button.Disabled, Is.True,
                    "Detached controls must unsubscribe from theme state changes.");
                Client.ResolveDependency<IUserInterfaceManager>().StateRoot.AddChild(tab);
                Assert.That(tab.FindControl<OptionDropDown>("EnvironmentThemeDropDown").Button.Disabled, Is.False);
                Assert.That(tab.FindControl<OptionDropDown>("EnvironmentThemeDropDown").Button.SelectedMetadata, Is.EqualTo("OldArcane"));
            });
            await Server.WaitPost(() => SEntMan.System<EnvironmentThemeCoordinatorSystem>().SetActiveTheme("NewArcane"));
            await WaitForClient(() => Themes.ServerEnvironmentTheme.Id == "NewArcane" && Themes.EnvironmentTheme.Id == "NewArcane");
            await Apply(tab);
            await Client.WaitAssertion(() =>
            {
                var cfg = Client.ResolveDependency<IConfigurationManager>();
                Assert.That(cfg.GetCVar(ArcaneCVars.EnvThemeClientEnvironment), Is.EqualTo("OldArcane"));
                Assert.That(Themes.EnvironmentTheme.Id, Is.EqualTo("OldArcane"));
                Assert.That(Themes.AirlockTheme.Id, Is.EqualTo("OldArcaneAirlocks"));
                Assert.That(Themes.ServerEnvironmentTheme.Id, Is.EqualTo("NewArcane"));
            });
        }
        finally
        {
            await Client.WaitPost(() =>
            {
                tab.Orphan();
                tab.Dispose();
                Client.ResolveDependency<ILocalizationManager>().SetCulture(previousCulture);
            });
        }
    }

    [Test]
    public async Task AdminCommandsRequireBothFlagsAndValidateIdsPolicyAndCompletions()
    {
        var name = await Connect();
        await Server.WaitAssertion(() =>
        {
            var player = Session(name)!;
            var host = Server.ResolveDependency<IConsoleHost>();
            var admins = Server.ResolveDependency<IAdminManager>();
            var permissions = Server.ResolveDependency<IConGroupController>();
            foreach (var commandName in new[] { "envtheme_set", "envtheme_policy", "envtheme_vote" })
            {
                var command = host.AvailableCommands[commandName];
                var flags = command.GetType().GetCustomAttributes<AdminCommandAttribute>().Single().Flags;
                Assert.That(flags, Is.EqualTo(AdminFlags.Server | AdminFlags.Round));
                Assert.That(permissions.CanCommand(player, commandName), Is.False);
                Assert.That(command.Description, Is.Not.Empty);
                Assert.That(command.Help, Is.Not.Empty);
            }
            admins.PromoteHost(player);
            var admin = admins.GetAdminData(player)!;
            var hostFlags = admin.Flags;
            try
            {
                foreach (var singleFlag in new[] { AdminFlags.Server, AdminFlags.Round })
                {
                    admin.Flags = singleFlag;
                    foreach (var commandName in new[] { "envtheme_set", "envtheme_policy", "envtheme_vote" })
                        Assert.That(permissions.CanCommand(player, commandName), Is.False, $"{commandName}: {singleFlag} alone");
                }
                admin.Flags = AdminFlags.Server | AdminFlags.Round;
                foreach (var commandName in new[] { "envtheme_set", "envtheme_policy", "envtheme_vote" })
                    Assert.That(permissions.CanCommand(player, commandName), Is.True, commandName);
            }
            finally
            {
                admin.Flags = hostFlags;
            }
            foreach (var commandName in new[] { "envtheme_set", "envtheme_policy", "envtheme_vote" })
                Assert.That(permissions.CanCommand(player, commandName), Is.True);
            var coordinator = SEntMan.System<EnvironmentThemeCoordinatorSystem>();
            var rejectionShell = new Mock<IConsoleShell>();
            rejectionShell.SetupGet(value => value.Player).Returns(player);
            host.AvailableCommands["envtheme_set"].Execute(rejectionShell.Object, "missing-environment", ["missing-environment"]);
            Assert.That(coordinator.ActiveEnvironmentTheme.Id, Is.EqualTo("NewArcane"));
            host.AvailableCommands["envtheme_set"].Execute(rejectionShell.Object, "OldArcane missing-airlock", ["OldArcane", "missing-airlock"]);
            Assert.That(coordinator.ActiveEnvironmentTheme.Id, Is.EqualTo("NewArcane"));
            host.ExecuteCommand("envtheme_set OldArcane OldArcaneAirlocks");
            Assert.That(coordinator.ActiveEnvironmentTheme.Id, Is.EqualTo("OldArcane"));
            host.AvailableCommands["envtheme_set"].Execute(rejectionShell.Object, "NewArcane OldArcaneAirlocks", ["NewArcane", "OldArcaneAirlocks"]);
            Assert.That(coordinator.ActiveEnvironmentTheme.Id, Is.EqualTo("OldArcane"));
            host.AvailableCommands["envtheme_policy"].Execute(rejectionShell.Object, "invalid-policy", ["invalid-policy"]);
            Assert.That(coordinator.ActivePolicy, Is.EqualTo(EnvironmentThemePolicy.Force));
            host.ExecuteCommand("envtheme_policy PeRsOnAl");
            Assert.That(coordinator.ActivePolicy, Is.EqualTo(EnvironmentThemePolicy.Personal));
            rejectionShell.Verify(value => value.WriteError(It.IsAny<string>()), Times.Exactly(4));
            var shell = host.LocalShell;
            Assert.That(host.AvailableCommands["envtheme_set"].GetCompletion(shell, [""]).Options.Select(option => option.Value), Does.Contain("OldArcane"));
            Assert.That(host.AvailableCommands["envtheme_set"].GetCompletion(shell, ["OldArcane", ""]).Options.Select(option => option.Value), Does.Contain("OldArcaneAirlocks"));
            Assert.That(host.AvailableCommands["envtheme_set"].GetCompletion(shell, ["NewArcane", ""]).Options.Select(option => option.Value), Is.EquivalentTo(new[] { "NewArcaneAirlocks" }));
            Assert.That(host.AvailableCommands["envtheme_policy"].GetCompletion(shell, [""]).Options.Select(option => option.Value), Is.EquivalentTo(new[] { "force", "personal" }));
        });
    }

    private async Task Apply(CustomizationTab tab)
    {
        Button apply = null!;
        await Client.WaitAssertion(() =>
        {
            apply = tab.Control.FindControl<Button>("ApplyButton");
            Assert.That(apply.Disabled, Is.False);
        });
        await Click(apply);
    }

    private async Task Click(BaseButton button)
    {
        await Client.WaitPost(() => button.Mode = BaseButton.ActionMode.Press);
        await Client.DoGuiEvent(button, new GUIBoundKeyEventArgs(
            EngineKeyFunctions.UIClick, BoundKeyState.Down, default, default, default, default));
        await Client.DoGuiEvent(button, new GUIBoundKeyEventArgs(
            EngineKeyFunctions.UIClick, BoundKeyState.Up, default, default, default, default));
    }

    private async Task SelectEnvironmentTheme(CustomizationTab tab, string id)
    {
        OptionButton button = null!;
        Button option = null!;
        await Client.WaitAssertion(() =>
        {
            button = tab.FindControl<OptionDropDown>("EnvironmentThemeDropDown").Button;
            var text = Client.ResolveDependency<ILocalizationManager>().GetString(CProtoMan.Index<EnvironmentThemePrototype>(id).Name);
            option = Descendants(button.OptionsScroll).OfType<Button>().Single(value => value.Text == text);
        });
        foreach (var control in new BaseButton[] { button, option })
            await Click(control);
        await Client.WaitAssertion(() =>
        {
            Assert.That(button.SelectedMetadata, Is.EqualTo(id));
            Assert.That(tab.Control.FindControl<Button>("ApplyButton").Disabled, Is.False,
                "The actual selection event must enable Apply without a manual ValueChanged call.");
        });
    }

    private static IEnumerable<Control> Descendants(Control root)
    {
        foreach (var child in root.Children)
        {
            yield return child;
            foreach (var descendant in Descendants(child))
                yield return descendant;
        }
    }

    private EnvironmentThemeSystem Themes => CEntMan.System<EnvironmentThemeSystem>();

    [TestCase("force")]
    [TestCase("personal")]
    public async Task UnknownServerThemeIdsRecoverWhenTheirPrototypesArrive(string policy)
    {
        var environmentId = "EnvironmentThemeLateServer" + policy + "Test";
        var airlockId = environmentId + "Airlocks";
        var environment = $"""
            - type: environmentTheme
              id: {environmentId}
              name: environment-theme-old-arcane
              defaultAirlockTheme: OldArcaneAirlocks
              allowsAlternateAirlockThemes: true
              rules: []
            """;
        var airlock = $"""
            - type: airlockTheme
              id: {airlockId}
              name: airlock-theme-old-arcane
              selectableAsAlternate: true
              airlockRules: []
            """;
        await Connect();
        await SetPolicy(policy);
        await Client.WaitPost(() =>
        {
            var cfg = Client.ResolveDependency<IConfigurationManager>();
            cfg.SetCVar(ArcaneCVars.EnvThemeClientEnvironment, "ServerVote");
            cfg.SetCVar(ArcaneCVars.EnvThemeClientAirlock, "Default");
        });
        await Server.WaitPost(() => SEntMan.System<EnvironmentThemeCoordinatorSystem>().SetActiveTheme("OldArcane"));
        await WaitForClient(() => Themes.ServerEnvironmentTheme.Id == "OldArcane");
        await Server.WaitPost(() =>
        {
            var changed = new Dictionary<Type, HashSet<string>>();
            SProtoMan.LoadString(environment + "\n" + airlock, changed: changed);
            SProtoMan.ReloadPrototypes(changed);
            SEntMan.System<EnvironmentThemeCoordinatorSystem>().SetActiveTheme(environmentId, airlockId);
        });
        await WaitForClient(() => Themes.ServerEnvironmentTheme.Id == "NewArcane");
        await Client.WaitAssertion(() =>
        {
            Assert.That(Themes.EnvironmentTheme.Id, Is.EqualTo("NewArcane"));
            var changed = new Dictionary<Type, HashSet<string>>();
            CProtoMan.LoadString(environment, changed: changed);
            CProtoMan.ReloadPrototypes(changed);
            Assert.That(Themes.ServerEnvironmentTheme.Id, Is.EqualTo(environmentId));
            Assert.That(Themes.ServerAirlockTheme.Id, Is.EqualTo("OldArcaneAirlocks"));
            changed.Clear();
            CProtoMan.LoadString(airlock, changed: changed);
            CProtoMan.ReloadPrototypes(changed);
            Assert.That(Themes.ServerAirlockTheme.Id, Is.EqualTo(airlockId));
            Assert.That(Themes.EnvironmentTheme, Is.EqualTo(Themes.ServerEnvironmentTheme));
            Assert.That(Themes.AirlockTheme, Is.EqualTo(Themes.ServerAirlockTheme));
        });
        var removed = new Dictionary<Type, HashSet<string>>
        {
            [typeof(EnvironmentThemePrototype)] = [environmentId],
            [typeof(AirlockThemePrototype)] = [airlockId],
        };
        await Server.WaitPost(() =>
        {
            SEntMan.System<EnvironmentThemeCoordinatorSystem>().SetActiveTheme("NewArcane");
            SProtoMan.RemoveString(environment + "\n" + airlock);
            SProtoMan.ReloadPrototypes(new(), removed);
        });
        await Client.WaitPost(() =>
        {
            CProtoMan.RemoveString(environment + "\n" + airlock);
            CProtoMan.ReloadPrototypes(new(), removed);
        });
    }

    [Test]
    public async Task OptionsOpenedBeforeConnectingFollowPolicyAcrossReconnects()
    {
        CustomizationTab tab = null!;
        DefaultWindow window = null!;
        await Client.WaitAssertion(() =>
        {
            Assert.That(CEntMan.TrySystem<EnvironmentThemeSystem>(out _), Is.False);
            window = new();
            tab = new();
            window.AddChild(tab);
            window.OpenCentered();
            Assert.That(tab.FindControl<OptionDropDown>("EnvironmentThemeDropDown").Button.Disabled, Is.True);
        });
        try
        {
            await SetPolicy("personal");
            var name = await Connect();
            await WaitForClient(() => !tab.FindControl<OptionDropDown>("EnvironmentThemeDropDown").Button.Disabled);
            await SetPolicy("force");
            await WaitForClient(() => tab.FindControl<OptionDropDown>("EnvironmentThemeDropDown").Button.Disabled);
            await Client.WaitPost(() => Client.ResolveDependency<IClientNetManager>().ClientDisconnect("Options reconnect regression"));
            await Pair.ReallyBeIdle(3);
            await Client.WaitAssertion(() =>
            {
                Assert.That(tab.IsInsideTree, Is.True);
                Assert.That(tab.FindControl<OptionDropDown>("EnvironmentThemeDropDown").Button.Disabled, Is.True);
            });
            await SetPolicy("personal");
            await Connect(name: name);
            await WaitForClient(() => !tab.FindControl<OptionDropDown>("EnvironmentThemeDropDown").Button.Disabled);
            await Client.WaitAssertion(() =>
            {
                tab.Orphan();
                window.AddChild(tab);
            });
            await SetPolicy("force");
            await WaitForClient(() => tab.FindControl<OptionDropDown>("EnvironmentThemeDropDown").Button.Disabled);
        }
        finally
        {
            await Client.WaitPost(() => window.Dispose());
        }
    }

    private ICommonSession? Session(string name) => Server.ResolveDependency<IPlayerManager>().Sessions.FirstOrDefault(session => session.Name == name);

    private Task SetPolicy(string policy) => Server.WaitPost(() => Server.ResolveDependency<IConfigurationManager>().SetCVar(ArcaneCVars.EnvThemePolicy, policy));

    private async Task<string> Connect(SessionStatus status = SessionStatus.InGame, string? name = null)
    {
        name ??= "envtheme_" + Guid.NewGuid().ToString("N")[..10];
        Client.SetConnectTarget(Server);
        await Client.WaitPost(() =>
        {
            var client = Client.ResolveDependency<IBaseClient>();
            var previous = client.PlayerNameOverride;
            client.PlayerNameOverride = name;
            try
            {
                client.ConnectToServer("localhost", 0);
            }
            finally
            {
                client.PlayerNameOverride = previous;
            }
        });
        await WaitForServer(() => Session(name)?.Status == status);
        await Pair.ReallyBeIdle(5);
        return name;
    }

    private Task WaitForClient(Func<bool> condition) => PumpUntil(condition, true);
    private Task WaitForServer(Func<bool> condition) => PumpUntil(condition, false);

    private async Task PumpUntil(Func<bool> condition, bool client)
    {
        for (var i = 0; i < 200; i++)
        {
            await Pair.ReallyBeIdle(2);
            var done = false;
            if (client)
                await Client.WaitPost(() => done = condition());
            else
                await Server.WaitPost(() => done = condition());
            if (done)
                return;
        }
        Assert.Fail("Environment theme network state did not converge.");
    }
}
