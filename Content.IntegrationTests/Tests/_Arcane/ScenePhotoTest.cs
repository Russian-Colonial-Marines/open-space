#nullable enable
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Content.Arcane.Server.Photography;
using Content.Arcane.Shared.Photography;
using Content.Client.UserInterface.Controls;
using Content.Client.Viewport;
using Content.IntegrationTests.Tests.Interaction;
using Content.Shared.Charges.Components;
using Content.Shared.Charges.Systems;
using Content.Shared.Hands.Components;
using Content.Shared.Photography;
using Content.Shared.Popups;
using Content.Shared.Stunnable;
using Content.Shared.Timing.Systems;
using Content.Trauma.Shared.Heretic.Components.PathSpecific.Lock;
using Robust.Client.State;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Shared.EntitySerialization.Systems;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests._Arcane;

public sealed class ScenePhotoTest : InteractionTest
{
    [TestCase(false, false)]
    [TestCase(true, false)]
    [TestCase(true, true)]
    public async Task ShutterAndUploadRespectHandSwitchAndSceneVisibility(bool protectedScene, bool directTarget)
    {
        EntityUid? subject = null;
        await Server.WaitPost(() =>
        {
            SEntMan.EnsureComponent<EyeComponent>(SPlayer);
            HandSys.AddHand((SPlayer, Hands), "hand_left", HandLocation.Left);
            if (protectedScene)
            {
                subject = SEntMan.SpawnEntity("InteractionTestMob", SEntMan.GetCoordinates(PlayerCoords));
                SEntMan.EnsureComponent<DigitalCamouflageComponent>(subject.Value);
            }
        });

        var camera = ToServer(await PlaceInHands("TravelCamera"));
        await Client.WaitPost(() =>
        {
            // The test supplies a frame instead of using the headless renderer.
            if (Client.ResolveDependency<IStateManager>().CurrentState is IMainViewportState state)
                state.Viewport.Viewport.RenderPaused = true;
        });

        try
        {
            await Server.WaitAssertion(() =>
            {
                if (directTarget)
                {
                    SEntMan.System<PhotographySystem>().TakePicture(
                        (camera, SEntMan.GetComponent<PictureTakerComponent>(camera)), subject, SPlayer);
                }
                else
                {
                    Assert.That(InteractSys.UseInHandInteraction(SPlayer, camera), Is.True);
                }
            });
            await SwapHands();
            await Pair.RunUntilSynced();

            uint? ticket = null;
            await Client.WaitAssertion(() =>
            {
                var observer = CEntMan.System<ScenePhotoCaptureObserverSystem>();
                ticket = observer.Ticket;
                Assert.That(observer.PaperFallback, Is.EqualTo(protectedScene),
                    "The photographer is told when only the paper print is available.");
                if (protectedScene)
                    Assert.That(ticket, Is.Null, "A nearby camouflaged entity must prevent a scene request.");
                else
                    Assert.That(ticket, Is.Not.Null, "A normal shutter must send a scene request.");
            });

            await Server.WaitAssertion(() =>
            {
                // In both cases the normal photography system has already issued the paper print.
                var photo = HandSys.GetActiveItem(SPlayer);
                Assert.That(photo, Is.Not.Null.And.Not.EqualTo(camera));
                Assert.That(SEntMan.HasComponent<PhotographComponent>(photo!.Value), Is.True);
                Assert.That(SEntMan.HasComponent<ScenePhotoComponent>(photo.Value), Is.False);
                if (protectedScene)
                    return;

                var pixels = new byte[ScenePhotoRules.PixelBytes];
                pixels[2] = 220;
                // The integration transport recycles its input before invoking the NetMessage handler.
                // Only substitute the frame reader; use the real session, received ticket and completion.
                SEntMan.System<ScenePhotoSystem>().CompleteCapture(ServerSession!, ticket!.Value, () => pixels);
                Assert.That(SEntMan.GetComponent<ScenePhotoComponent>(photo.Value).Pixels, Is.EqualTo(pixels));
                Assert.That(SUiSys.HasUi(photo.Value, ScenePhotoUiKey.Key), Is.True);
            });
        }
        finally
        {
            await Client.WaitPost(() =>
            {
                if (Client.ResolveDependency<IStateManager>().CurrentState is IMainViewportState state)
                    state.Viewport.Viewport.RenderPaused = false;
                var observer = CEntMan.System<ScenePhotoCaptureObserverSystem>();
                observer.Ticket = null;
                observer.PaperFallback = false;
            });
        }
    }

    [Test]
    public async Task SavedPrintRestoresItsImageAndViewer()
    {
        await SpawnTarget("PhotographBlack");
        await Server.WaitAssertion(() =>
        {
            var id = STarget!.Value;
            var photo = SEntMan.EnsureComponent<ScenePhotoComponent>(id);
            photo.Pixels = new byte[ScenePhotoRules.PixelBytes];
            photo.Pixels[2] = 220;

            var loader = SEntMan.System<MapLoaderSystem>();
            using var output = new StringWriter();
            Assert.That(loader.TrySaveEntity(id, output), Is.True);
            using var input = new StringReader(output.ToString());
            Assert.That(loader.TryLoadEntity(input, "saved scene photograph", out var loaded), Is.True);
            var uid = loaded!.Value.Owner;
            var restored = SEntMan.GetComponent<ScenePhotoComponent>(uid);
            Assert.That(restored.Pixels, Is.EqualTo(photo.Pixels));
            Assert.That(SUiSys.HasUi(uid, ScenePhotoUiKey.Key), Is.True);
            SEntMan.DeleteEntity(uid);
        });
    }

    [Test]
    public async Task CameraCooldownBlocksRapidUseAndRangedClickInBothOrders()
    {
        var target = EntityUid.Invalid;
        await Server.WaitPost(() =>
        {
            SEntMan.EnsureComponent<EyeComponent>(SPlayer);
            target = SEntMan.SpawnEntity("InteractionTestMob", SEntMan.GetCoordinates(TargetCoords));
        });

        var camera1 = ToServer(await PlaceInHands("TravelCamera"));
        await Server.WaitAssertion(() =>
        {
            var charges = SEntMan.System<SharedChargesSystem>();
            var useDelay = SEntMan.System<UseDelaySystem>();
            var coords = SEntMan.GetCoordinates(TargetCoords);
            Assert.That(charges.GetCurrentCharges(camera1), Is.EqualTo(4));
            Assert.That(CountPhotographs(), Is.EqualTo(0));

            InteractSys.InteractUsingRanged(SPlayer, camera1, target, coords, true);
            Assert.That(CountPhotographs(), Is.EqualTo(1));
            Assert.That(useDelay.IsDelayed(camera1), Is.True);
            Assert.That(charges.GetCurrentCharges(camera1), Is.EqualTo(3));

            InteractSys.UseInHandInteraction(SPlayer, camera1);
            InteractSys.InteractUsingRanged(SPlayer, camera1, target, coords, true);
            Assert.That(CountPhotographs(), Is.EqualTo(1));
            Assert.That(charges.GetCurrentCharges(camera1), Is.EqualTo(3));

            foreach (var held in HandSys.EnumerateHeld(SPlayer).ToArray())
                HandSys.TryDrop(SPlayer, held, checkActionBlocker: false);
        });

        var camera2 = ToServer(await PlaceInHands("TravelCamera"));
        await Server.WaitAssertion(() =>
        {
            var charges = SEntMan.System<SharedChargesSystem>();
            var useDelay = SEntMan.System<UseDelaySystem>();
            var coords = SEntMan.GetCoordinates(TargetCoords);
            Assert.That(charges.GetCurrentCharges(camera2), Is.EqualTo(4));

            Assert.That(InteractSys.UseInHandInteraction(SPlayer, camera2), Is.True);
            Assert.That(CountPhotographs(), Is.EqualTo(2));
            Assert.That(useDelay.IsDelayed(camera2), Is.True);
            Assert.That(charges.GetCurrentCharges(camera2), Is.EqualTo(3));

            InteractSys.InteractUsingRanged(SPlayer, camera2, target, coords, true);
            InteractSys.UseInHandInteraction(SPlayer, camera2);
            Assert.That(CountPhotographs(), Is.EqualTo(2));
            Assert.That(charges.GetCurrentCharges(camera2), Is.EqualTo(3));
        });
    }

    [Test]
    public async Task PhotoViewerRetriesLoadAfterTransientCanViewFailure()
    {
        var photo = ToServer(await SpawnTarget("PhotographBlack"));
        await Server.WaitPost(() =>
        {
            var pixels = new byte[ScenePhotoRules.PixelBytes];
            pixels[2] = 220;
            SEntMan.EnsureComponent<ScenePhotoComponent>(photo).Pixels = pixels;
            SUiSys.SetUi(photo, ScenePhotoUiKey.Key, new InterfaceData("ScenePhotoBoundUserInterface"));
            Assert.That(SUiSys.TryOpenUi(photo, ScenePhotoUiKey.Key, SPlayer), Is.True);
            SEntMan.EnsureComponent<StunnedComponent>(SPlayer);
        });
        await RunTicks(10);
        await Pair.RunUntilSynced();

        await Client.WaitAssertion(() =>
        {
            Assert.That(TryFindWindow<FancyWindow>(out var window), Is.True);
            var rect = Descendants<TextureRect>(window!).Single();
            Assert.That(rect.Texture, Is.Null);
        });

        await Server.WaitPost(() => SEntMan.RemoveComponent<StunnedComponent>(SPlayer));
        await RunTicks(45);
        await Pair.RunUntilSynced();

        await Client.WaitAssertion(() =>
        {
            Assert.That(TryFindWindow<FancyWindow>(out var window), Is.True);
            var rect = Descendants<TextureRect>(window!).Single();
            Assert.That(rect.Texture, Is.Not.Null);
        });
    }

    private int CountPhotographs()
    {
        var count = 0;
        var query = SEntMan.EntityQueryEnumerator<PhotographComponent>();
        while (query.MoveNext(out _, out _))
            count++;
        return count;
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

public sealed partial class ScenePhotoCaptureObserverSystem : EntitySystem
{
    public uint? Ticket { get; set; }
    public bool PaperFallback { get; set; }

    public override void Initialize()
    {
        base.Initialize();
        SubscribeNetworkEvent<SceneCaptureRequest>(request => Ticket = request.Ticket);
        SubscribeNetworkEvent<PopupCursorEvent>(popup =>
        {
            if (popup.Message == Loc.GetString("scene-photo-paper-fallback"))
                PaperFallback = true;
        });
    }
}
