using System.Linq;
using Content.Arcane.Shared.DetectiveBoard;
using Content.IntegrationTests.Tests.Interaction;
using Content.Shared.CartridgeLoader;
using Content.Shared.CartridgeLoader.Cartridges;
using Content.Shared.Hands.Components;
using Content.Shared.Paper;
using Content.Shared.PDA;
using Robust.Shared.Containers;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests._Arcane;

public sealed class DetectiveEvidenceIntakeTest : InteractionTest
{
    [Test]
    public async Task AttachesPdaPrintoutToTheOnlyCaseWithoutOpeningBoardFirst()
    {
        await SpawnTarget("ArcaneDetectiveBoard");
        var board = STarget!.Value;
        await Server.WaitPost(() => SUiSys.OpenUi(board, DetectiveBoardKey.Key, SPlayer));
        await Pair.RunUntilSynced();
        await SendBui(DetectiveBoardKey.Key, new DetectiveBoardCommandMessage(DetectiveCommand.NewCase, text: "Task report"));
        await CloseBui(DetectiveBoardKey.Key);

        await Server.WaitPost(() => HandSys.AddHand((SPlayer, Hands), "hand_left", HandLocation.Left));
        var pda = await PlaceInHands("DetectivePDA");
        await Server.WaitAssertion(() =>
        {
            var owner = SEntMan.GetEntity(pda);
            var loader = SEntMan.System<CartridgeLoaderSystem>();
            var program = loader.TryGetProgram<NanoTaskCartridgeComponent>(owner);
            Assert.That(program, Is.Not.Null);
            loader.ActivateProgram((owner, SEntMan.GetComponent<CartridgeLoaderComponent>(owner)), program!.Value.Owner);
            SUiSys.OpenUi(owner, PdaUiKey.Key, SPlayer);
        });
        await Pair.RunUntilSynced();
        await SendBui(PdaUiKey.Key, new CartridgeUiMessage(new NanoTaskUiMessageEvent(
            new NanoTaskPrintTask(new NanoTaskItem("Check the locker", "Detective", false, NanoTaskPriority.High)))), pda);
        await CloseBui(PdaUiKey.Key, pda);

        var receipt = EntityUid.Invalid;
        await Server.WaitAssertion(() =>
        {
            receipt = HandSys.EnumerateHeld((SPlayer, Hands))
                .Single(item => SEntMan.HasComponent<NanoTaskPrintedComponent>(item));
            Assert.That(SEntMan.GetComponent<PaperComponent>(receipt).Content, Does.Contain("Check the locker"));
        });

        await SwapHands();
        await Server.WaitAssertion(() => Assert.That(HandSys.GetActiveItem(SPlayer), Is.EqualTo(receipt)));
        await Interact();
        await Server.WaitAssertion(() =>
        {
            var containers = SEntMan.System<SharedContainerSystem>();
            Assert.That(containers.TryGetContainer(board, DetectiveBoardComponent.CasesContainer, out var cases), Is.True);
            var folder = cases!.ContainedEntities.Single();
            var card = SEntMan.GetComponent<DetectiveCaseComponent>(folder).Cards.Values.Single();
            Assert.That(card.Item, Is.EqualTo(receipt));
            Assert.That(containers.TryGetContainingContainer(receipt, out var evidence), Is.True);
            Assert.That(evidence!.Owner, Is.EqualTo(folder));
        });
    }

    [Test]
    public async Task PrintedFormatsRemainEvidenceAndOnlyPlainPaperAddsNoteStock()
    {
        await SpawnTarget("ArcaneDetectiveBoard");
        var board = STarget!.Value;
        await Server.WaitPost(() => SUiSys.OpenUi(board, DetectiveBoardKey.Key, SPlayer));
        await Pair.RunUntilSynced();
        await SendBui(DetectiveBoardKey.Key, new DetectiveBoardCommandMessage(DetectiveCommand.NewCase, text: "Documents"));

        var folder = EntityUid.Invalid;
        var folderNet = NetEntity.Invalid;
        await Server.WaitAssertion(() =>
        {
            var containers = SEntMan.System<SharedContainerSystem>();
            Assert.That(containers.TryGetContainer(board, DetectiveBoardComponent.CasesContainer, out var cases), Is.True);
            folder = cases!.ContainedEntities.Single();
            folderNet = SEntMan.GetNetEntity(folder);
        });

        var analyzer = ToServer(await PlaceInHands("PaperArtifactAnalyzer"));
        await SendBui(DetectiveBoardKey.Key, new DetectiveBoardCommandMessage(DetectiveCommand.AttachHeld, folderNet));
        var cargo = ToServer(await PlaceInHands("PaperCargoInvoice"));
        await SendBui(DetectiveBoardKey.Key, new DetectiveBoardCommandMessage(DetectiveCommand.AttachHeld, folderNet));
        var request = ToServer(await PlaceInHands("PaperAcquisitionSlipScience"));
        await SendBui(DetectiveBoardKey.Key, new DetectiveBoardCommandMessage(DetectiveCommand.AttachHeld, folderNet));
        var genetics = ToServer(await PlaceInHands("PaperGeneticsScanner"));
        await SendBui(DetectiveBoardKey.Key, new DetectiveBoardCommandMessage(DetectiveCommand.AttachHeld, folderNet));
        var diagnosis = ToServer(await PlaceInHands("DiagnosisReportPaper"));
        await SendBui(DetectiveBoardKey.Key, new DetectiveBoardCommandMessage(DetectiveCommand.AttachHeld, folderNet));
        var access = ToServer(await PlaceInHands("PaperAccessLogs"));
        await SendBui(DetectiveBoardKey.Key, new DetectiveBoardCommandMessage(DetectiveCommand.AttachHeld, folderNet));
        var fax = EntityUid.Invalid;
        await Server.WaitAssertion(() =>
        {
            // The test hand helper prefers stack IDs, and Paper is also the ID of a material stack.
            fax = SEntMan.SpawnAtPosition("Paper", SEntMan.GetCoordinates(PlayerCoords));
            Assert.That(HandSys.TryPickup(SPlayer, fax, Hands.ActiveHandId!, false, false, false, Hands), Is.True);
            SEntMan.System<PaperSystem>().SetContent(fax, "Fax: witness statement");
            Assert.That(SEntMan.GetComponent<PaperComponent>(fax).Content, Is.EqualTo("Fax: witness statement"));
            Assert.That(HandSys.GetActiveItem(SPlayer), Is.EqualTo(fax));
        });
        await Pair.RunUntilSynced();
        await Interact();
        await Server.WaitAssertion(() =>
        {
            var caseData = SEntMan.GetComponent<DetectiveCaseComponent>(folder);
            Assert.That(caseData.Cards.Values.Any(card => card.Item == fax), Is.True,
                "Plain paper with a fax message should become an evidence card.");
        });
        var blank = ToServer(await PlaceInHands("PaperOffice"));
        await Interact();

        await Server.WaitAssertion(() =>
        {
            var cards = SEntMan.GetComponent<DetectiveCaseComponent>(folder).Cards.Values.Select(card => card.Item);
            Assert.That(cards, Is.EquivalentTo(new[] { analyzer, cargo, request, genetics, diagnosis, access, fax }));
            var containers = SEntMan.System<SharedContainerSystem>();
            Assert.That(containers.TryGetContainingContainer(blank, out var evidence), Is.True);
            Assert.That(evidence!.Owner, Is.EqualTo(folder));
        });
    }
}
