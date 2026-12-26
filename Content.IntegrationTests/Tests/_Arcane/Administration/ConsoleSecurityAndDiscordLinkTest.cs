#nullable enable
using System.Linq;
using System.Net;
using Content.Arcane.Common.CCVar;
using Content.Client._Arcane.LinkAccount;
using Content.Client.Administration.Managers;
using Content.Goobstation.Common.CCVar;
using Content.IntegrationTests.Fixtures;
using Content.Server.Administration.Managers;
using Content.Server.Connection;
using Content.Server.Database;
using Robust.Server.Console;
using Robust.Shared;
using Robust.Shared.Configuration;
using Robust.Shared.Console;
using Robust.Shared.Network;
using Robust.Shared.Toolshed;

namespace Content.IntegrationTests.Tests._Arcane.Administration;

[TestFixture]
public sealed class ConsoleSecurityAndDiscordLinkTest : GameTest
{
    private static readonly string[] RestrictedToolshedCommands =
    [
        "explain",
        "i",
        "f",
        "s",
        "b",
        "ent",
        "as",
        "val",
        "var",
        "vars",
        "cmd",
        "loc",
        "more",
        "curtick",
        "curtime",
        "realtime",
        "servertime",
        "buildinfo",
        "marked",
    ];

    [Test]
    public async Task UnprivilegedToolshedAndServerLogLevelAreBlocked()
    {
        var session = ServerSession!;
        var admins = Server.ResolveDependency<IAdminManager>();
        var adminManager = (AdminManager) admins;
        var conHost = Server.ResolveDependency<IServerConsoleHost>();
        var toolshed = Server.ResolveDependency<ToolshedManager>();
        var clientAdmins = Client.ResolveDependency<IClientAdminManager>();

        var wasAdmin = false;
        await Server.WaitAssertion(() =>
        {
            wasAdmin = admins.IsAdmin(session);
            if (wasAdmin)
                admins.DeAdmin(session);
        });

        try
        {
            await Server.WaitAssertion(() =>
            {
                Assert.Multiple(() =>
                {
                    foreach (var name in RestrictedToolshedCommands)
                    {
                        Assert.That(toolshed.DefaultEnvironment.TryGetCommand(name, out var cmd), Is.True, $"Expected Toolshed command '{name}' to exist.");
                        var spec = new CommandSpec(cmd!, cmd!.HasSubCommands ? cmd.Subcommands.First() : null);
                        Assert.That(adminManager.CheckInvokable(spec, session, out var err), Is.False, $"Non-admin must not be able to invoke '{name}'.");
                        Assert.That(err, Is.TypeOf<NoPermissionError>());
                    }

                    Assert.That(conHost.AvailableCommands.ContainsKey("openfeedbackpopup"), Is.True);
                    Assert.That(toolshed.DefaultEnvironment.TryGetCommand("openfeedbackpopup", out _), Is.False);
                    Assert.That(adminManager.CanCommand(session, "loglevel"), Is.False);
                });

                var explainBomb = string.Join(" ", Enumerable.Repeat("explain", 6000)) + " i 1";
                var blockBomb = string.Concat(Enumerable.Repeat("i { ", 3000)) + "i 1" + string.Concat(Enumerable.Repeat(" }", 3000));
                var genericBomb = "val " + string.Concat(Enumerable.Repeat("List<", 2000)) + "int" + new string('>', 2000);
                var shell = new ConsoleShell(conHost, session, false);

                Assert.Multiple(() =>
                {
                    foreach (var payload in new[] { explainBomb, blockBomb, genericBomb })
                    {
                        var ok = toolshed.InvokeCommand(shell, payload, null, out _, out var ctx);
                        Assert.That(ok, Is.False);
                        // Open-Space-Start
                        Assert.That(ctx.GetErrors().Any(e => e is InputTooLongError), Is.True);
                        Assert.That(toolshed.GetCompletions(shell, payload), Is.Null);
                    }

                    // Exercise permission checks separately, below the engine's input length limit.
                    foreach (var payload in new[] { "explain i 1", "i { i 1 }", "val List<int>" })
                    {
                        var ok = toolshed.InvokeCommand(shell, payload, null, out _, out var ctx);
                        Assert.That(ok, Is.False);
                        // Open-Space-End
                        Assert.That(ctx.GetErrors().Any(e => e is NoPermissionError), Is.True);

                        var completion = toolshed.GetCompletions(shell, payload);
                        Assert.That(completion?.Hint, Does.Contain("Insufficient permissions"));
                    }

                    // Calling createvote with 0 args should report an error instead of throwing IndexOutOfRangeException.
                    var createVote = conHost.AvailableCommands["createvote"];
                    var captureShell = new CaptureShell(conHost, session);
                    Assert.DoesNotThrow(() => createVote.Execute(captureShell, "createvote", []));
                    Assert.That(captureShell.Errors, Has.Count.EqualTo(1));

                    // pollinfo completion must use the cached snapshot instead of blocking the main thread on DB.
                    var pollInfo = conHost.AvailableCommands["pollinfo"];
                    Assert.DoesNotThrow(() => pollInfo.GetCompletion(shell, [""]));
                });
            });

            await Pair.RunTicksSync(5);
            await Client.WaitAssertion(() =>
            {
                Assert.That(clientAdmins.CanCommand("loglevel"), Is.True);
            });
        }
        finally
        {
            if (wasAdmin)
                await Server.WaitPost(() => admins.ReAdmin(session));
        }
    }

    [Test]
    public async Task DeeplyNestedAdminExplainStopsBeforeStackOverflow()
    {
        var conHost = Server.ResolveDependency<IServerConsoleHost>();
        var toolshed = Server.ResolveDependency<ToolshedManager>();

        await Server.WaitAssertion(() =>
        {
            var explainBomb = string.Join(" ", Enumerable.Repeat("explain", 10000)) + " i 1";
            var ok = toolshed.InvokeCommand(conHost.LocalShell, explainBomb, null, out _, out var ctx);

            Assert.That(ok, Is.False);
            // Open-Space-Edit-Start
            Assert.That(ctx.GetErrors().Any(e =>
                e is Robust.Shared.Toolshed.Syntax.ParseNestingTooDeepError or ToolshedStackLimitError), Is.True);
            // Open-Space-Edit-End
        });
    }

    [Test]
    public async Task DiscordRequireLinkIsEnabledByDefaultAndDeniesUnlinkedWithCode()
    {
        var conn = (ConnectionManager) Server.ResolveDependency<IConnectionManager>();
        var db = Server.ResolveDependency<IServerDbManager>();
        var cfg = Server.ResolveDependency<IConfigurationManager>();
        var previousLink = cfg.GetCVar(GoobCVars.RMCDiscordAccountLinkingMessageLink);
        var previousAuthMode = cfg.GetCVar(CVars.AuthMode);

        Assert.That(cfg.GetCVar(ArcaneCVars.RMCDiscordAccountLinkRequired), Is.True);

        await Server.WaitPost(() => cfg.SetCVar(GoobCVars.RMCDiscordAccountLinkingMessageLink, "https://discord.gg/arcane-test"));
        try
        {
            var userId = new NetUserId(Guid.NewGuid());
            var userData = new NetUserData(userId, "UnlinkedTestPlayer")
            {
                HWId = [],
                ModernHWIds = [],
            };
            var connecting = new NetConnectingArgs(userData, new IPEndPoint(IPAddress.Loopback, 12345), LoginType.LoggedIn);

            var firstDeny = await conn.CheckDiscordLinkAsync(connecting, adminData: null);
            Assert.That(firstDeny, Is.Not.Null);
            Assert.That(firstDeny!.Value.Item1, Is.EqualTo(ConnectionDenyReason.Whitelist));

            var savedCode = await db.GetLinkingCode(userId.UserId);
            Assert.That(savedCode, Is.Not.Null);
            var expectedCode = savedCode.Value.ToString();

            Assert.That(firstDeny.Value.Item2, Does.Contain(expectedCode));
            Assert.That(firstDeny.Value.Item2, Does.Contain("https://discord.gg/arcane-test"));
            Assert.That(firstDeny.Value.Item4, Is.Not.Null);
            Assert.That(firstDeny.Value.Item4!["discord_link_required"], Is.EqualTo(true));
            Assert.That(firstDeny.Value.Item4["discord_link_code"], Is.EqualTo(expectedCode));
            Assert.That(firstDeny.Value.Item4["discord_invite_link"], Is.EqualTo("https://discord.gg/arcane-test"));

            var parsedFallback = DiscordAuthConnectionDeny.FromReason(null, firstDeny.Value.Item2);
            Assert.That(parsedFallback.Visible, Is.True);
            Assert.That(parsedFallback.Code, Is.EqualTo(expectedCode));
            Assert.That(parsedFallback.InviteLink, Is.EqualTo("https://discord.gg/arcane-test"));

            // Arbitrary ban reasons containing a UUID must not be hijacked as a Discord link prompt.
            var banWithUuid = $"You are banned. Reference ID: {Guid.NewGuid()}";
            var parsedBan = DiscordAuthConnectionDeny.FromReason(null, banWithUuid);
            Assert.That(parsedBan.Visible, Is.False);
            Assert.That(parsedBan.Code, Is.Null);

            // Relative or non-HTTP URIs must be rejected before OpenUri.
            Assert.That(DiscordAuthConnectionDeny.NormalizeHttpUri("discord.gg/example"), Is.Null);
            Assert.That(DiscordAuthConnectionDeny.NormalizeHttpUri("javascript:alert(1)"), Is.Null);
            Assert.That(DiscordAuthConnectionDeny.NormalizeHttpUri("https://discord.gg/arcane-test"), Is.EqualTo("https://discord.gg/arcane-test"));

            var secondDeny = await conn.CheckDiscordLinkAsync(connecting, adminData: null);
            Assert.That(secondDeny, Is.Not.Null);
            Assert.That(secondDeny!.Value.Item4!["discord_link_code"], Is.EqualTo(expectedCode));

            // If another server updates the code in the shared DB, this server must immediately serve the new code.
            var externallyUpdatedCode = Guid.NewGuid();
            await db.SetLinkingCode(userId.UserId, externallyUpdatedCode);
            var refreshedDeny = await conn.CheckDiscordLinkAsync(connecting, adminData: null);
            Assert.That(refreshedDeny, Is.Not.Null);
            Assert.That(refreshedDeny!.Value.Item4!["discord_link_code"], Is.EqualTo(externallyUpdatedCode.ToString()));
            Assert.That(await db.GetOrCreateLinkingCodeAsync(userId), Is.EqualTo(externallyUpdatedCode));

            // An expired linking code must rotate atomically to a fresh GUID.
            var rotatedCode = await db.GetOrCreateLinkingCodeAsync(userId, maxAge: TimeSpan.FromSeconds(-1));
            Assert.That(rotatedCode, Is.Not.EqualTo(externallyUpdatedCode));
            Assert.That(await db.GetLinkingCode(userId.UserId), Is.EqualTo(rotatedCode));

            // Denying an already-known player must not overwrite their last-seen metadata.
            var knownId = new NetUserId(Guid.NewGuid());
            var originalIp = IPAddress.Parse("198.51.100.5");
            await db.UpdatePlayerRecordAsync(knownId, "OriginalKnownPlayer", originalIp, null);
            var beforeKnown = await db.GetPlayerRecordByUserId(knownId);
            Assert.That(beforeKnown, Is.Not.Null);

            var knownConnect = new NetConnectingArgs(
                new NetUserData(knownId, "RenamedOnDeniedConnect") { HWId = [], ModernHWIds = [] },
                new IPEndPoint(IPAddress.Parse("198.51.100.77"), 12348),
                LoginType.LoggedIn);
            var knownDeny = await conn.CheckDiscordLinkAsync(knownConnect, adminData: null);
            Assert.That(knownDeny, Is.Not.Null);
            var afterKnown = await db.GetPlayerRecordByUserId(knownId);
            Assert.That(afterKnown, Is.Not.Null);
            Assert.Multiple(() =>
            {
                Assert.That(afterKnown!.LastSeenUserName, Is.EqualTo("OriginalKnownPlayer"));
                Assert.That(afterKnown.LastSeenAddress, Is.EqualTo(originalIp));
                Assert.That(afterKnown.LastSeenTime, Is.EqualTo(beforeKnown!.LastSeenTime));
            });

            // Concurrent connects for a brand-new unlinked UID must converge on a single stored code.
            var concurrentId = new NetUserId(Guid.NewGuid());
            var concurrentArgs = new NetConnectingArgs(
                new NetUserData(concurrentId, "ConcurrentUnlinked") { HWId = [], ModernHWIds = [] },
                new IPEndPoint(IPAddress.Loopback, 12347),
                LoginType.LoggedIn);
            var concurrentResults = await Task.WhenAll(
                conn.CheckDiscordLinkAsync(concurrentArgs, adminData: null),
                conn.CheckDiscordLinkAsync(concurrentArgs, adminData: null));
            var concurrentSaved = await db.GetLinkingCode(concurrentId.UserId);
            Assert.That(concurrentSaved, Is.Not.Null);
            Assert.That(concurrentResults[0]!.Value.Item4!["discord_link_code"], Is.EqualTo(concurrentSaved.Value.ToString()));
            Assert.That(concurrentResults[1]!.Value.Item4!["discord_link_code"], Is.EqualTo(concurrentSaved.Value.ToString()));

            var admin = new Admin { UserId = userId.UserId };
            Assert.That(await conn.CheckDiscordLinkAsync(connecting, adminData: admin), Is.Null);

            await Server.WaitPost(() => cfg.SetCVar(ArcaneCVars.DiscordRequireLinkAdminBypass, false));
            try
            {
                var adminDeny = await conn.CheckDiscordLinkAsync(connecting, adminData: admin);
                Assert.That(adminDeny, Is.Not.Null);
            }
            finally
            {
                await Server.WaitPost(() => cfg.SetCVar(ArcaneCVars.DiscordRequireLinkAdminBypass, true));
            }

            // Local/dev guest bypasses so localhost dev and integration tests continue to connect.
            var localGuestId = new NetUserId(Guid.NewGuid());
            var localGuest = new NetConnectingArgs(
                new NetUserData(localGuestId, "LocalGuest") { HWId = [], ModernHWIds = [], IsLocal = true },
                new IPEndPoint(IPAddress.Loopback, 12346),
                LoginType.Guest);
            Assert.That(await conn.CheckDiscordLinkAsync(localGuest, adminData: null), Is.Null);

            // Remote guest (both Guest and GuestAssigned) on AuthMode.Optional is denied without creating a linking code row.
            await Server.WaitPost(() => cfg.SetCVar(CVars.AuthMode, (int) AuthMode.Optional));
            foreach (var guestType in new[] { LoginType.Guest, LoginType.GuestAssigned })
            {
                var remoteGuestId = new NetUserId(Guid.NewGuid());
                var remoteGuest = new NetConnectingArgs(
                    new NetUserData(remoteGuestId, $"Remote{guestType}") { HWId = [], ModernHWIds = [], IsLocal = false },
                    new IPEndPoint(IPAddress.Parse("198.51.100.10"), 12346),
                    guestType);
                var guestDeny = await conn.CheckDiscordLinkAsync(remoteGuest, adminData: null);
                Assert.That(guestDeny, Is.Not.Null);
                Assert.That(guestDeny!.Value.Item4!["discord_link_required"], Is.EqualTo(true));
                Assert.That(guestDeny.Value.Item4.ContainsKey("discord_link_code"), Is.False);
                Assert.That(await db.GetLinkingCode(remoteGuestId.UserId), Is.Null);
            }
        }
        finally
        {
            await Server.WaitPost(() =>
            {
                cfg.SetCVar(GoobCVars.RMCDiscordAccountLinkingMessageLink, previousLink);
                cfg.SetCVar(CVars.AuthMode, previousAuthMode);
            });
        }
    }

    private sealed class CaptureShell(IConsoleHost host, Robust.Shared.Player.ICommonSession? player) : IConsoleShell
    {
        public readonly List<string> Errors = [];
        public IConsoleHost ConsoleHost => host;
        public bool IsServer => true;
        public Robust.Shared.Player.ICommonSession? Player => player;
        public bool IsLocal => false;
        public void ExecuteCommand(string command) => host.ExecuteCommand(player, command);
        public void RemoteExecuteCommand(string command) => host.RemoteExecuteCommand(player, command);
        public void WriteLine(string text) { }
        public void WriteLine(Robust.Shared.Utility.FormattedMessage message) { }
        public void WriteError(string text) => Errors.Add(text);
        public void Clear() { }
    }
}
