#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using Content.Arcane.Client.EnvironmentThemes;
using Content.Arcane.Client.Options.UI;
using Content.Arcane.Client.Options.UI.Tabs;
using Content.Arcane.Common.CCVar;
using Content.Arcane.Server.EnvironmentThemes;
using Content.Arcane.Shared.EnvironmentThemes;
using Content.Client.Options.UI;
using Content.Client.Options.UI.Tabs;
using Content.Goobstation.Common.CCVar;
using Content.IntegrationTests.Fixtures;
using Content.Server.Administration;
using Content.Server.Administration.Managers;
using Content.Server.GameTicking;
using Content.Server.Maps;
using Content.Server.Voting;
using Content.Shared.Administration;
using Content.Shared.CCVar;
using Content.Shared.GameTicking;
using Content.Shared.Voting;
using Moq;
using NUnit.Framework.Interfaces;
using Robust.Client;
using Robust.Client.Console;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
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
        await Client.WaitPost(() =>
        {
            var cfg = Client.ResolveDependency<IConfigurationManager>();
            cfg.SetCVar(ArcaneCVars.EnvThemeClientEnvironment, ArcaneCVars.EnvThemeClientEnvironment.DefaultValue);
            cfg.SetCVar(ArcaneCVars.EnvThemeClientAirlock, ArcaneCVars.EnvThemeClientAirlock.DefaultValue);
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
            Assert.That(Client.ResolveDependency<IConsoleHost>().AvailableCommands.ContainsKey("envtheme_preview"), Is.False);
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
                using var window = new OptionsMenu();
                var tab = GetGraphicsTab(window);
                Assert.That(GetThemeOptions(tab).FindControl<OptionDropDown>("AirlockThemeDropDown").Visible, Is.True);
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
        GraphicsTab tab = null!;
        OptionsMenu window = null!;
        await Client.WaitPost(() =>
        {
            window = new();
            tab = GetGraphicsTab(window);
            window.OpenCentered();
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
                Assert.That(GetThemeOptions(tab).FindControl<RichTextLabel>("EnvironmentThemePolicyNote").Text,
                    Is.EqualTo(loc.GetString("ui-options-environment-theme-forced", ("theme", loc.GetString("environment-theme-new-arcane")))));
            });
            CheckBox vSync = null!;
            await Client.WaitAssertion(() =>
            {
                var cfg = Client.ResolveDependency<IConfigurationManager>();
                cfg.SetCVar(ArcaneCVars.EnvThemeClientEnvironment, themeId);
                cfg.SetCVar(ArcaneCVars.EnvThemeClientAirlock, "missing-airlock");
                tab.Control.ReloadValues();
                vSync = tab.FindControl<CheckBox>("VSyncCheckBox");
            });
            await Click(vSync);
            await Apply(tab);
            await Client.WaitAssertion(() =>
            {
                var cfg = Client.ResolveDependency<IConfigurationManager>();
                Assert.That(cfg.GetCVar(ArcaneCVars.EnvThemeClientEnvironment), Is.EqualTo(themeId));
                Assert.That(cfg.GetCVar(ArcaneCVars.EnvThemeClientAirlock), Is.EqualTo("missing-airlock"));
                Assert.That(cfg.GetCVar(Robust.Shared.CVars.DisplayVSync), Is.EqualTo(tab.FindControl<CheckBox>("VSyncCheckBox").Pressed));
            });
            await Server.WaitPost(() => SEntMan.System<EnvironmentThemeCoordinatorSystem>().SetActiveTheme("NewArcane"));
            await SetPolicy("personal");
            await WaitForClient(() => Themes.ActivePolicy == EnvironmentThemePolicy.Personal);
            await Client.WaitAssertion(() =>
            {
                var cfg = Client.ResolveDependency<IConfigurationManager>();
                var button = GetThemeOptions(tab).FindControl<OptionDropDown>("EnvironmentThemeDropDown").Button;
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
                window.Dispose();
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
    public async Task GraphicsControlsWorkInTheMainMenuAndRefreshPolicyAndCultureWithoutLosingAChoice()
    {
        await Client.WaitAssertion(() =>
        {
            using var menu = new OptionsMenu();
            var graphics = GetGraphicsTab(menu);
            Assert.That(Descendants(graphics).OfType<EnvironmentThemeOptions>().Count(), Is.EqualTo(1));
            Assert.That(Descendants(menu.Tabs.Children.OfType<CustomizationTab>().Single()).OfType<EnvironmentThemeOptions>(), Is.Empty);
            Assert.That(GetThemeOptions(graphics).FindControl<OptionDropDown>("EnvironmentThemeDropDown").Button.Disabled, Is.True);
            Assert.That(GetThemeOptions(graphics).FindControl<OptionDropDown>("EnvironmentThemeDropDown").Button.SelectedMetadata, Is.EqualTo("ServerVote"));
            Assert.That(GetThemeOptions(graphics).FindControl<OptionDropDown>("AirlockThemeDropDown").Visible, Is.False);
        });
        await Connect();
        GraphicsTab tab = null!;
        OptionsMenu window = null!;
        CultureInfo previousCulture = null!;
        await Client.WaitPost(() =>
        {
            previousCulture = Client.ResolveDependency<ILocalizationManager>().DefaultCulture
                ?? throw new InvalidOperationException("Client localization must be initialized before testing customization.");
            window = new();
            tab = GetGraphicsTab(window);
            window.OpenCentered();
        });
        try
        {
            await SetPolicy("personal");
            await WaitForClient(() => !GetThemeOptions(tab).FindControl<OptionDropDown>("EnvironmentThemeDropDown").Button.Disabled);
            await Client.WaitAssertion(() =>
            {
                var environment = GetThemeOptions(tab).FindControl<OptionDropDown>("EnvironmentThemeDropDown");
                var airlock = GetThemeOptions(tab).FindControl<OptionDropDown>("AirlockThemeDropDown");
                Assert.That(airlock.Button.Disabled, Is.True, "The server's native environment does not allow alternate airlocks.");
                Assert.That(GetThemeOptions(tab).FindControl<RichTextLabel>("EnvironmentThemePolicyNote").Visible, Is.True);
                Assert.That(GetThemeOptions(tab).FindControl<RichTextLabel>("EnvironmentThemePolicyNote").Text,
                    Is.EqualTo(Client.ResolveDependency<ILocalizationManager>().GetString("ui-options-environment-theme-server-policy")));
            });
            await SelectEnvironmentTheme(tab, "OldArcane");
            await SetPolicy("force");
            await WaitForClient(() => GetThemeOptions(tab).FindControl<OptionDropDown>("EnvironmentThemeDropDown").Button.Disabled);
            await Client.WaitAssertion(() =>
            {
                var loc = Client.ResolveDependency<ILocalizationManager>();
                loc.SetCulture(CultureInfo.GetCultureInfo("ru-RU"));
                window.ReloadLocalization();
                AssertEnvironmentChoices(tab, "Server", "Новый", "Старый");
                Assert.That(GetThemeOptions(tab).FindControl<OptionDropDown>("EnvironmentThemeDropDown").Button.SelectedMetadata, Is.EqualTo("OldArcane"));
                Assert.That(GetThemeOptions(tab).FindControl<OptionDropDown>("AirlockThemeDropDown").Button.Disabled, Is.True);
                var note = GetThemeOptions(tab).FindControl<RichTextLabel>("EnvironmentThemePolicyNote");
                Assert.That(note.Visible, Is.True);
                Assert.That(note.Text, Is.EqualTo(loc.GetString("ui-options-environment-theme-forced", ("theme", loc.GetString("environment-theme-new-arcane")))));
                loc.SetCulture(CultureInfo.GetCultureInfo("en-US"));
                window.ReloadLocalization();
                AssertEnvironmentChoices(tab, "Server", "New", "Old");
                Assert.That(note.Text, Is.EqualTo(loc.GetString("ui-options-environment-theme-forced", ("theme", loc.GetString("environment-theme-new-arcane")))));
                Assert.That(GetThemeOptions(tab).FindControl<OptionDropDown>("EnvironmentThemeDropDown").Button.SelectedMetadata, Is.EqualTo("OldArcane"));
            });
            await Server.WaitPost(() => SEntMan.System<EnvironmentThemeCoordinatorSystem>().SetActiveTheme("OldArcane"));
            await WaitForClient(() => Themes.ServerEnvironmentTheme.Id == "OldArcane");
            await Client.WaitAssertion(() =>
            {
                var loc = Client.ResolveDependency<ILocalizationManager>();
                Assert.That(GetThemeOptions(tab).FindControl<RichTextLabel>("EnvironmentThemePolicyNote").Text,
                    Is.EqualTo(loc.GetString("ui-options-environment-theme-forced", ("theme", loc.GetString("environment-theme-old-arcane")))));
                tab.Orphan();
            });
            await SetPolicy("personal");
            await WaitForClient(() => Themes.ActivePolicy == EnvironmentThemePolicy.Personal);
            await Client.WaitAssertion(() =>
            {
                Assert.That(GetThemeOptions(tab).FindControl<OptionDropDown>("EnvironmentThemeDropDown").Button.Disabled, Is.True,
                    "Detached controls must unsubscribe from theme state changes.");
                Client.ResolveDependency<IUserInterfaceManager>().StateRoot.AddChild(tab);
                Assert.That(GetThemeOptions(tab).FindControl<OptionDropDown>("EnvironmentThemeDropDown").Button.Disabled, Is.False);
                Assert.That(GetThemeOptions(tab).FindControl<OptionDropDown>("EnvironmentThemeDropDown").Button.SelectedMetadata, Is.EqualTo("OldArcane"));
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
                window.Dispose();
                Client.ResolveDependency<ILocalizationManager>().SetCulture(previousCulture);
            });
        }
    }

    [Test]
    public async Task ForcedGraphicsDefaultsAndExternalSettingsPreserveTheUsersChoice()
    {
        await Connect();
        await SetPolicy("personal");
        await WaitForClient(() => Themes.ActivePolicy == EnvironmentThemePolicy.Personal);
        OptionsMenu window = null!;
        GraphicsTab tab = null!;
        Button reset = null!;
        await Client.WaitPost(() =>
        {
            var cfg = Client.ResolveDependency<IConfigurationManager>();
            cfg.SetCVar(ArcaneCVars.EnvThemeClientEnvironment, "OldArcane");
            cfg.SetCVar(ArcaneCVars.EnvThemeClientAirlock, "OldArcaneAirlocks");
            cfg.SetCVar(CCVars.HudFpsCounterVisible, !CCVars.HudFpsCounterVisible.DefaultValue);
            window = new();
            tab = GetGraphicsTab(window);
            window.OpenCentered();
            reset = tab.Control.FindControl<Button>("DefaultButton");
        });
        try
        {
            await SelectEnvironmentTheme(tab, "NewArcane");
            await SetPolicy("force");
            await WaitForClient(() => GetThemeOptions(tab).FindControl<OptionDropDown>("EnvironmentThemeDropDown").Button.Disabled);
            await Client.WaitAssertion(() => Assert.That(tab.Control.FindControl<Button>("ApplyButton").Disabled, Is.True,
                "Blocked personal changes must not enable the shared Apply button."));
            await Click(reset);
            await Apply(tab);
            await Client.WaitAssertion(() =>
            {
                var cfg = Client.ResolveDependency<IConfigurationManager>();
                Assert.That(cfg.GetCVar(CCVars.HudFpsCounterVisible), Is.EqualTo(CCVars.HudFpsCounterVisible.DefaultValue),
                    "Shared Default and Apply must still work for other graphics options.");
                Assert.That(cfg.GetCVar(ArcaneCVars.EnvThemeClientEnvironment), Is.EqualTo("OldArcane"));
                Assert.That(cfg.GetCVar(ArcaneCVars.EnvThemeClientAirlock), Is.EqualTo("OldArcaneAirlocks"));
                Assert.That(GetThemeOptions(tab).FindControl<OptionDropDown>("EnvironmentThemeDropDown").Button.SelectedMetadata,
                    Is.EqualTo("NewArcane"));
            });
            await SetPolicy("personal");
            await WaitForClient(() => !GetThemeOptions(tab).FindControl<OptionDropDown>("EnvironmentThemeDropDown").Button.Disabled);
            await Apply(tab);
            await Client.WaitAssertion(() =>
            {
                var cfg = Client.ResolveDependency<IConfigurationManager>();
                Assert.That(cfg.GetCVar(ArcaneCVars.EnvThemeClientEnvironment), Is.EqualTo("NewArcane"));
                Assert.That(cfg.GetCVar(ArcaneCVars.EnvThemeClientAirlock), Is.EqualTo("OldArcaneAirlocks"));
            });

            await SelectEnvironmentTheme(tab, "OldArcane");
            await Client.WaitAssertion(() =>
            {
                Client.ResolveDependency<IConfigurationManager>().SetCVar(ArcaneCVars.EnvThemeClientEnvironment, "OldArcane");
                Assert.That(tab.Control.FindControl<Button>("ApplyButton").Disabled, Is.True);
            });
            await SelectEnvironmentTheme(tab, "NewArcane");
            await Apply(tab);
            await Client.WaitAssertion(() =>
            {
                var cfg = Client.ResolveDependency<IConfigurationManager>();
                Assert.That(cfg.GetCVar(ArcaneCVars.EnvThemeClientEnvironment), Is.EqualTo("NewArcane"));
                Assert.That(Themes.EnvironmentTheme.Id, Is.EqualTo("NewArcane"));
            });
        }
        finally
        {
            await Client.WaitPost(() => window.Dispose());
        }
    }

    [Test]
    public async Task AirlockChoicesFollowTheUnappliedEnvironmentWithoutErasingTheSavedAlternate()
    {
        const string alternate = """
            - type: airlockTheme
              id: EnvironmentThemeGraphicsAirlocksTest
              name: airlock-theme-new-arcane
              selectableAsAlternate: true
              airlockRules: []
            """;
        await Connect();
        await SetPolicy("personal");
        await WaitForClient(() => Themes.ActivePolicy == EnvironmentThemePolicy.Personal);
        OptionsMenu window = null!;
        GraphicsTab tab = null!;
        OptionDropDown airlock = null!;
        await Client.WaitPost(() =>
        {
            var changed = new Dictionary<Type, HashSet<string>>();
            CProtoMan.LoadString(alternate, changed: changed);
            CProtoMan.ReloadPrototypes(changed);
            var cfg = Client.ResolveDependency<IConfigurationManager>();
            cfg.SetCVar(ArcaneCVars.EnvThemeClientEnvironment, "OldArcane");
            cfg.SetCVar(ArcaneCVars.EnvThemeClientAirlock, "EnvironmentThemeGraphicsAirlocksTest");
            window = new();
            tab = GetGraphicsTab(window);
            window.OpenCentered();
            airlock = GetThemeOptions(tab).FindControl<OptionDropDown>("AirlockThemeDropDown");
        });
        try
        {
            await Client.WaitAssertion(() =>
            {
                Assert.That(airlock.Visible, Is.True);
                Assert.That(airlock.Button.Disabled, Is.False);
            });
            await SelectEnvironmentTheme(tab, "NewArcane");
            await Client.WaitAssertion(() => Assert.That(airlock.Button.Disabled, Is.True));
            await Apply(tab);
            await Client.WaitAssertion(() => Assert.That(Client.ResolveDependency<IConfigurationManager>()
                .GetCVar(ArcaneCVars.EnvThemeClientAirlock), Is.EqualTo("EnvironmentThemeGraphicsAirlocksTest")));
            await SelectEnvironmentTheme(tab, "OldArcane");
            await Client.WaitAssertion(() =>
            {
                Assert.That(airlock.Button.Disabled, Is.False);
                Assert.That(airlock.Button.SelectedMetadata, Is.EqualTo("EnvironmentThemeGraphicsAirlocksTest"));
            });
            await Apply(tab);
            await Client.WaitAssertion(() => Assert.That(Themes.AirlockTheme.Id, Is.EqualTo("EnvironmentThemeGraphicsAirlocksTest")));
            await SelectEnvironmentTheme(tab, "ServerVote");
            await Client.WaitAssertion(() => Assert.That(airlock.Button.Disabled, Is.True));
            await Server.WaitPost(() => SEntMan.System<EnvironmentThemeCoordinatorSystem>().SetActiveTheme("OldArcane"));
            await WaitForClient(() => !airlock.Button.Disabled);
            await Client.WaitAssertion(() => Assert.That(airlock.Button.SelectedMetadata, Is.EqualTo("EnvironmentThemeGraphicsAirlocksTest")));
        }
        finally
        {
            await Client.WaitPost(() =>
            {
                window.Dispose();
                var cfg = Client.ResolveDependency<IConfigurationManager>();
                cfg.SetCVar(ArcaneCVars.EnvThemeClientAirlock, "Default");
                CProtoMan.RemoveString(alternate);
                CProtoMan.ReloadPrototypes(new(), new() { [typeof(AirlockThemePrototype)] = ["EnvironmentThemeGraphicsAirlocksTest"] });
            });
        }
    }

    [Test]
    public async Task AdminCommandsRequireBothFlagsAndValidateFriendlyInputsAndCompletions()
    {
        var name = await Connect();
        await Server.WaitAssertion(() =>
        {
            var player = Session(name)!;
            var host = Server.ResolveDependency<IConsoleHost>();
            var admins = Server.ResolveDependency<IAdminManager>();
            var permissions = Server.ResolveDependency<IConGroupController>();
            foreach (var commandName in new[] { "themeset", "themeforce", "themevote" })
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
                    foreach (var commandName in new[] { "themeset", "themeforce", "themevote" })
                        Assert.That(permissions.CanCommand(player, commandName), Is.False, $"{commandName}: {singleFlag} alone");
                }
                admin.Flags = AdminFlags.Server | AdminFlags.Round;
                foreach (var commandName in new[] { "themeset", "themeforce", "themevote" })
                    Assert.That(permissions.CanCommand(player, commandName), Is.True, commandName);
            }
            finally
            {
                admin.Flags = hostFlags;
            }
            foreach (var commandName in new[] { "themeset", "themeforce", "themevote" })
                Assert.That(permissions.CanCommand(player, commandName), Is.True);
            var coordinator = SEntMan.System<EnvironmentThemeCoordinatorSystem>();
            var rejectionShell = new Mock<IConsoleShell>();
            rejectionShell.SetupGet(value => value.Player).Returns(player);
            host.AvailableCommands["themeset"].Execute(rejectionShell.Object, "missing-environment", ["missing-environment"]);
            Assert.That(coordinator.ActiveEnvironmentTheme.Id, Is.EqualTo("NewArcane"));
            host.AvailableCommands["themeset"].Execute(rejectionShell.Object, "old extra", ["old", "extra"]);
            Assert.That(coordinator.ActiveEnvironmentTheme.Id, Is.EqualTo("NewArcane"));
            host.ExecuteCommand("themeset old");
            Assert.That(coordinator.ActiveEnvironmentTheme.Id, Is.EqualTo("OldArcane"));
            host.AvailableCommands["themeset"].Execute(rejectionShell.Object, "NewArcane", ["NewArcane"]);
            Assert.That(coordinator.ActiveEnvironmentTheme.Id, Is.EqualTo("OldArcane"));
            host.AvailableCommands["themeforce"].Execute(rejectionShell.Object, "invalid-policy", ["invalid-policy"]);
            Assert.That(coordinator.ActivePolicy, Is.EqualTo(EnvironmentThemePolicy.Force));
            host.ExecuteCommand("themeforce FaLsE");
            Assert.That(coordinator.ActivePolicy, Is.EqualTo(EnvironmentThemePolicy.Personal));
            rejectionShell.Verify(value => value.WriteError(It.IsAny<string>()), Times.Exactly(4));
            var shell = host.LocalShell;
            Assert.That(host.AvailableCommands["themeset"].GetCompletion(shell, [""]).Options.Select(option => option.Value), Is.EquivalentTo(new[] { "new", "old" }));
            Assert.That(host.AvailableCommands["themeset"].GetCompletion(shell, ["old", ""]).Options, Is.Empty);
            Assert.That(host.AvailableCommands["themeforce"].GetCompletion(shell, [""]).Options.Select(option => option.Value), Is.EquivalentTo(new[] { "true", "false" }));
            host.ExecuteCommand("themeset NeW");
            Assert.That(coordinator.ActiveEnvironmentTheme.Id, Is.EqualTo("NewArcane"));
            host.ExecuteCommand("themeforce TRUE");
            Assert.That(coordinator.ActivePolicy, Is.EqualTo(EnvironmentThemePolicy.Force));
            foreach (var legacy in new[] { "envtheme_set", "envtheme_policy", "envtheme_vote" })
                Assert.That(host.AvailableCommands.ContainsKey(legacy), Is.False);
        });
    }

    [TestCase(false, true)]
    [TestCase(true, false)]
    public async Task MapVoteMenuTracksLobbyAvailabilityForPlayersAndModerators(bool moderator, bool restart)
    {
        var name = await Connect();
        await Server.WaitAssertion(() =>
        {
            var cfg = Server.ResolveDependency<IConfigurationManager>();
            cfg.SetCVar(CCVars.VoteEnabled, true);
            cfg.SetCVar(CCVars.VoteMapEnabled, true);
            cfg.SetCVar(CCVars.VotePresetEnabled, false);
            Server.ResolveDependency<IGameMapManager>().SelectMap(PoolSettings.Map);
            cfg.SetCVar(CCVars.GameMap, string.Empty);
            if (moderator)
            {
                var admins = Server.ResolveDependency<IAdminManager>();
                admins.PromoteHost(Session(name)!);
                admins.GetAdminData(Session(name)!)!.Flags = AdminFlags.Moderator;
            }
            var manager = Server.ResolveDependency<Content.Server.Voting.Managers.IVoteManager>();
            Assert.That(manager.CanCallVote(Session(name)!, StandardVoteType.Map), Is.True);
            Assert.That(manager.CanCallVote(Session(name)!, StandardVoteType.Preset), Is.EqualTo(moderator),
                "Moderators still bypass ordinary vote configuration restrictions while the lobby is open.");
        });
        await WaitForClient(() =>
        {
            var menu = Client.ResolveDependency<Content.Client.Voting.IVoteManager>();
            return menu.CanCallVote && menu.CanCallStandardVote(StandardVoteType.Map, out _)
                && menu.CanCallStandardVote(StandardVoteType.Preset, out _) == moderator;
        });
        await Server.WaitAssertion(() =>
        {
            var ticker = SEntMan.System<ServerGameTicker>();
            Assert.That(ticker.DelayStart(SGameTiming.CurTime + TimeSpan.FromSeconds(10) - ticker.LobbyRoundStartTime!.Value), Is.True);
            var manager = Server.ResolveDependency<Content.Server.Voting.Managers.IVoteManager>();
            Assert.That(manager.CanCallVote(Session(name)!, StandardVoteType.Map), Is.False);
            Assert.That(manager.CanCallVote(Session(name)!, StandardVoteType.Preset), Is.False);
        });
        await WaitForClient(() =>
        {
            var menu = Client.ResolveDependency<Content.Client.Voting.IVoteManager>();
            return menu.CanCallVote && !menu.CanCallStandardVote(StandardVoteType.Map, out _)
                && !menu.CanCallStandardVote(StandardVoteType.Preset, out _);
        });
        await Server.WaitAssertion(() =>
        {
            var ticker = SEntMan.System<ServerGameTicker>();
            if (restart)
                ticker.RestartRound();
            else
            {
                ticker.Paused = false;
                ticker.SetGamePreset("sandbox");
                ticker.StartRound(force: true);
            }
            Assert.That(ticker.RunLevel, Is.EqualTo(restart ? GameRunLevel.PreRoundLobby : GameRunLevel.InRound));
            Assert.That(Server.ResolveDependency<Content.Server.Voting.Managers.IVoteManager>().CanCallVote(Session(name)!, StandardVoteType.Map), Is.EqualTo(restart));
        });
        await WaitForClient(() => Client.ResolveDependency<Content.Client.Voting.IVoteManager>().CanCallStandardVote(StandardVoteType.Map, out _) == restart);
    }

    [Test]
    public async Task ServerMapBallotLeavesPresetAvailableInTheLobbyMenu()
    {
        var name = await Connect();
        IVoteHandle map = null!;
        await Server.WaitAssertion(() =>
        {
            var cfg = Server.ResolveDependency<IConfigurationManager>();
            cfg.SetCVar(CCVars.VoteEnabled, true);
            cfg.SetCVar(CCVars.VoteMapEnabled, true);
            cfg.SetCVar(CCVars.VotePresetEnabled, true);
            cfg.SetCVar(CCVars.VoteRestartEnabled, true);
            cfg.SetCVar(CCVars.GameMap, string.Empty);
            cfg.SetCVar(CCVars.VoteTimerMap, 120);
            cfg.SetCVar(CCVars.VoteTimerAlone, 30);
            cfg.SetCVar(CCVars.VoteTimerPreset, 30);

            var manager = Server.ResolveDependency<Content.Server.Voting.Managers.IVoteManager>();
            manager.CreateStandardVote(null, StandardVoteType.Map);
            map = manager.ActiveVotes.Single();
            var session = Session(name)!;
            var ticker = SEntMan.System<ServerGameTicker>();
            var start = ticker.LobbyRoundStartTime!.Value;
            var tooLate = SGameTiming.CurTime + ticker.RoundPreloadTime + TimeSpan.FromSeconds(10);
            Assert.That(ticker.DelayStart(tooLate - start), Is.True);
            Assert.That(manager.CanCallVote(session, StandardVoteType.Preset), Is.False,
                "The full preset timer must fit before preload.");
            Assert.That(ticker.DelayStart(start - tooLate), Is.True);
            Assert.That(manager.CanCallVote(session, StandardVoteType.Preset), Is.True);
            Assert.That(manager.CanCallVote(session, StandardVoteType.Restart), Is.False);
            cfg.SetCVar(CCVars.VotePresetEnabled, false);
            Assert.That(manager.CanCallVote(session, StandardVoteType.Preset), Is.False);
            cfg.SetCVar(CCVars.VotePresetEnabled, true);
        });
        await WaitForClient(() =>
        {
            var menu = Client.ResolveDependency<Content.Client.Voting.IVoteManager>();
            return menu.CanCallVote && menu.CanCallStandardVote(StandardVoteType.Preset, out _)
                && !menu.CanCallStandardVote(StandardVoteType.Map, out _)
                && !menu.CanCallStandardVote(StandardVoteType.Restart, out _);
        });

        await Client.WaitPost(() => Client.ResolveDependency<IClientConsoleHost>().LocalShell.RemoteExecuteCommand("createvote Preset"));
        await WaitForServer(() => Server.ResolveDependency<Content.Server.Voting.Managers.IVoteManager>().ActiveVotes.Count() == 2);
        await Server.WaitAssertion(() =>
        {
            var manager = Server.ResolveDependency<Content.Server.Voting.Managers.IVoteManager>();
            var preset = manager.ActiveVotes.Single(vote => vote != map);
            Assert.That(preset.VotesPerOption.Keys, Is.All.InstanceOf<string>());
            Assert.That(map.Finished, Is.False);
            Assert.That(manager.CanCallVote(Session(name)!, StandardVoteType.Preset), Is.False);
            manager.CreateStandardVote(null, StandardVoteType.Preset);
            Assert.That(manager.ActiveVotes.Count(), Is.EqualTo(2), "Even the server cannot create a duplicate preset ballot.");

            var ticker = SEntMan.System<ServerGameTicker>();
            var currentPreset = ticker.Preset;
            var deadline = SGameTiming.CurTime + ticker.RoundPreloadTime;
            Assert.That(ticker.DelayStart(deadline - ticker.LobbyRoundStartTime!.Value), Is.True);
            manager.Update();
            Assert.That(preset.Cancelled, Is.True);
            Assert.That(ticker.Preset, Is.SameAs(currentPreset));
        });
        await WaitForClient(() => !Client.ResolveDependency<Content.Client.Voting.IVoteManager>().CanCallStandardVote(StandardVoteType.Preset, out _));
    }

    private static GraphicsTab GetGraphicsTab(OptionsMenu menu) => menu.Tabs.Children.OfType<GraphicsTab>().Single();

    private static EnvironmentThemeOptions GetThemeOptions(GraphicsTab tab) => tab.AdditionalOptions.Children.OfType<EnvironmentThemeOptions>().Single();

    private static void AssertEnvironmentChoices(GraphicsTab tab, params string[] labels)
    {
        var button = GetThemeOptions(tab).FindControl<OptionDropDown>("EnvironmentThemeDropDown").Button;
        var ids = Enumerable.Range(0, button.ItemCount).Select(button.GetItemMetadata).ToArray();
        var actual = Descendants(button.OptionsScroll).OfType<Button>().Select(option => option.Text).ToArray();
        Assert.That(actual, Has.Length.EqualTo(ids.Length));
        // Other fixtures add prototypes globally; keep checking the three shipped choices by ID.
        var shipped = Enumerable.Range(0, ids.Length)
            .Where(index => ids[index] is "ServerVote" or "NewArcane" or "OldArcane").ToArray();
        Assert.That(shipped.Select(index => ids[index]), Is.EqualTo(new[] { "ServerVote", "NewArcane", "OldArcane" }));
        Assert.That(shipped.Select(index => actual[index]), Is.EqualTo(labels));
    }

    private async Task Apply(GraphicsTab tab)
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

    private async Task SelectEnvironmentTheme(GraphicsTab tab, string id)
    {
        OptionButton button = null!;
        Button option = null!;
        await Client.WaitAssertion(() =>
        {
            button = GetThemeOptions(tab).FindControl<OptionDropDown>("EnvironmentThemeDropDown").Button;
            var index = Enumerable.Range(0, button.ItemCount).Single(value => Equals(button.GetItemMetadata(value), id));
            var items = Descendants(button.OptionsScroll).OfType<BoxContainer>()
                .Single(box => box.ChildCount == button.ItemCount && box.Children.All(child => child is Button));
            option = (Button) items.Children.ElementAt(index);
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
        GraphicsTab tab = null!;
        OptionsMenu window = null!;
        await Client.WaitAssertion(() =>
        {
            Assert.That(CEntMan.TrySystem<EnvironmentThemeSystem>(out _), Is.False);
            window = new();
            tab = GetGraphicsTab(window);
            window.OpenCentered();
            Assert.That(GetThemeOptions(tab).FindControl<OptionDropDown>("EnvironmentThemeDropDown").Button.Disabled, Is.True);
        });
        try
        {
            await SetPolicy("personal");
            var name = await Connect();
            await WaitForClient(() => !GetThemeOptions(tab).FindControl<OptionDropDown>("EnvironmentThemeDropDown").Button.Disabled);
            await SetPolicy("force");
            await WaitForClient(() => GetThemeOptions(tab).FindControl<OptionDropDown>("EnvironmentThemeDropDown").Button.Disabled);
            await Client.WaitPost(() => Client.ResolveDependency<IClientNetManager>().ClientDisconnect("Options reconnect regression"));
            await Pair.ReallyBeIdle(3);
            await Client.WaitAssertion(() =>
            {
                Assert.That(tab.IsInsideTree, Is.True);
                Assert.That(GetThemeOptions(tab).FindControl<OptionDropDown>("EnvironmentThemeDropDown").Button.Disabled, Is.True);
            });
            await SetPolicy("personal");
            await Connect(name: name);
            await WaitForClient(() => !GetThemeOptions(tab).FindControl<OptionDropDown>("EnvironmentThemeDropDown").Button.Disabled);
            await Client.WaitAssertion(() =>
            {
                tab.Orphan();
                window.Tabs.AddChild(tab);
            });
            await SetPolicy("force");
            await WaitForClient(() => GetThemeOptions(tab).FindControl<OptionDropDown>("EnvironmentThemeDropDown").Button.Disabled);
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
