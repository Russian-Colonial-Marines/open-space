#nullable enable
using System.Collections.Generic;
using System.Linq;
using Content.Arcane.Client.DetectiveBoard;
using Content.Arcane.Client.Paper;
using Content.Arcane.Shared.DetectiveBoard;
using Content.Client.UserInterface.Controls;
using Content.Goobstation.Shared.TapeRecorder;
using Content.IntegrationTests.Fixtures.Attributes;
using Content.IntegrationTests.Tests.Interaction;
using Content.Shared._Arcane.TapeRecorder;
using Content.Shared.Containers.ItemSlots;
using Content.Shared.Forensics.Components;
using Content.Shared.Hands.Components;
using Content.Shared.Paper;
using Content.Shared.Speech;
using Content.Shared.Stunnable;
using Content.Shared.ActionBlocker;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Shared;
using Robust.Shared.Containers;
using Robust.Shared.GameObjects;
using Robust.Shared.Localization;
using Robust.Shared.Maths;

namespace Content.IntegrationTests.Tests._Arcane;

public sealed class DetectiveBoardTest : InteractionTest
{
    [Test]
    public async Task CaseFolderKeepsOriginalEvidenceLayoutAndLinksWhenTaken()
    {
        await SpawnTarget("ArcaneDetectiveBoard");
        var board = STarget!.Value;
        await Server.WaitPost(() => SUiSys.OpenUi(board, DetectiveBoardKey.Key, SPlayer));
        await Pair.RunUntilSynced();
        await SendBui(DetectiveBoardKey.Key, new DetectiveBoardCommandMessage(DetectiveCommand.NewCase, text: "Incident 42"));

        var folder = EntityUid.Invalid;
        var netFolder = NetEntity.Invalid;
        await Server.WaitAssertion(() =>
        {
            var containers = SEntMan.System<SharedContainerSystem>();
            Assert.That(containers.TryGetContainer(board, DetectiveBoardComponent.CasesContainer, out var cases), Is.True);
            Assert.That(cases!.ContainedEntities, Has.Count.EqualTo(1));
            folder = cases.ContainedEntities[0];
            netFolder = SEntMan.GetNetEntity(folder);
            Assert.That(SEntMan.GetComponent<DetectiveCaseComponent>(folder).Title, Is.EqualTo("Incident 42"));
        });

        var report = ToServer(await PlaceInHands("ForensicReportPaper"));
        await SendBui(DetectiveBoardKey.Key, new DetectiveBoardCommandMessage(DetectiveCommand.AttachHeld, netFolder));
        await SendBui(DetectiveBoardKey.Key, new DetectiveBoardCommandMessage(DetectiveCommand.Note, netFolder, text: "No paper."));
        var sheet = ToServer(await PlaceInHands("PaperOffice"));
        await Pair.RunUntilSynced();
        await Server.WaitAssertion(() =>
        {
            var containers = SEntMan.System<SharedContainerSystem>();
            Assert.That(containers.TryGetContainer(folder, DetectiveCaseComponent.EvidenceContainer, out var evidence), Is.True);
            Assert.That(HandSys.GetActiveItem(SPlayer), Is.EqualTo(sheet));
            Assert.That(HandSys.CanDrop(SPlayer, sheet), Is.True);
            Assert.That(containers.CanInsert(sheet, evidence!), Is.True);
        });
        await SendBui(DetectiveBoardKey.Key, new DetectiveBoardCommandMessage(DetectiveCommand.AttachHeld, netFolder));
        await Server.WaitAssertion(() =>
        {
            var containers = SEntMan.System<SharedContainerSystem>();
            Assert.That(containers.TryGetContainer(folder, DetectiveCaseComponent.EvidenceContainer, out var evidence), Is.True);
            Assert.That(evidence!.ContainedEntities, Is.EquivalentTo(new[] { report, sheet }));
            Assert.That(SEntMan.GetComponent<DetectiveCaseComponent>(folder).Cards, Has.Count.EqualTo(1));
        });
        await Server.WaitPost(() => SEntMan.EnsureComponent<BlockWritingComponent>(SPlayer));
        await SendBui(DetectiveBoardKey.Key, new DetectiveBoardCommandMessage(DetectiveCommand.Note, netFolder, text: "Cannot write."));
        await Server.WaitAssertion(() =>
        {
            Assert.That(SEntMan.GetComponent<PaperComponent>(sheet).Content, Is.Empty);
            Assert.That(SEntMan.GetComponent<DetectiveCaseComponent>(folder).Cards, Has.Count.EqualTo(1));
            SEntMan.RemoveComponent<BlockWritingComponent>(SPlayer);
        });

        await SendBui(DetectiveBoardKey.Key, new DetectiveBoardCommandMessage(DetectiveCommand.Note, netFolder, text: "[bold]Check locker.[/bold]"));
        await SendBui(DetectiveBoardKey.Key, new DetectiveBoardCommandMessage(DetectiveCommand.Link, netFolder, 1, 2));
        await SendBui(DetectiveBoardKey.Key, new DetectiveBoardCommandMessage(DetectiveCommand.Link, netFolder, 2, 1));
        await SendBui(DetectiveBoardKey.Key, new DetectiveBoardCommandMessage(DetectiveCommand.Link, netFolder, 1, 500));
        await SendBui(DetectiveBoardKey.Key, new DetectiveBoardCommandMessage(DetectiveCommand.Move, netFolder, 1,
            position: new Vector2i(8500, -3)));
        await SendBui(DetectiveBoardKey.Key, new DetectiveBoardCommandMessage(DetectiveCommand.TakeCase, netFolder));

        await Server.WaitAssertion(() =>
        {
            var containers = SEntMan.System<SharedContainerSystem>();
            var data = SEntMan.GetComponent<DetectiveCaseComponent>(folder);
            Assert.That(data.Cards[1].Position, Is.EqualTo(new Vector2i(1050, 0)));
            Assert.That(data.Links, Has.Count.EqualTo(1));
            Assert.That(data.Cards, Has.Count.EqualTo(2));
            Assert.That(data.Cards[1].Item, Is.EqualTo(report));
            Assert.That(data.Cards[2].Item, Is.EqualTo(sheet));
            Assert.That(data.Cards[2].IsNote, Is.True);
            Assert.That(SEntMan.GetComponent<PaperComponent>(sheet).Content, Is.EqualTo("[bold]Check locker.[/bold]"));
            Assert.That(containers.TryGetContainer(folder, DetectiveCaseComponent.EvidenceContainer, out var evidence), Is.True);
            Assert.That(evidence!.ContainedEntities, Is.EquivalentTo(new[] { report, sheet }));
            Assert.That(HandSys.GetActiveItem(SPlayer), Is.EqualTo(folder));
            Assert.That(containers.TryGetContainer(board, DetectiveBoardComponent.CasesContainer, out var cases), Is.True);
            Assert.That(cases!.ContainedEntities, Is.Empty);

            SEntMan.DeleteEntity(folder);
            Assert.That(SEntMan.EntityExists(report), Is.True);
            Assert.That(containers.TryGetContainingContainer(report, out var remaining) &&
                        remaining.ID == DetectiveCaseComponent.EvidenceContainer, Is.False);
        });
    }

    [Test]
    public async Task FolderRemovedWhileViewerIsStunnedClosesStaleBoard()
    {
        await SpawnTarget("ArcaneDetectiveBoard");
        var board = STarget!.Value;
        await Interact();
        await RunTicks(45);
        await SendBui(DetectiveBoardKey.Key,
            new DetectiveBoardCommandMessage(DetectiveCommand.NewCase, text: "Incident 42"));

        await Server.WaitAssertion(() =>
        {
            var containers = SEntMan.System<SharedContainerSystem>();
            Assert.That(containers.TryGetContainer(board, DetectiveBoardComponent.CasesContainer, out var cases), Is.True);
            var folder = cases!.ContainedEntities.Single();
            Assert.That(SUiSys.IsUiOpen(board, DetectiveBoardKey.Key, SPlayer), Is.True);
            SEntMan.EnsureComponent<StunnedComponent>(SPlayer);
            Assert.That(SEntMan.System<ActionBlockerSystem>().CanInteract(SPlayer, board), Is.False);
            Assert.That(containers.Remove(folder, cases, destination: SEntMan.GetCoordinates(TargetCoords)), Is.True);
            Assert.That(SUiSys.IsUiOpen(board, DetectiveBoardKey.Key, SPlayer), Is.False);
        });
    }

    [Test]
    public async Task CaseFolderUiRequiresHoldingButNotTheActiveHand()
    {
        await SpawnTarget("ArcaneDetectiveCase");
        var folder = STarget!.Value;

        await Server.WaitPost(() =>
        {
            HandSys.AddHand((SPlayer, Hands), "hand_left", HandLocation.Left);
            SUiSys.OpenUi(folder, DetectiveBoardKey.Key, SPlayer);
            Assert.That(SUiSys.IsUiOpen(folder, DetectiveBoardKey.Key, SPlayer), Is.False);
        });

        await Pickup();
        await Server.WaitPost(() => SUiSys.OpenUi(folder, DetectiveBoardKey.Key, SPlayer));
        await Pair.RunUntilSynced();
        await SwapHands();

        await Server.WaitAssertion(() =>
        {
            Assert.That(HandSys.GetActiveItem(SPlayer), Is.Not.EqualTo(folder));
            Assert.That(SUiSys.IsUiOpen(folder, DetectiveBoardKey.Key, SPlayer), Is.True);
        });

        await SwapHands();
        await Drop();
        await Server.WaitAssertion(() =>
            Assert.That(SUiSys.IsUiOpen(folder, DetectiveBoardKey.Key, SPlayer), Is.False));
    }

    [Test]
    public async Task BoardLetsYouStartAnotherCaseAfterTakingItsLastFolder()
    {
        await SpawnTarget("ArcaneDetectiveBoard");
        var board = STarget!.Value;

        await Interact();
        await RunTicks(45);
        await Client.WaitAssertion(AssertCanStartCase);

        await SendBui(DetectiveBoardKey.Key, new DetectiveBoardCommandMessage(DetectiveCommand.NewCase, text: "First"));
        var first = NetEntity.Invalid;
        await Server.WaitAssertion(() =>
        {
            var containers = SEntMan.System<SharedContainerSystem>();
            Assert.That(containers.TryGetContainer(board, DetectiveBoardComponent.CasesContainer, out var cases), Is.True);
            Assert.That(cases!.ContainedEntities, Has.Count.EqualTo(1));
            first = SEntMan.GetNetEntity(cases.ContainedEntities[0]);
        });

        await SendBui(DetectiveBoardKey.Key, new DetectiveBoardCommandMessage(DetectiveCommand.TakeCase, first));
        await Server.WaitAssertion(() =>
        {
            var containers = SEntMan.System<SharedContainerSystem>();
            Assert.That(containers.TryGetContainer(board, DetectiveBoardComponent.CasesContainer, out var cases), Is.True);
            Assert.That(cases!.ContainedEntities, Is.Empty);
            Assert.That(HandSys.GetActiveItem(SPlayer), Is.EqualTo(SEntMan.GetEntity(first)));
        });
        await Client.WaitAssertion(AssertCanStartCase);

        await SendBui(DetectiveBoardKey.Key, new DetectiveBoardCommandMessage(DetectiveCommand.NewCase, text: "Second"));
        var second = NetEntity.Invalid;
        await Server.WaitAssertion(() =>
        {
            var containers = SEntMan.System<SharedContainerSystem>();
            Assert.That(containers.TryGetContainer(board, DetectiveBoardComponent.CasesContainer, out var cases), Is.True);
            Assert.That(cases!.ContainedEntities, Has.Count.EqualTo(1));
            var folder = cases.ContainedEntities[0];
            second = SEntMan.GetNetEntity(folder);
            Assert.That(second, Is.Not.EqualTo(first));
            Assert.That(SEntMan.GetComponent<DetectiveCaseComponent>(folder).Title, Is.EqualTo("Second"));
            Assert.That(SEntMan.GetComponent<MetaDataComponent>(folder).EntityName, Is.EqualTo("Second"));
        });

        await SendBui(DetectiveBoardKey.Key, new DetectiveBoardCommandMessage(DetectiveCommand.Rename, second, text: "  "));
        await Server.WaitAssertion(() =>
        {
            var folder = SEntMan.GetEntity(second);
            Assert.That(SEntMan.GetComponent<DetectiveCaseComponent>(folder).Title, Is.Empty);
            var metadata = SEntMan.GetComponent<MetaDataComponent>(folder);
            Assert.That(metadata.EntityName, Is.Not.Empty);
            Assert.That(metadata.EntityName, Is.EqualTo(metadata.EntityPrototype!.Name));
        });

        void AssertCanStartCase()
        {
            Assert.That(TryFindWindow<DetectiveBoardWindow>(out var window), Is.True);
            var button = Buttons(window!).Single(x => x.Name == "NewCaseButton");
            Assert.That(button.Visible, Is.True);
            Assert.That(button.Disabled, Is.False);
        }

        static IEnumerable<Button> Buttons(Control control)
        {
            foreach (var child in control.Children)
            {
                if (child is Button button)
                    yield return button;

                foreach (var descendant in Buttons(child))
                    yield return descendant;
            }
        }
    }

    [Test]
    public async Task EvidenceTitleIsSavedOnTheCardAndCanBeReset()
    {
        await SpawnTarget("ArcaneDetectiveBoard");
        var board = STarget!.Value;
        await Server.WaitPost(() => SUiSys.OpenUi(board, DetectiveBoardKey.Key, SPlayer));
        await Pair.RunUntilSynced();
        await SendBui(DetectiveBoardKey.Key, new DetectiveBoardCommandMessage(DetectiveCommand.NewCase, text: "Titles"));

        var folder = EntityUid.Invalid;
        var netFolder = NetEntity.Invalid;
        await Server.WaitAssertion(() =>
        {
            var containers = SEntMan.System<SharedContainerSystem>();
            Assert.That(containers.TryGetContainer(board, DetectiveBoardComponent.CasesContainer, out var cases), Is.True);
            Assert.That(cases!.ContainedEntities, Has.Count.EqualTo(1));
            folder = cases.ContainedEntities[0];
            netFolder = SEntMan.GetNetEntity(folder);
        });

        var item = ToServer(await PlaceInHands("ForensicReportPaper"));
        var originalName = SEntMan.GetComponent<MetaDataComponent>(item).EntityName;
        await SendBui(DetectiveBoardKey.Key, new DetectiveBoardCommandMessage(DetectiveCommand.AttachHeld, netFolder));
        await SendBui(DetectiveBoardKey.Key, new DetectiveBoardCommandMessage(DetectiveCommand.RenameCard, netFolder, 1,
            text: "  Main lab report  "));
        await SendBui(DetectiveBoardKey.Key, new DetectiveBoardCommandMessage(DetectiveCommand.RenameCard, netFolder, 1,
            text: new string('x', DetectiveBoardRules.TitleLimit + 1)));
        await SendBui(DetectiveBoardKey.Key, new DetectiveBoardCommandMessage(DetectiveCommand.RenameCard, netFolder, 1,
            text: "Bad\nName"));
        await SendBui(DetectiveBoardKey.Key, new DetectiveBoardCommandMessage(DetectiveCommand.TakeCase, netFolder));

        await Server.WaitAssertion(() =>
        {
            Assert.That(SEntMan.GetComponent<DetectiveCaseComponent>(folder).Cards[1].CustomTitle, Is.EqualTo("Main lab report"));
            Assert.That(SEntMan.GetComponent<MetaDataComponent>(item).EntityName, Is.EqualTo(originalName));
            Assert.That(HandSys.GetActiveItem(SPlayer), Is.EqualTo(folder));
            SUiSys.OpenUi(folder, DetectiveBoardKey.Key, SPlayer);
        });
        await Pair.RunUntilSynced();
        await SendBui(DetectiveBoardKey.Key, new DetectiveBoardCommandMessage(DetectiveCommand.RenameCard, netFolder, 1,
            text: ""), target: netFolder);
        await SendBui(DetectiveBoardKey.Key, new DetectiveBoardCommandMessage(DetectiveCommand.Remove, netFolder, 1),
            target: netFolder);
        await Server.WaitAssertion(() =>
        {
            Assert.That(SEntMan.GetComponent<DetectiveCaseComponent>(folder).Cards[1].CustomTitle,
                Is.EqualTo("Main lab report"));
            Assert.That(SEntMan.GetComponent<MetaDataComponent>(item).EntityName, Is.EqualTo(originalName));
        });

        await Interact();
        await SendBui(DetectiveBoardKey.Key, new DetectiveBoardCommandMessage(DetectiveCommand.RenameCard, netFolder, 1,
            text: ""));
        await Server.WaitAssertion(() =>
        {
            Assert.That(SEntMan.GetComponent<DetectiveCaseComponent>(folder).Cards[1].CustomTitle, Is.Empty);
            Assert.That(SEntMan.GetComponent<MetaDataComponent>(item).EntityName, Is.EqualTo(originalName));
        });
    }

    [Test]
    public async Task ClosingCaseSealsItsContentsButKeepsTheFolderTransferable()
    {
        await SpawnTarget("ArcaneDetectiveBoard");
        var board = STarget!.Value;
        await Server.WaitPost(() => SUiSys.OpenUi(board, DetectiveBoardKey.Key, SPlayer));
        await Pair.RunUntilSynced();
        await SendBui(DetectiveBoardKey.Key, new DetectiveBoardCommandMessage(DetectiveCommand.NewCase, text: "Archive"));

        var folder = EntityUid.Invalid;
        var netFolder = NetEntity.Invalid;
        await Server.WaitAssertion(() =>
        {
            var containers = SEntMan.System<SharedContainerSystem>();
            Assert.That(containers.TryGetContainer(board, DetectiveBoardComponent.CasesContainer, out var cases), Is.True);
            Assert.That(cases!.ContainedEntities, Has.Count.EqualTo(1));
            folder = cases.ContainedEntities[0];
            netFolder = SEntMan.GetNetEntity(folder);
        });

        var report = ToServer(await PlaceInHands("ForensicReportPaper"));
        await SendBui(DetectiveBoardKey.Key, new DetectiveBoardCommandMessage(DetectiveCommand.AttachHeld, netFolder));
        var sheet = ToServer(await PlaceInHands("PaperOffice"));
        await SendBui(DetectiveBoardKey.Key, new DetectiveBoardCommandMessage(DetectiveCommand.AttachHeld, netFolder));
        await SendBui(DetectiveBoardKey.Key, new DetectiveBoardCommandMessage(DetectiveCommand.DeleteCase, netFolder));

        await SendBui(DetectiveBoardKey.Key, new DetectiveBoardCommandMessage(DetectiveCommand.Rename, netFolder,
            text: "Should not rename"));
        await SendBui(DetectiveBoardKey.Key, new DetectiveBoardCommandMessage(DetectiveCommand.Note, netFolder,
            text: "Should not write"));
        await SendBui(DetectiveBoardKey.Key, new DetectiveBoardCommandMessage(DetectiveCommand.TakeBlank, netFolder));
        await SendBui(DetectiveBoardKey.Key, new DetectiveBoardCommandMessage(DetectiveCommand.Remove, netFolder, 1));
        await SendBui(DetectiveBoardKey.Key, new DetectiveBoardCommandMessage(DetectiveCommand.Resize, netFolder, 1,
            position: new Vector2i(250, 250), size: new Vector2i(300, 300)));

        var other = ToServer(await PlaceInHands("ForensicReportPaper"));
        await Interact();
        await SendBui(DetectiveBoardKey.Key, new DetectiveBoardCommandMessage(DetectiveCommand.AttachHeld, netFolder));
        await Server.WaitAssertion(() => Assert.That(HandSys.GetActiveItem(SPlayer), Is.EqualTo(other)));
        await Drop();

        await SendBui(DetectiveBoardKey.Key, new DetectiveBoardCommandMessage(DetectiveCommand.TakeCase, netFolder));
        await Server.WaitAssertion(() =>
        {
            Assert.That(HandSys.GetActiveItem(SPlayer), Is.EqualTo(folder));
            var data = SEntMan.GetComponent<DetectiveCaseComponent>(folder);
            Assert.That(data.Sealed, Is.True);
            Assert.That(data.Title, Is.EqualTo("Archive"));
            Assert.That(data.Cards, Has.Count.EqualTo(1));
            Assert.That(data.Cards[1].Position, Is.EqualTo(new Vector2i(12, 12)));
            Assert.That(data.Cards[1].Size, Is.EqualTo(DetectiveBoardRules.CardSize));
            Assert.That(SEntMan.GetComponent<PaperComponent>(sheet).Content, Is.Empty);

            var containers = SEntMan.System<SharedContainerSystem>();
            Assert.That(containers.TryGetContainer(folder, DetectiveCaseComponent.EvidenceContainer, out var evidence), Is.True);
            Assert.That(evidence!.ContainedEntities, Is.EquivalentTo(new[] { report, sheet }));
        });
    }

    [Test]
    public async Task ThreadKeepsTheChosenPinsAndUnlinksByCardPair()
    {
        await SpawnTarget("ArcaneDetectiveBoard");
        var board = STarget!.Value;
        await Server.WaitPost(() => SUiSys.OpenUi(board, DetectiveBoardKey.Key, SPlayer));
        await Pair.RunUntilSynced();
        await SendBui(DetectiveBoardKey.Key, new DetectiveBoardCommandMessage(DetectiveCommand.NewCase, text: "Thread"));

        var folder = EntityUid.Invalid;
        var netFolder = NetEntity.Invalid;
        await Server.WaitAssertion(() =>
        {
            var containers = SEntMan.System<SharedContainerSystem>();
            Assert.That(containers.TryGetContainer(board, DetectiveBoardComponent.CasesContainer, out var cases), Is.True);
            Assert.That(cases!.ContainedEntities, Has.Count.EqualTo(1));
            folder = cases.ContainedEntities[0];
            netFolder = SEntMan.GetNetEntity(folder);
        });

        await PlaceInHands("ForensicReportPaper");
        await SendBui(DetectiveBoardKey.Key, new DetectiveBoardCommandMessage(DetectiveCommand.AttachHeld, netFolder));
        await PlaceInHands("ForensicReportPaper");
        await SendBui(DetectiveBoardKey.Key, new DetectiveBoardCommandMessage(DetectiveCommand.AttachHeld, netFolder));

        // Start on card 2's right pin, finish on card 1's left pin, then try
        // another pair of pins on the same cards. Only the first link survives.
        await SendBui(DetectiveBoardKey.Key, new DetectiveBoardCommandMessage(DetectiveCommand.Link, netFolder, 2, 1,
            firstRight: true, secondRight: false));
        await SendBui(DetectiveBoardKey.Key, new DetectiveBoardCommandMessage(DetectiveCommand.Link, netFolder, 1, 2,
            firstRight: true, secondRight: false));
        await Server.WaitAssertion(() =>
        {
            var links = SEntMan.GetComponent<DetectiveCaseComponent>(folder).Links;
            Assert.That(links, Has.Count.EqualTo(1));
            Assert.That((links[0].First, links[0].Second, links[0].FirstRight, links[0].SecondRight),
                Is.EqualTo((1, 2, false, true)));
        });

        await SendBui(DetectiveBoardKey.Key, new DetectiveBoardCommandMessage(DetectiveCommand.Unlink, netFolder, 2, 1,
            firstRight: false, secondRight: true));
        await Server.WaitAssertion(() =>
            Assert.That(SEntMan.GetComponent<DetectiveCaseComponent>(folder).Links, Is.Empty));
    }

    [Test]
    public async Task CardResizeIsBoundedAndFollowsTheCaseFolder()
    {
        await SpawnTarget("ArcaneDetectiveBoard");
        var board = STarget!.Value;
        await Server.WaitPost(() => SUiSys.OpenUi(board, DetectiveBoardKey.Key, SPlayer));
        await Pair.RunUntilSynced();
        await SendBui(DetectiveBoardKey.Key, new DetectiveBoardCommandMessage(DetectiveCommand.NewCase, text: "Resize"));

        var folder = EntityUid.Invalid;
        var netFolder = NetEntity.Invalid;
        await Server.WaitAssertion(() =>
        {
            var containers = SEntMan.System<SharedContainerSystem>();
            Assert.That(containers.TryGetContainer(board, DetectiveBoardComponent.CasesContainer, out var cases), Is.True);
            Assert.That(cases!.ContainedEntities, Has.Count.EqualTo(1));
            folder = cases.ContainedEntities[0];
            netFolder = SEntMan.GetNetEntity(folder);
        });

        await PlaceInHands("ForensicReportPaper");
        await SendBui(DetectiveBoardKey.Key, new DetectiveBoardCommandMessage(DetectiveCommand.AttachHeld, netFolder));
        await SendBui(DetectiveBoardKey.Key, new DetectiveBoardCommandMessage(DetectiveCommand.Resize, netFolder, 1,
            position: new Vector2i(12, 12), size: new Vector2i(900, 900)));

        await PlaceInHands("ForensicReportPaper");
        await SendBui(DetectiveBoardKey.Key, new DetectiveBoardCommandMessage(DetectiveCommand.AttachHeld, netFolder));
        await Server.WaitAssertion(() =>
        {
            var cards = SEntMan.GetComponent<DetectiveCaseComponent>(folder).Cards;
            Assert.That(cards[1].Size, Is.EqualTo(new Vector2i(450, 300)));
            Assert.That(cards[2].Size, Is.EqualTo(new Vector2i(150, 100)));
            // The first three normal column slots overlap the enlarged first card.
            Assert.That(cards[2].Position, Is.EqualTo(new Vector2i(537, 12)));
        });

        await SendBui(DetectiveBoardKey.Key, new DetectiveBoardCommandMessage(DetectiveCommand.Move, netFolder, 1,
            position: new Vector2i(8500, 8500)));
        await SendBui(DetectiveBoardKey.Key, new DetectiveBoardCommandMessage(DetectiveCommand.Resize, netFolder, 2,
            position: new Vector2i(8500, -3), size: new Vector2i(5, 5)));
        await SendBui(DetectiveBoardKey.Key, new DetectiveBoardCommandMessage(DetectiveCommand.TakeCase, netFolder));

        await Server.WaitAssertion(() =>
        {
            Assert.That(HandSys.GetActiveItem(SPlayer), Is.EqualTo(folder));
            var cards = SEntMan.GetComponent<DetectiveCaseComponent>(folder).Cards;
            Assert.That(cards[1].Position, Is.EqualTo(new Vector2i(750, 420)));
            Assert.That(cards[1].Size, Is.EqualTo(new Vector2i(450, 300)));
            Assert.That(cards[2].Position, Is.EqualTo(new Vector2i(1095, 0)));
            Assert.That(cards[2].Size, Is.EqualTo(new Vector2i(105, 70)));
        });
    }

    [Test]
    public async Task AttachingAfterRemovalUsesAnUnoccupiedPosition()
    {
        await SpawnTarget("ArcaneDetectiveBoard");
        var board = STarget!.Value;
        await Server.WaitPost(() => SUiSys.OpenUi(board, DetectiveBoardKey.Key, SPlayer));
        await Pair.RunUntilSynced();
        await SendBui(DetectiveBoardKey.Key, new DetectiveBoardCommandMessage(DetectiveCommand.NewCase, text: "Placement"));

        var folder = EntityUid.Invalid;
        var netFolder = NetEntity.Invalid;
        await Server.WaitPost(() =>
        {
            var containers = SEntMan.System<SharedContainerSystem>();
            Assert.That(containers.TryGetContainer(board, DetectiveBoardComponent.CasesContainer, out var cases), Is.True);
            Assert.That(cases!.ContainedEntities, Has.Count.EqualTo(1));
            folder = cases.ContainedEntities[0];
            netFolder = SEntMan.GetNetEntity(folder);
        });

        await PlaceInHands("ForensicReportPaper");
        await SendBui(DetectiveBoardKey.Key, new DetectiveBoardCommandMessage(DetectiveCommand.AttachHeld, netFolder));
        await PlaceInHands("ForensicReportPaper");
        await SendBui(DetectiveBoardKey.Key, new DetectiveBoardCommandMessage(DetectiveCommand.AttachHeld, netFolder));
        await SendBui(DetectiveBoardKey.Key, new DetectiveBoardCommandMessage(DetectiveCommand.Remove, netFolder, 1));
        await PlaceInHands("ForensicReportPaper");
        await SendBui(DetectiveBoardKey.Key, new DetectiveBoardCommandMessage(DetectiveCommand.AttachHeld, netFolder));

        await Server.WaitAssertion(() =>
        {
            var cards = SEntMan.GetComponent<DetectiveCaseComponent>(folder).Cards;
            Assert.That(cards.Keys, Is.EquivalentTo(new[] { 2, 3 }));
            var delta = cards[2].Position - cards[3].Position;
            var size = DetectiveBoardRules.CardSize;
            Assert.That(Math.Abs(delta.X) >= size.X || Math.Abs(delta.Y) >= size.Y, Is.True);
        });
    }

    private static PoolSettings RoundCapPair => new()
    {
        Connected = true,
        Dirty = true,
        Fresh = true,
        Destructive = true,
    };

    [Test]
    [PairConfig(nameof(RoundCapPair))]
    public async Task BoardCapsFreeCaseCreationPerBoardAndRound()
    {
        await SpawnTarget("ArcaneDetectiveBoard");
        var board1 = STarget!.Value;
        var netBoard1 = SEntMan.GetNetEntity(board1);
        await Server.WaitPost(() => SUiSys.OpenUi(board1, DetectiveBoardKey.Key, SPlayer));
        await RunTicks(15);
        await Pair.RunUntilSynced();

        await Server.WaitAssertion(() => SeedCases(board1, DetectiveBoardRules.BoardCaseCreationLimit - 1));
        await SendBui(DetectiveBoardKey.Key, new DetectiveBoardCommandMessage(DetectiveCommand.NewCase, text: "Last board case"), netBoard1);

        var firstFolder = NetEntity.Invalid;
        await Server.WaitAssertion(() =>
        {
            var containers = SEntMan.System<SharedContainerSystem>();
            Assert.That(containers.TryGetContainer(board1, DetectiveBoardComponent.CasesContainer, out var cases), Is.True);
            Assert.That(cases!.ContainedEntities, Has.Count.EqualTo(DetectiveBoardRules.BoardCaseCreationLimit));
            firstFolder = SEntMan.GetNetEntity(cases.ContainedEntities[^1]);
        });

        await SendBui(DetectiveBoardKey.Key, new DetectiveBoardCommandMessage(DetectiveCommand.TakeCase, firstFolder), netBoard1);
        await Drop();

        await Client.WaitAssertion(() =>
        {
            Assert.That(TryFindWindow<DetectiveBoardWindow>(out var window), Is.True);
            var button = Descendants<Button>(window!).Single(x => x.Name == "NewCaseButton");
            Assert.That(button.Disabled, Is.True);
        });

        await SendBui(DetectiveBoardKey.Key, new DetectiveBoardCommandMessage(DetectiveCommand.NewCase, text: "Over board cap"), netBoard1);
        await Server.WaitAssertion(() =>
        {
            var containers = SEntMan.System<SharedContainerSystem>();
            Assert.That(containers.TryGetContainer(board1, DetectiveBoardComponent.CasesContainer, out var cases), Is.True);
            Assert.That(cases!.ContainedEntities, Has.Count.EqualTo(DetectiveBoardRules.BoardCaseCreationLimit - 1));
        });

        await PlaceInHands("ArcaneDetectiveCase");
        await Interact();
        await Server.WaitAssertion(() =>
        {
            var containers = SEntMan.System<SharedContainerSystem>();
            Assert.That(containers.TryGetContainer(board1, DetectiveBoardComponent.CasesContainer, out var cases), Is.True);
            Assert.That(cases!.ContainedEntities, Has.Count.EqualTo(DetectiveBoardRules.BoardCaseCreationLimit));
        });
        await CloseBui(DetectiveBoardKey.Key, netBoard1);

        // Prepare the round counter with local server BUI setup in one turn per board.
        // The last permitted command and the first denial below still travel over the network.
        var remaining = DetectiveBoardRules.RoundCaseCreationLimit - DetectiveBoardRules.BoardCaseCreationLimit;
        while (remaining > DetectiveBoardRules.BoardCaseCreationLimit)
        {
            var board = ToServer(await SpawnTarget("ArcaneDetectiveBoard"));
            await Server.WaitAssertion(() =>
            {
                SUiSys.OpenUi(board, DetectiveBoardKey.Key, SPlayer);
                SeedCases(board, DetectiveBoardRules.BoardCaseCreationLimit);
                SUiSys.CloseUi(board, DetectiveBoardKey.Key, SPlayer);
            });
            remaining -= DetectiveBoardRules.BoardCaseCreationLimit;
        }

        // Keep a second board open while the final free case is created elsewhere.
        var observerBoard = ToServer(await SpawnTarget("ArcaneDetectiveBoard"));
        var netObserverBoard = SEntMan.GetNetEntity(observerBoard);
        await Server.WaitPost(() => SUiSys.OpenUi(observerBoard, DetectiveBoardKey.Key, SPlayer));
        await RunTicks(15);
        await Pair.RunUntilSynced();
        DetectiveBoardWindow? observerWindow = null;
        Button? observerNewCaseButton = null;
        await Client.WaitAssertion(() =>
        {
            Assert.That(TryFindWindow<DetectiveBoardWindow>(out observerWindow), Is.True);
            observerNewCaseButton = Descendants<Button>(observerWindow!).Single(x => x.Name == "NewCaseButton");
            Assert.That(observerNewCaseButton.Disabled, Is.False);
        });

        var lastBoard = ToServer(await SpawnTarget("ArcaneDetectiveBoard"));
        var netLastBoard = SEntMan.GetNetEntity(lastBoard);
        await Server.WaitPost(() => SUiSys.OpenUi(lastBoard, DetectiveBoardKey.Key, SPlayer));
        await RunTicks(15);
        await Pair.RunUntilSynced();
        await Server.WaitAssertion(() => SeedCases(lastBoard, remaining - 1));

        await SendBui(DetectiveBoardKey.Key, new DetectiveBoardCommandMessage(DetectiveCommand.NewCase, text: "Last round case"), netLastBoard);

        await Server.WaitAssertion(() =>
        {
            var containers = SEntMan.System<SharedContainerSystem>();
            Assert.That(containers.TryGetContainer(lastBoard, DetectiveBoardComponent.CasesContainer, out var cases), Is.True);
            Assert.That(cases!.ContainedEntities, Has.Count.EqualTo(remaining));
        });
        await Client.WaitAssertion(() =>
        {
            Assert.That(observerWindow!.IsOpen, Is.True);
            Assert.That(observerNewCaseButton!.Disabled, Is.True);
        });

        await SendBui(DetectiveBoardKey.Key, new DetectiveBoardCommandMessage(DetectiveCommand.NewCase, text: "Over round cap"), netObserverBoard);
        await Server.WaitAssertion(() =>
        {
            var containers = SEntMan.System<SharedContainerSystem>();
            Assert.That(containers.TryGetContainer(observerBoard, DetectiveBoardComponent.CasesContainer, out var cases), Is.True);
            Assert.That(cases!.ContainedEntities, Is.Empty);
        });

        void SeedCases(EntityUid board, int count)
        {
            // Use the ordinary server handler and assert that setup really consumed quota.
            // RaiseUiMessage runs the BUI checks without a separate network round trip per case.
            SUiSys.RaiseUiMessage(board, DetectiveBoardKey.Key, new DetectiveBoardCommandMessage(DetectiveCommand.Sync) { Actor = SPlayer });
            for (var i = 0; i < count; i++)
                SUiSys.RaiseUiMessage(board, DetectiveBoardKey.Key,
                    new DetectiveBoardCommandMessage(DetectiveCommand.NewCase, text: $"Setup case {i + 1}") { Actor = SPlayer });

            var containers = SEntMan.System<SharedContainerSystem>();
            Assert.That(containers.TryGetContainer(board, DetectiveBoardComponent.CasesContainer, out var cases), Is.True);
            Assert.That(cases!.ContainedEntities, Has.Count.EqualTo(count));
        }
    }

    [Test]
    public async Task LongBookPreservesContentPastTenThousandCharsAndMarksOversizeTruncation()
    {
        await SpawnTarget("ArcaneDetectiveBoard");
        var board = STarget!.Value;
        var netBoard = SEntMan.GetNetEntity(board);
        await Server.WaitPost(() => SUiSys.OpenUi(board, DetectiveBoardKey.Key, SPlayer));
        await RunTicks(15);
        await Pair.RunUntilSynced();
        await SendBui(DetectiveBoardKey.Key, new DetectiveBoardCommandMessage(DetectiveCommand.NewCase, text: "Long book"), netBoard);

        var folder = EntityUid.Invalid;
        var netFolder = NetEntity.Invalid;
        await Server.WaitAssertion(() =>
        {
            var containers = SEntMan.System<SharedContainerSystem>();
            Assert.That(containers.TryGetContainer(board, DetectiveBoardComponent.CasesContainer, out var cases), Is.True);
            folder = cases!.ContainedEntities.Single();
            netFolder = SEntMan.GetNetEntity(folder);
        });

        var bookContent = new string('a', 10500) + "MARKER-10500";
        await Server.WaitAssertion(() =>
        {
            var book = SEntMan.SpawnAtPosition("BookRandom", SEntMan.GetCoordinates(PlayerCoords));
            Assert.That(SEntMan.GetComponent<PaperComponent>(book).ContentSize, Is.EqualTo(12000));
            Assert.That(HandSys.TryPickup(SPlayer, book, Hands!.ActiveHandId!, false, false, false, Hands), Is.True);
            SEntMan.System<PaperSystem>().SetContent(book, bookContent);
        });
        await Pair.RunUntilSynced();
        await SendBui(DetectiveBoardKey.Key, new DetectiveBoardCommandMessage(DetectiveCommand.AttachHeld, netFolder), netBoard);

        await Client.WaitPost(() =>
        {
            Assert.That(TryFindWindow<DetectiveBoardWindow>(out var window), Is.True);
            window!.RequestOpen(1);
        });
        await RunTicks(15);
        await Pair.RunUntilSynced();

        await Client.WaitAssertion(() =>
        {
            Assert.That(TryFindWindow<ArcanePaperWindow>(out var paperWindow), Is.True);
            var text = paperWindow!.FindControl<RichTextLabel>("WrittenTextLabel").GetMessage();
            Assert.That(text, Does.Contain("MARKER-10500"));
            Assert.That(Descendants<RichTextLabel>(paperWindow).Any(x => x.Name == "PaperTruncationNotice"), Is.False);
            paperWindow.Close();
        });
        await RunTicks(15);

        await SendBui(DetectiveBoardKey.Key, new DetectiveBoardCommandMessage(DetectiveCommand.DeleteCase, netFolder), netBoard);
        await SendBui(DetectiveBoardKey.Key, new DetectiveBoardCommandMessage(DetectiveCommand.TakeCase, netFolder), netBoard);
        await CloseBui(DetectiveBoardKey.Key, netBoard);

        await Server.WaitAssertion(() =>
        {
            Assert.That(HandSys.GetActiveItem(SPlayer), Is.EqualTo(folder));
            SUiSys.OpenUi(folder, DetectiveBoardKey.Key, SPlayer);
        });
        await RunTicks(15);
        await Pair.RunUntilSynced();

        await Client.WaitPost(() =>
        {
            Assert.That(TryFindWindow<DetectiveBoardWindow>(out var window), Is.True);
            window!.RequestOpen(1);
        });
        await RunTicks(15);
        await Pair.RunUntilSynced();

        await Client.WaitAssertion(() =>
        {
            Assert.That(TryFindWindow<ArcanePaperWindow>(out var paperWindow), Is.True);
            var text = paperWindow!.FindControl<RichTextLabel>("WrittenTextLabel").GetMessage();
            Assert.That(text, Does.Contain("MARKER-10500"));
            Assert.That(Descendants<RichTextLabel>(paperWindow).Any(x => x.Name == "PaperTruncationNotice"), Is.False);
            paperWindow.Close();
        });
        await CloseBui(DetectiveBoardKey.Key, netFolder);
        await Drop();

        await Server.WaitPost(() => SUiSys.OpenUi(board, DetectiveBoardKey.Key, SPlayer));
        await RunTicks(15);
        await Pair.RunUntilSynced();
        await SendBui(DetectiveBoardKey.Key, new DetectiveBoardCommandMessage(DetectiveCommand.NewCase, text: "Oversize"), netBoard);

        var folder2 = NetEntity.Invalid;
        await Server.WaitAssertion(() =>
        {
            var containers = SEntMan.System<SharedContainerSystem>();
            Assert.That(containers.TryGetContainer(board, DetectiveBoardComponent.CasesContainer, out var cases), Is.True);
            folder2 = SEntMan.GetNetEntity(cases!.ContainedEntities.Single());

            var oversize = SEntMan.SpawnAtPosition("PaperOffice", SEntMan.GetCoordinates(PlayerCoords));
            var paperComp = SEntMan.GetComponent<PaperComponent>(oversize);
            paperComp.ContentSize = DetectiveBoardRules.PaperTextLimit + 1000;
            Assert.That(HandSys.TryPickup(SPlayer, oversize, Hands!.ActiveHandId!, false, false, false, Hands), Is.True);
            SEntMan.System<PaperSystem>().SetContent(oversize,
                new string('b', DetectiveBoardRules.PaperTextLimit + 500) + "BEYOND-LIMIT");
        });
        await Pair.RunUntilSynced();
        await SendBui(DetectiveBoardKey.Key, new DetectiveBoardCommandMessage(DetectiveCommand.AttachHeld, folder2), netBoard);

        await Client.WaitPost(() =>
        {
            Assert.That(TryFindWindow<DetectiveBoardWindow>(out var window), Is.True);
            window!.RequestOpen(1);
        });
        await RunTicks(15);
        await Pair.RunUntilSynced();

        await Client.WaitAssertion(() =>
        {
            var loc = Client.ResolveDependency<ILocalizationManager>();
            var originalCulture = Client.CfgMan.GetCVar(CVars.LocCultureName);
            try
            {
                Client.CfgMan.SetCVar(CVars.LocCultureName, "en-US");
                Assert.That(TryFindWindow<ArcanePaperWindow>(out var paperWindow), Is.True);
                var text = paperWindow!.FindControl<RichTextLabel>("WrittenTextLabel").GetMessage();
                Assert.That(text, Does.Not.Contain("BEYOND-LIMIT"));

                var notice = Descendants<RichTextLabel>(paperWindow).Single(x => x.Name == "PaperTruncationNotice");
                Assert.That(notice.GetMessage(), Is.EqualTo(loc.GetString("detective-paper-limit")));

                Client.CfgMan.SetCVar(CVars.LocCultureName, "ru-RU");
                Assert.That(notice.GetMessage(), Is.EqualTo(loc.GetString("detective-paper-limit")));
                Assert.That(notice.GetMessage(), Does.Contain("превышает лимит"));
            }
            finally
            {
                Client.CfgMan.SetCVar(CVars.LocCultureName, originalCulture);
            }
        });
    }

    [Test]
    public async Task FingerprintAndTruncatedTapeLocalizeOnClientAndRefreshOnCultureChange()
    {
        await SpawnTarget("ArcaneDetectiveBoard");
        var board = STarget!.Value;
        await Server.WaitPost(() => SUiSys.OpenUi(board, DetectiveBoardKey.Key, SPlayer));
        await RunTicks(15);
        await Pair.RunUntilSynced();
        await SendBui(DetectiveBoardKey.Key, new DetectiveBoardCommandMessage(DetectiveCommand.NewCase, text: "Viewer loc"));

        var netFolder = NetEntity.Invalid;
        await Server.WaitAssertion(() =>
        {
            var containers = SEntMan.System<SharedContainerSystem>();
            Assert.That(containers.TryGetContainer(board, DetectiveBoardComponent.CasesContainer, out var cases), Is.True);
            netFolder = SEntMan.GetNetEntity(cases!.ContainedEntities.Single());

            var pad = SEntMan.SpawnAtPosition("ForensicPad", SEntMan.GetCoordinates(PlayerCoords));
            var padComp = SEntMan.GetComponent<ForensicPadComponent>(pad);
            padComp.Used = true;
            padComp.Sample = "sample-xyz";
            Assert.That(HandSys.TryPickup(SPlayer, pad, Hands!.ActiveHandId!, false, false, false, Hands), Is.True);
        });
        await Pair.RunUntilSynced();
        await SendBui(DetectiveBoardKey.Key, new DetectiveBoardCommandMessage(DetectiveCommand.AttachHeld, netFolder));

        var recorder = EntityUid.Invalid;
        var tape = EntityUid.Invalid;
        await Server.WaitPost(() =>
        {
            var coords = SEntMan.GetCoordinates(PlayerCoords);
            recorder = SEntMan.SpawnAtPosition("TapeRecorder", coords);
            tape = SEntMan.SpawnAtPosition("CassetteTape", coords);
            Assert.That(SEntMan.System<ItemSlotsSystem>().TryInsert(recorder, "cassette_tape", tape, null, excludeUserAudio: true), Is.True);
            SEntMan.EventBus.RaiseLocalEvent(recorder, new ChangeModeTapeRecorderMessage(TapeRecorderMode.Recording));
            var cue = new AudibleTapeEvent(SPlayer, 4f, "arcane-tape-gunshot");
            SEntMan.EventBus.RaiseLocalEvent(SPlayer, ref cue, true);
            // A full playable tape can still exceed the board's display limit with long lines.
            var listen = new ListenEvent(new string('t', 300), SPlayer, "TauCetiBasic");
            for (var i = 0; i < 700; i++)
                SEntMan.EventBus.RaiseLocalEvent(recorder, listen);
        });
        await RunTicks(2);
        await Server.WaitAssertion(() =>
        {
            SEntMan.EventBus.RaiseLocalEvent(recorder, new ChangeModeTapeRecorderMessage(TapeRecorderMode.Stopped));
            Assert.That(SEntMan.System<ItemSlotsSystem>().TryEject(recorder, "cassette_tape", SPlayer, out _, excludeUserAudio: true), Is.True);
            var data = SEntMan.GetComponent<TapeCassetteComponent>(tape).RecordedData;
            Assert.That(data, Has.Count.EqualTo(256));
            // Model a retained suffix followed by an appended replacement at an earlier time.
            foreach (var line in data)
                line.Timestamp += 10;
            Assert.That(data[0].CueText?.Id, Is.EqualTo("arcane-tape-gunshot"));
            Assert.That(data[0].Message, Is.Empty);
            data[1].Timestamp = 8;
            data[1].Message = "retained later";
            data[2].Message = "literal arcane-tape-gunshot";
            data[^1].Timestamp = 0;
            data[^1].Message = "replacement first";
            Assert.That(HandSys.TryPickup(SPlayer, tape, Hands!.ActiveHandId!, false, false, false, Hands), Is.True);
        });
        await Pair.RunUntilSynced();
        await SendBui(DetectiveBoardKey.Key, new DetectiveBoardCommandMessage(DetectiveCommand.AttachHeld, netFolder));

        await Client.WaitPost(() =>
        {
            Assert.That(TryFindWindow<DetectiveBoardWindow>(out var window), Is.True);
            window!.RequestOpen(1);
        });
        await RunTicks(15);
        await Pair.RunUntilSynced();

        await Client.WaitAssertion(() =>
        {
            var loc = Client.ResolveDependency<ILocalizationManager>();
            var originalCulture = Client.CfgMan.GetCVar(CVars.LocCultureName);
            try
            {
                Client.CfgMan.SetCVar(CVars.LocCultureName, "en-US");
                Assert.That(TryFindWindow<DetectiveBoardWindow>(out var boardWindow), Is.True);
                var viewer = UiMan.WindowRoot.Children.OfType<FancyWindow>().Single(w => w != boardWindow && w.IsOpen);
                var sampleLabels = Descendants<RichTextLabel>(viewer).Select(l => l.GetMessage() ?? "").ToArray();
                Assert.That(sampleLabels, Has.Some.EqualTo(loc.GetString("forensic-pad-sample", ("sample", "sample-xyz"))));
                Assert.That(sampleLabels, Has.Some.Contain("It has a sample: sample-xyz"));

                Client.CfgMan.SetCVar(CVars.LocCultureName, "ru-RU");
                sampleLabels = Descendants<RichTextLabel>(viewer).Select(l => l.GetMessage() ?? "").ToArray();
                Assert.That(sampleLabels, Has.Some.EqualTo(loc.GetString("forensic-pad-sample", ("sample", "sample-xyz"))));
                Assert.That(sampleLabels, Has.Some.Contain("Она содержит образец: sample-xyz"));

                viewer.Close();
            }
            finally
            {
                Client.CfgMan.SetCVar(CVars.LocCultureName, originalCulture);
            }
        });
        await RunTicks(15);

        await Client.WaitPost(() =>
        {
            Assert.That(TryFindWindow<DetectiveBoardWindow>(out var window), Is.True);
            window!.RequestOpen(2);
        });
        await RunTicks(15);
        await Pair.RunUntilSynced();

        await Client.WaitAssertion(() =>
        {
            var loc = Client.ResolveDependency<ILocalizationManager>();
            var originalCulture = Client.CfgMan.GetCVar(CVars.LocCultureName);
            try
            {
                Client.CfgMan.SetCVar(CVars.LocCultureName, "en-US");
                Assert.That(TryFindWindow<DetectiveBoardWindow>(out var boardWindow), Is.True);
                var viewer = UiMan.WindowRoot.Children.OfType<FancyWindow>().Single(w => w != boardWindow && w.IsOpen);
                var labels = Descendants<RichTextLabel>(viewer).ToArray();
                var transcript = labels.Select(label => label.GetMessage() ?? "").Single(text => text.Contains("retained later"));
                Assert.That(transcript.IndexOf("replacement first", System.StringComparison.Ordinal), Is.GreaterThanOrEqualTo(0));
                Assert.That(transcript.IndexOf("replacement first", System.StringComparison.Ordinal),
                    Is.LessThan(transcript.IndexOf("retained later", System.StringComparison.Ordinal)));
                Assert.That(transcript, Does.Contain("Sound: Gunshot"));
                Assert.That(transcript, Does.Contain("literal arcane-tape-gunshot"));
                var notice = labels.Single(x => x.Name == "TranscriptTruncationNotice");
                Assert.That(notice.GetMessage(), Is.EqualTo(loc.GetString("detective-transcript-limit")));
                Assert.That(notice.GetMessage(), Does.Contain("exceeds the display limit"));

                Client.CfgMan.SetCVar(CVars.LocCultureName, "ru-RU");
                Assert.That(notice.GetMessage(), Is.EqualTo(loc.GetString("detective-transcript-limit")));
                Assert.That(notice.GetMessage(), Does.Contain("не помещается целиком"));
                transcript = labels.Select(label => label.GetMessage() ?? "").Single(text => text.Contains("retained later"));
                Assert.That(transcript, Does.Contain("Звук: Выстрел"));
                Assert.That(transcript, Does.Not.Contain("Sound: Gunshot"));
                Assert.That(transcript, Does.Contain("literal arcane-tape-gunshot"));
                Assert.That(transcript.Length, Is.LessThanOrEqualTo(DetectiveBoardRules.DetailPageLimit));
            }
            finally
            {
                Client.CfgMan.SetCVar(CVars.LocCultureName, originalCulture);
            }
        });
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
