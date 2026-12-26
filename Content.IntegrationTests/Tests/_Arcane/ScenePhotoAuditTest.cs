#nullable enable
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Content.Arcane.Client.Photography;
using Content.Arcane.Server.Photography;
using Content.Arcane.Shared.Photography;
using Content.Client.Administration.UI.Logs;
using Content.IntegrationTests.Tests.Interaction;
using Content.Server.Administration.Logs;
using Content.Server.Administration.Managers;
using Content.Shared.Administration.Logs;
using Content.Shared.Database;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Shared;
using Robust.Shared.GameObjects;
using Robust.Shared.Localization;

namespace Content.IntegrationTests.Tests._Arcane;

public sealed class ScenePhotoAuditTest : InteractionTest
{
    public override PoolSettings PoolSettings => new()
    {
        Connected = true,
        Dirty = true,
        AdminLogsEnabled = true,
        DummyTicker = false,
    };

    [Test]
    public async Task AdminLogButtonsRefreshOnCultureChangeAndCleanUpOnExitTree()
    {
        await Client.WaitAssertion(() =>
        {
            var loc = Client.ResolveDependency<ILocalizationManager>();
            var originalCulture = Client.CfgMan.GetCVar(CVars.LocCultureName);
            var viewer = CEntMan.System<ScenePhotoAuditViewerSystem>();
            var control = new AdminLogsControl();

            try
            {
                Client.CfgMan.SetCVar(CVars.LocCultureName, "en-US");
                UiMan.WindowRoot.AddChild(control);
                var photoId = Guid.NewGuid();
                control.SetLogs(
                [
                    new SharedAdminLog(1, LogType.Action, LogImpact.Low, DateTime.UtcNow,
                        $"Shot [photo 1:{photoId:N}]", Array.Empty<Guid>(), 1),
                ]);

                var button = Descendants<Button>(control.LogsContainer).Single();
                Assert.That(viewer.ActiveButtonCount, Is.EqualTo(1));
                Assert.That(button.Text, Is.EqualTo(loc.GetString("scene-photo-log-view")));
                Assert.That(button.Text, Is.EqualTo("View photograph"));

                Client.CfgMan.SetCVar(CVars.LocCultureName, "ru-RU");
                Assert.That(button.Text, Is.EqualTo(loc.GetString("scene-photo-log-view")));
                Assert.That(button.Text, Is.EqualTo("Посмотреть фотографию"));

                control.SetLogs([]);
                Assert.That(viewer.ActiveButtonCount, Is.Zero);
            }
            finally
            {
                control.Orphan();
                Client.CfgMan.SetCVar(CVars.LocCultureName, originalCulture);
            }
        });
    }

    [Test]
    public async Task BackToBackPhotoRequestsRetryAcrossCacheHitCacheMissAndRespectWindowClose()
    {
        var idA = Guid.Empty;
        var idB = Guid.Empty;
        var roundA = 0;
        var roundB = 0;

        await Server.WaitPost(() =>
        {
            Server.ResolveDependency<IAdminManager>().PromoteHost(ServerSession!);
            var audit = SEntMan.System<ScenePhotoAuditSystem>();
            var camera = SEntMan.SpawnEntity("TravelCamera", SEntMan.GetCoordinates(PlayerCoords));

            var photoA = SEntMan.SpawnEntity("PhotographBlack", SEntMan.GetCoordinates(PlayerCoords));
            var compA = SEntMan.EnsureComponent<ScenePhotoComponent>(photoA);
            compA.Pixels = new byte[ScenePhotoRules.PixelBytes];
            compA.Pixels[0] = 200;
            audit.LogCapture((photoA, compA), SPlayer, camera);

            var photoB = SEntMan.SpawnEntity("PhotographBlack", SEntMan.GetCoordinates(PlayerCoords));
            var compB = SEntMan.EnsureComponent<ScenePhotoComponent>(photoB);
            compB.Pixels = new byte[ScenePhotoRules.PixelBytes];
            compB.Pixels[1] = 210;
            audit.LogCapture((photoB, compB), SPlayer, camera);

            Assert.That(compA.AuditId, Is.Not.Null);
            Assert.That(compB.AuditId, Is.Not.Null);
            idA = compA.AuditId!.Value;
            idB = compB.AuditId!.Value;
            roundA = compA.AuditRound;
            roundB = compB.AuditRound;
        });

        var logs = Server.ResolveDependency<IAdminLogManager>();
        await PoolManager.WaitUntil(Server, async () =>
        {
            var foundA = false;
            await foreach (var json in logs.CurrentRoundJson(new LogFilter
                           {
                               Types = [LogType.Action],
                               Search = ScenePhotoAuditReference.Search(idA),
                               Limit = 1,
                           }))
            {
                json.Dispose();
                foundA = true;
            }

            if (!foundA)
                return false;

            var foundB = false;
            await foreach (var json in logs.CurrentRoundJson(new LogFilter
                           {
                               Types = [LogType.Action],
                               Search = ScenePhotoAuditReference.Search(idB),
                               Limit = 1,
                           }))
            {
                json.Dispose();
                foundB = true;
            }

            return foundB;
        });

        await Client.WaitPost(() =>
        {
            var viewer = CEntMan.System<ScenePhotoAuditViewerSystem>();
            viewer.RequestImage(roundA, idA);
            viewer.RequestImage(roundB, idB);
        });
        await RunTicks(5);
        await Pair.RunUntilSynced();

        await Client.WaitAssertion(() =>
        {
            var viewer = CEntMan.System<ScenePhotoAuditViewerSystem>();
            Assert.That(viewer.HasLoadedImage(idA), Is.True);
            Assert.That(viewer.HasOpenWindow(idB), Is.False);
            Assert.That(viewer.HasPending(idB), Is.True);
        });

        await WaitRealTimeUntil(() =>
        {
            var viewer = CEntMan.System<ScenePhotoAuditViewerSystem>();
            return viewer.HasLoadedImage(idB) && !viewer.HasPending(idB);
        }, "Second cached photograph did not load after automatic retry.");

        await Client.WaitPost(() =>
        {
            var viewer = CEntMan.System<ScenePhotoAuditViewerSystem>();
            viewer.CloseWindow(idA);
            viewer.CloseWindow(idB);
        });
        await Server.WaitPost(() => SEntMan.System<ScenePhotoAuditSystem>().ClearCache());

        await WaitRealTimeDelay(1100);
        await Client.WaitPost(() =>
        {
            var viewer = CEntMan.System<ScenePhotoAuditViewerSystem>();
            viewer.RequestImage(roundA, idA);
            viewer.RequestImage(roundB, idB);
        });

        await WaitRealTimeUntil(() =>
        {
            var viewer = CEntMan.System<ScenePhotoAuditViewerSystem>();
            return viewer.HasLoadedImage(idA) && viewer.HasLoadedImage(idB);
        }, "Back-to-back cache-miss photographs did not both load from admin logs.");

        await Client.WaitPost(() =>
        {
            var viewer = CEntMan.System<ScenePhotoAuditViewerSystem>();
            viewer.CloseWindow(idA);
            viewer.CloseWindow(idB);
        });

        await WaitRealTimeDelay(1100);
        var idC = Guid.NewGuid();
        await Client.WaitPost(() => CEntMan.System<ScenePhotoAuditViewerSystem>().RequestImage(roundA, idC));
        await WaitRealTimeUntil(() =>
        {
            var viewer = CEntMan.System<ScenePhotoAuditViewerSystem>();
            return viewer.HasOpenWindow(idC) && !viewer.HasPending(idC);
        }, "Missing photograph window did not open.");

        await WaitRealTimeDelay(1100);
        await Client.WaitPost(() =>
        {
            var viewer = CEntMan.System<ScenePhotoAuditViewerSystem>();
            viewer.RequestImage(roundA, idA);
            viewer.RequestImage(roundA, idC);
        });
        await RunTicks(5);
        await Pair.RunUntilSynced();

        await Client.WaitAssertion(() =>
        {
            var viewer = CEntMan.System<ScenePhotoAuditViewerSystem>();
            Assert.That(viewer.HasLoadedImage(idA), Is.True);
            Assert.That(viewer.HasPending(idC), Is.True);
            viewer.CloseWindow(idC);
            Assert.That(viewer.HasOpenWindow(idC), Is.False);
            Assert.That(viewer.HasPending(idC), Is.False);
        });

        await WaitRealTimeDelay(1500);
        await Client.WaitAssertion(() =>
        {
            var viewer = CEntMan.System<ScenePhotoAuditViewerSystem>();
            Assert.That(viewer.HasOpenWindow(idC), Is.False);
            Assert.That(viewer.HasPending(idC), Is.False);
        });
    }

    [Test]
    public async Task ReopeningSamePhotoDoesNotAcceptTheCancelledAttemptsReply()
    {
        await Client.WaitAssertion(() =>
        {
            var viewer = CEntMan.System<ScenePhotoAuditViewerSystem>();
            var id = Guid.NewGuid();
            viewer.RequestImage(1, id);
            var first = viewer.ActiveAttempt(id);
            Assert.That(first, Is.Positive);
            CEntMan.EventBus.RaiseEvent(EventSource.Network,
                new ScenePhotoAuditResponse(id, first, null, ScenePhotoAuditStatus.Missing));
            Assert.That(viewer.HasOpenWindow(id), Is.True);

            viewer.RequestImage(1, id);
            var cancelled = viewer.ActiveAttempt(id);
            viewer.CloseWindow(id);
            viewer.RequestImage(1, id);
            var current = viewer.ActiveAttempt(id);
            Assert.That(current, Is.GreaterThan(cancelled));
            var pixels = new byte[ScenePhotoRules.PixelBytes];

            CEntMan.EventBus.RaiseEvent(EventSource.Network, new ScenePhotoAuditResponse(id, cancelled, pixels));
            Assert.That(viewer.HasOpenWindow(id), Is.False);
            Assert.That(viewer.ActiveAttempt(id), Is.EqualTo(current));

            CEntMan.EventBus.RaiseEvent(EventSource.Network, new ScenePhotoAuditResponse(id, current, pixels));
            Assert.That(viewer.HasLoadedImage(id), Is.True);
            Assert.That(viewer.HasPending(id), Is.False);
            viewer.CloseWindow(id);
        });
    }

    private async Task WaitRealTimeDelay(int milliseconds)
    {
        var elapsed = Stopwatch.StartNew();
        while (elapsed.ElapsedMilliseconds < milliseconds)
        {
            await Task.Delay(25);
            await Pair.RunTicksSync(1);
        }
    }

    private async Task WaitRealTimeUntil(Func<bool> predicate, string failure)
    {
        var elapsed = Stopwatch.StartNew();
        while (elapsed.Elapsed < TimeSpan.FromSeconds(5))
        {
            await Pair.RunTicksSync(1);
            var done = false;
            await Client.WaitPost(() => done = predicate());
            if (done)
                return;

            await Task.Delay(25);
        }

        Assert.Fail(failure);
    }

    private static IEnumerable<T> Descendants<T>(Control control) where T : Control
    {
        foreach (var child in control.Children)
        {
            if (child is T match)
                yield return match;

            foreach (var nested in Descendants<T>(child))
                yield return nested;
        }
    }
}
