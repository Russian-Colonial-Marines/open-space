using System;
using Content.Arcane.Server.NanoGallery;
using Content.Arcane.Shared.NanoGallery;
using Content.Arcane.Shared.Paint;
using Content.IntegrationTests.Tests.Interaction;
using Content.Shared.CartridgeLoader;
using Content.Shared.PDA;
using Robust.Shared.GameObjects;
using Robust.Shared.Maths;

namespace Content.IntegrationTests.Tests._Arcane;

public sealed class NanoGalleryTest : InteractionTest
{
    [Test]
    public async Task PdaCapturesCanvasInBackgroundAndHonorsFiveSecondCooldown()
    {
        await SpawnTarget("PaintCanvasSmall");
        var pda = ToServer(await PlaceInHands("PassengerPDA"));
        DateTime firstDate = default;
        await Server.WaitAssertion(() =>
        {
            var surface = SEntMan.GetComponent<PaintSurfaceComponent>(STarget!.Value);
            surface.Image = new PaintImage(surface.Size.X, surface.Size.Y, Color.Red);
            SEntMan.GetComponent<PdaComponent>(pda).CurrentDate = default;
            var loader = SEntMan.GetComponent<CartridgeLoaderComponent>(pda);
            Assert.That(loader.ActiveProgram, Is.Null, "Gallery must capture even when it is not the foreground app.");
        });

        await Interact();
        await Interact();

        await Server.WaitAssertion(() =>
        {
            var entries = SEntMan.System<NanoGallerySystem>().GetEntries(pda);
            Assert.That(entries, Has.Count.EqualTo(1));
            Assert.That(entries[0].SourceKind, Is.EqualTo(PdaMediaSourceKind.Canvas));
            Assert.That(entries[0].Title, Is.Empty, "An untitled capture must not store the server's localized text.");
            Assert.That(entries[0].SavedOn, Is.Not.Null, "A fresh PDA should stamp the station date without opening the UI.");
            firstDate = entries[0].SavedOn!.Value;
            Assert.That(firstDate.Year, Is.GreaterThan(DateTime.Today.Year));
            SEntMan.GetComponent<PdaComponent>(pda).CurrentDate = firstDate.AddDays(1);
        });

        await RunTicks((int) Math.Ceiling(3 / Server.Timing.TickPeriod.TotalSeconds));
        await Interact();
        await AssertCount(pda, 1);

        await RunTicks((int) Math.Ceiling(2 / Server.Timing.TickPeriod.TotalSeconds));
        await Interact();
        await Server.WaitAssertion(() =>
        {
            var entries = SEntMan.System<NanoGallerySystem>().GetEntries(pda);
            Assert.That(entries, Has.Count.EqualTo(2));
            Assert.That(entries[0].SavedOn, Is.EqualTo(firstDate));
            Assert.That(entries[1].SavedOn, Is.EqualTo(firstDate.AddDays(1)));
            Assert.That(entries[1].SavedAt, Is.GreaterThan(entries[0].SavedAt));
        });
    }

    [Test]
    public async Task GalleryCapacityAndNativeEditMessages()
    {
        await SpawnTarget("PaintCanvasSmall");
        var netPda = await PlaceInHands("PassengerPDA");
        var pda = ToServer(netPda);
        await Server.WaitAssertion(() =>
        {
            var surface = SEntMan.GetComponent<PaintSurfaceComponent>(STarget!.Value);
            // Invalid indices are unsupported and must not consume a slot or the cooldown.
            surface.Image = new PaintImage(surface.Size.X, surface.Size.Y, Color.Red);
            surface.Image.Pixels[0] = 1;
        });
        await Interact();
        await AssertCount(pda, 0);

        await Server.WaitAssertion(() =>
        {
            SEntMan.GetComponent<PaintSurfaceComponent>(STarget!.Value).Image!.Pixels[0] = 0;
        });
        await Interact();
        await AssertCount(pda, 1);

        var cooldownTicks = (int) Math.Ceiling(5 / Server.Timing.TickPeriod.TotalSeconds);
        for (var n = 1; n <= NanoGallerySystem.MaxEntries; n++)
        {
            await RunTicks(cooldownTicks);
            await Interact();
        }

        Guid first = default;
        await Server.WaitAssertion(() =>
        {
            var gallery = SEntMan.System<NanoGallerySystem>();
            var entries = gallery.GetEntries(pda);
            Assert.That(entries, Has.Count.EqualTo(20), "The twenty-first capture must be refused.");
            first = entries[0].ImageId;
            var programs = SEntMan.System<CartridgeLoaderSystem>();
            var cartridge = programs.TryGetProgram<NanoGalleryCartridgeComponent>(pda)!.Value.Owner;
            var loader = SEntMan.GetComponent<CartridgeLoaderComponent>(pda);
            SEntMan.System<SharedUserInterfaceSystem>().OpenUi(pda, PdaUiKey.Key, SPlayer);
            programs.ActivateProgram((pda, loader), cartridge);
        });
        await Pair.RunUntilSynced();
        await SendBui(PdaUiKey.Key, new CartridgeUiMessage(new NanoGalleryEditMessage(first, " New title ")), netPda);
        await Server.WaitAssertion(() =>
        {
            Assert.That(SEntMan.System<NanoGallerySystem>().GetEntries(pda)[0].Title, Is.EqualTo("New title"));
        });

        await SendBui(PdaUiKey.Key, new CartridgeUiMessage(new NanoGalleryEditMessage(first, null)), netPda);
        await AssertCount(pda, 19);
    }

    private async Task AssertCount(EntityUid pda, int count)
    {
        await Server.WaitAssertion(() =>
        {
            Assert.That(SEntMan.System<NanoGallerySystem>().GetEntries(pda), Has.Count.EqualTo(count));
        });
    }
}
