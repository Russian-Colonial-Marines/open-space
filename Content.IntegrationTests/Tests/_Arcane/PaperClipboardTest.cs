#nullable enable
using System.Linq;
using Content.Arcane.Client.Clipboard;
using Content.Arcane.Client.Paper;
using Content.Arcane.Shared.Clipboard;
using Content.Arcane.Shared.Paper;
using Content.Client.Paper.UI;
using Content.Client.Popups;
using Content.IntegrationTests.Tests.Interaction;
using Content.Shared.Paper;
using Content.Shared.Storage;
using Content.Shared.Storage.EntitySystems;
using Content.Trauma.Shared.Paper;
using Robust.Client.GameObjects;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Shared;
using Robust.Shared.Containers;
using Robust.Shared.GameObjects;
using Robust.Shared.Input;
using Robust.Shared.Localization;

namespace Content.IntegrationTests.Tests._Arcane;

public sealed class PaperClipboardTest : InteractionTest
{
    [Test]
    public async Task KeyboardRenameAndEjectKeepFocusOnAnAvailableDocument()
    {
        await SpawnTarget("BoxFolderClipboardEmpty");
        var first = await InsertPaper();
        var second = await InsertPaper();
        await Server.WaitPost(() =>
        {
            var meta = SEntMan.System<MetaDataSystem>();
            meta.SetEntityName(SEntMan.GetEntity(first), "First sheet");
            meta.SetEntityName(SEntMan.GetEntity(second), "Second sheet");
        });
        await InteractUsing("Pen");
        await Activate();
        await Pair.RunUntilSynced();

        await Press(EngineKeyFunctions.TextTabComplete);
        await AssertTitleFocus("First sheet");

        await OpenRename();
        await Press(EngineKeyFunctions.TextSelectAll);
        await Press(EngineKeyFunctions.TextBackspace);
        await Press(EngineKeyFunctions.TextSubmit);
        await Client.WaitAssertion(() => Assert.That(UiMan.KeyboardFocused, Is.InstanceOf<LineEdit>()));
        await Press(EngineKeyFunctions.TextTabComplete);
        await Client.WaitAssertion(() => Assert.That(UiMan.KeyboardFocused,
            Is.InstanceOf<Button>().With.Property("Text").EqualTo(Loc.GetString("paper-clipboard-cancel"))));
        await Press(EngineKeyFunctions.TextSubmit);
        await AssertTitleFocus("First sheet");

        await OpenRename();
        await Press(EngineKeyFunctions.TextReleaseFocus);
        await AssertTitleFocus("First sheet");

        await OpenRename();
        await Client.WaitPost(() => ((LineEdit) UiMan.KeyboardFocused!).Text = "Renamed sheet");
        await Press(EngineKeyFunctions.TextSubmit);
        await RunTicks(15);
        await AssertTitleFocus("Renamed sheet");

        await Press(EngineKeyFunctions.TextTabComplete); // Write
        await Press(EngineKeyFunctions.TextTabComplete); // Rename
        await Press(EngineKeyFunctions.TextTabComplete); // Eject
        await Press(EngineKeyFunctions.TextSubmit);
        await RunTicks(15);
        await Client.WaitAssertion(() =>
        {
            Assert.That(UiMan.KeyboardFocused, Is.Not.Null);
            Assert.That(UiMan.KeyboardFocused!.VisibleInTree, Is.True);
        });
        await CloseBui(PaperClipboardUiKey.Key);

        async Task OpenRename()
        {
            await Press(EngineKeyFunctions.TextTabComplete); // Write
            await Press(EngineKeyFunctions.TextTabComplete); // Rename
            await Press(EngineKeyFunctions.TextSubmit);
            await Client.WaitAssertion(() => Assert.That(UiMan.KeyboardFocused, Is.InstanceOf<LineEdit>()));
        }

        Task AssertTitleFocus(string name) => Client.WaitAssertion(() => Assert.That(UiMan.KeyboardFocused,
            Is.InstanceOf<Label>().With.Property("Text").EqualTo(name)));

        async Task Press(BoundKeyFunction function)
        {
            Control focused = null!;
            await Client.WaitPost(() => focused = UiMan.KeyboardFocused!);
            Assert.That(focused, Is.Not.Null);
            await ClickControl(focused, function);
        }
    }

    [Test]
    public async Task HeldClipboardOpensTheContainedPaperAndClosesItWithTheList()
    {
        await SpawnTarget("BoxFolderClipboardEmpty");
        var sheet = await InsertPaper();
        await Server.WaitAssertion(() => Assert.That(HandSys.TryPickup(SPlayer, STarget!.Value), Is.True));
        await Activate();
        await Pair.RunUntilSynced();

        await SendBui(PaperClipboardUiKey.Key, new PaperClipboardMessage(PaperClipboardAction.Read, sheet));
        Assert.That(TryGetBui(PaperComponent.PaperUiKey.Key, out var paperWindow, sheet), Is.True);
        Assert.That(paperWindow, Is.TypeOf<ArcanePaperBoundUserInterface>());

        await CloseBui(PaperClipboardUiKey.Key);
        Assert.That(TryGetBui(PaperComponent.PaperUiKey.Key, out _, sheet, shouldSucceed: false), Is.False);
    }

    [Test]
    public async Task ListSignUsesTheNormalSignatureStampAndCurrentPen()
    {
        await SpawnTarget("BoxFolderClipboardEmpty");
        var sheet = await InsertPaper();
        var serverSheet = SEntMan.GetEntity(sheet);
        await Server.WaitPost(() => SEntMan.System<MetaDataSystem>().SetEntityName(SPlayer, "Urist Signer"));
        await Activate();
        await Pair.RunUntilSynced();

        await Sign();
        var heldPen = await PlaceInHands("Pen");
        await Server.WaitAssertion(() =>
        {
            var paper = SEntMan.GetComponent<PaperComponent>(serverSheet);
            Assert.That(paper.StampedBy, Is.Empty);
            // The native alternative signature action must not inherit list access for a held pen.
            Assert.That(SEntMan.System<SignatureSystem>().TrySignPaper(
                (serverSheet, paper), SPlayer, SEntMan.GetEntity(heldPen)), Is.False);
            Assert.That(paper.StampedBy, Is.Empty);
        });

        await Interact(); // Attach the same pen before signing from the list.
        await Sign();
        await Sign(); // Same name: exactly one imprint, no duplicate confirmation.
        await Server.WaitAssertion(() =>
        {
            var paper = SEntMan.GetComponent<PaperComponent>(serverSheet);
            Assert.That(paper.StampState, Is.EqualTo("paper_stamp-signature"));
            Assert.That(paper.StampedBy.Single().StampedName, Is.EqualTo("Urist Signer"));
            Assert.That(SEntMan.System<SignatureSystem>().TrySignPaper(
                (serverSheet, paper), SPlayer, SEntMan.GetEntity(heldPen), predicted: false), Is.False);
        });

        await Server.WaitPost(() => SEntMan.System<MetaDataSystem>().SetEntityName(SPlayer, "Urist Witness"));
        await Sign();
        await Server.WaitAssertion(() => Assert.That(
            SEntMan.GetComponent<PaperComponent>(serverSheet).StampedBy.Select(stamp => stamp.StampedName),
            Is.EqualTo(new[] { "Urist Signer", "Urist Witness" })));
        await CloseBui(PaperClipboardUiKey.Key);

        Task Sign() => SendBui(PaperClipboardUiKey.Key, new PaperClipboardMessage(PaperClipboardAction.Sign, sheet));
    }

    [Test]
    public async Task ListReplicatesPrototypeNamesAndLiteralOverridesSeparately()
    {
        await SpawnTarget("BoxFolderClipboardEmpty");
        var sheet = await InsertPaper();
        await InteractUsing("Pen");
        await Activate();
        await Pair.RunUntilSynced();

        await Client.WaitAssertion(() =>
        {
            Assert.That(CUiSys.TryGetUiState<PaperClipboardState>(CTarget!.Value, PaperClipboardUiKey.Key, out var state), Is.True);
            Assert.That(state!.Pen, Is.EqualTo(new PaperClipboardName("Pen", null)));
            Assert.That(state.Papers.Single().Name, Is.EqualTo(new PaperClipboardName("Paper", null)));
        });

        const string literal = "[bold]Shift note[/bold]";
        await SendBui(PaperClipboardUiKey.Key, new PaperClipboardMessage(PaperClipboardAction.Rename, sheet, literal, new PaperClipboardName("Paper", null)));
        await Pair.RunUntilSynced();

        await Client.WaitAssertion(() =>
        {
            Assert.That(CUiSys.TryGetUiState<PaperClipboardState>(CTarget!.Value, PaperClipboardUiKey.Key, out var state), Is.True);
            Assert.That(state!.Papers.Single().Name, Is.EqualTo(new PaperClipboardName(null, literal)));
        });
        await Server.WaitPost(() =>
        {
            var meta = SEntMan.System<MetaDataSystem>();
            meta.SetEntityName(SEntMan.GetEntity(sheet), "Externally renamed sheet");
            var clipboard = SEntMan.System<SharedPaperClipboardSystem>();
            meta.SetEntityName(clipboard.GetPen(STarget!.Value)!.Value, "Externally renamed pen");
        });
        await Pair.RunUntilSynced();
        await Client.WaitAssertion(() =>
        {
            Assert.That(CUiSys.TryGetUiState<PaperClipboardState>(CTarget!.Value, PaperClipboardUiKey.Key, out var state), Is.True);
            Assert.That(state!.Pen, Is.EqualTo(new PaperClipboardName(null, "Externally renamed pen")));
            Assert.That(state.Papers.Single().Name, Is.EqualTo(new PaperClipboardName(null, "Externally renamed sheet")));
        });
        await CloseBui(PaperClipboardUiKey.Key);
    }

    [Test]
    public async Task RenameRefreshesAnUntouchedPrototypeTitleWithoutReplacingDraft()
    {
        await SpawnTarget("BoxFolderClipboardEmpty");
        await InsertPaper();
        await InteractUsing("Pen");
        await Activate();
        await Pair.RunUntilSynced();

        LineEdit title = null!;
        ContainerButton action = null!;
        await Client.WaitAssertion(() =>
        {
            var window = GetControlFromChildren<PaperClipboardWindow>(_ => true, UiMan.WindowRoot);
            title = GetControlFromChildren<LineEdit>(edit => edit.PlaceHolder == Loc.GetString("paper-clipboard-new-title"), window);
            action = GetControlFromChildren<ContainerButton>(button => button.ToolTip == Loc.GetString("paper-clipboard-rename"), window);
        });
        await ClickControl(action);

        var savedCulture = Client.CfgMan.GetCVar(CVars.LocCultureName);
        try
        {
            await Client.WaitAssertion(() =>
            {
                var loc = Client.ResolveDependency<ILocalizationManager>();
                var current = loc.DefaultCulture!.Name;
                var alternate = current == "ru-RU" ? "en-US" : "ru-RU";
                var initial = loc.GetEntityData("Paper").Name;
                Assert.That(title.Text, Is.EqualTo(initial));

                Client.CfgMan.SetCVar(CVars.LocCultureName, alternate);
                var translated = loc.GetEntityData("Paper").Name;
                Assert.That(translated, Is.Not.EqualTo(initial), "The two fixture locales must actually differ.");
                Assert.That(title.Text, Is.EqualTo(translated));

                title.Text = string.Empty;
                Client.CfgMan.SetCVar(CVars.LocCultureName, current);
                Assert.That(title.Text, Is.Empty, "A deliberately emptied draft is still a draft.");

                title.Text = "Shift notes";
                Client.CfgMan.SetCVar(CVars.LocCultureName, alternate);
                Assert.That(title.Text, Is.EqualTo("Shift notes"));
            });
        }
        finally
        {
            await Client.WaitPost(() => Client.CfgMan.SetCVar(CVars.LocCultureName, savedCulture));
            await CloseBui(PaperClipboardUiKey.Key);
        }
    }

    [Test]
    public async Task StockStorageCanWriteWithHeldPenUnlessDocumentListAlsoRequiresAttachedPen()
    {
        await SpawnTarget("BoxFolderQmClipboard");
        var sheet = await InsertPaper();
        var serverSheet = SEntMan.GetEntity(sheet);
        await PlaceInHands("Pen");
        await Server.WaitPost(() => SEntMan.System<SharedStorageSystem>().OpenStorageUI(STarget!.Value, SPlayer));
        await Pair.RunUntilSynced();
        Assert.That(TryGetBui(StorageComponent.StorageUiKey.Key, out _), Is.True);

        await ClickStoredPaper();
        Assert.That(TryGetBui(PaperComponent.PaperUiKey.Key, out _, sheet), Is.True);
        // A stock-storage editor does not lose its access when the other window closes.
        await Server.WaitPost(() => SUiSys.OpenUi(STarget!.Value, PaperClipboardUiKey.Key, SPlayer));
        await Pair.RunUntilSynced();
        Assert.That(TryGetBui(PaperClipboardUiKey.Key, out _), Is.True);
        await CloseBui(PaperClipboardUiKey.Key);
        Assert.That(TryGetBui(PaperComponent.PaperUiKey.Key, out _, sheet), Is.True);

        uint revision = 0;
        await Server.WaitPost(() => revision = SEntMan.GetComponent<PaperComponent>(serverSheet).ContentRevision);
        await SendBui(PaperComponent.PaperUiKey.Key, new PaperComponent.PaperInputTextMessage("Supply orders", expectedRevision: revision), sheet);
        await Server.WaitAssertion(() => Assert.That(SEntMan.GetComponent<PaperComponent>(serverSheet).Content, Is.EqualTo("Supply orders")));
        await CloseBui(PaperComponent.PaperUiKey.Key, sheet);

        await Server.WaitPost(() => SUiSys.OpenUi(STarget!.Value, PaperClipboardUiKey.Key, SPlayer));
        await Pair.RunUntilSynced();
        Assert.That(TryGetBui(PaperClipboardUiKey.Key, out _), Is.True);
        Assert.That(TryGetBui(StorageComponent.StorageUiKey.Key, out _), Is.True);
        await ClickStoredPaper();
        Assert.That(TryGetBui(PaperComponent.PaperUiKey.Key, out _, sheet, shouldSucceed: false), Is.False);
        await CloseBui(PaperClipboardUiKey.Key);
        await CloseBui(StorageComponent.StorageUiKey.Key);

        async Task ClickStoredPaper()
        {
            await Client.WaitPost(() => CEntMan.RaisePredictiveEvent(new StorageInteractWithItemEvent(sheet, Target!.Value)));
            await RunTicks(15);
        }
    }

    [Test]
    public async Task DisallowedWritesReportTheSpecificReasonOnce()
    {
        await SpawnTarget("BoxFolderClipboardEmpty");
        var sheet = await InsertPaper();
        var serverSheet = SEntMan.GetEntity(sheet);
        await InteractUsing("Pen");
        await Activate();
        await Pair.RunUntilSynced();

        string blocked = string.Empty, tamperProof = string.Empty, generic = string.Empty;
        await Server.WaitPost(() =>
        {
            var blocker = SEntMan.EnsureComponent<BlockWritingComponent>(SPlayer);
            blocked = Loc.GetString(blocker.FailWriteMessage);
            tamperProof = Loc.GetString("paper-tamper-proof-modified-message");
            generic = Loc.GetString("paper-clipboard-cannot-edit");
        });

        await SendBui(PaperClipboardUiKey.Key, new PaperClipboardMessage(PaperClipboardAction.Write, sheet));
        Assert.That(TryGetBui(PaperComponent.PaperUiKey.Key, out _, sheet, shouldSucceed: false), Is.False);
        await CheckPopups(blocked, 1);

        await SendBui(PaperClipboardUiKey.Key, new PaperClipboardMessage(PaperClipboardAction.Rename, sheet, "Should not change"));
        await CheckPopups(blocked, 2);
        await Server.WaitPost(() =>
        {
            Assert.That(SEntMan.GetComponent<MetaDataComponent>(serverSheet).EntityName, Is.Not.EqualTo("Should not change"));
            SEntMan.RemoveComponent<BlockWritingComponent>(SPlayer);
            SEntMan.GetComponent<PaperComponent>(serverSheet).EditingDisabled = true;
        });

        await SendBui(PaperClipboardUiKey.Key, new PaperClipboardMessage(PaperClipboardAction.Write, sheet));
        Assert.That(TryGetBui(PaperComponent.PaperUiKey.Key, out _, sheet, shouldSucceed: false), Is.False);
        await CheckPopups(tamperProof, 1);
        await CloseBui(PaperClipboardUiKey.Key);

        Task CheckPopups(string message, int count) => Client.WaitAssertion(() =>
        {
            var popups = CEntMan.System<PopupSystem>().WorldLabels;
            // The client wraps the message with its repeat count when identical popups stack.
            Assert.That(popups.Where(popup => popup.Text.Contains(message, StringComparison.Ordinal))
                .Sum(popup => popup.Repeats), Is.EqualTo(count));
            Assert.That(popups.Any(popup => popup.Text.Contains(generic, StringComparison.Ordinal)), Is.False);
        });
    }

    [Test]
    public async Task EditSignAndEjectUseTheOriginalPaperAndRequireTheAttachedPen()
    {
        const string original = "[bold]Shift record[/bold]\n[signature]";
        const string edited = "[bold]Cargo shift record[/bold]\n[signature]";
        const string signed = "[bold]Cargo shift record[/bold]\nUrist Reader";
        const string renamed = "Cargo shift record";

        await SpawnTarget("BoxFolderClipboardEmpty");
        var sheet = await InsertPaper();
        var serverSheet = SEntMan.GetEntity(sheet);
        await Server.WaitPost(() =>
        {
            SEntMan.System<PaperSystem>().SetContent(serverSheet, original);
            SEntMan.System<MetaDataSystem>().SetEntityName(SPlayer, "Urist Reader");
        });
        await Activate();
        await Pair.RunUntilSynced();
        Assert.That(TryGetBui(PaperClipboardUiKey.Key, out var board), Is.True);
        Assert.That(board, Is.TypeOf<PaperClipboardBoundUserInterface>());

        // Readers need no pen. A pen held in hand does not unlock editing of a clipped sheet.
        await Command(PaperClipboardAction.Read);
        Assert.That(TryGetBui(PaperComponent.PaperUiKey.Key, out var paperWindow, sheet), Is.True);
        Assert.That(paperWindow, Is.TypeOf<ArcanePaperBoundUserInterface>());
        await PlaceInHands("Pen");
        await Command(PaperClipboardAction.Rename, "Must not change");
        await SendBui(PaperComponent.PaperUiKey.Key, new PaperFieldMessage(PaperFieldKind.Signature, 0, "", original), sheet);
        await Server.WaitAssertion(() =>
        {
            Assert.That(SEntMan.GetComponent<PaperComponent>(serverSheet).Content, Is.EqualTo(original));
            Assert.That(SEntMan.GetComponent<MetaDataComponent>(serverSheet).EntityName, Is.Not.EqualTo("Must not change"));
        });

        await Interact(); // Use the held pen on the clipboard, not the paper.
        await Command(PaperClipboardAction.Write);
        await Server.WaitAssertion(() => Assert.That(HandSys.GetActiveItem(SPlayer), Is.Null));
        await Pair.RunUntilSynced();
        await Client.WaitAssertion(() =>
        {
            var editor = GetControlFromChildren<PaperWindow>(_ => true, UiMan.WindowRoot);
            Assert.That(GetControlFromChildren<TextEdit>(_ => true, editor).VisibleInTree, Is.True);
        });

        var reader = await Spawn("MobHuman", PlayerCoords);
        await Server.WaitPost(() =>
        {
            var paper = SEntMan.GetComponent<PaperComponent>(serverSheet);
            SEntMan.System<PaperSystem>().OpenReadView((serverSheet, paper), SEntMan.GetEntity(reader));
        });
        await Pair.RunUntilSynced();
        await Client.WaitAssertion(() =>
        {
            var editor = GetControlFromChildren<PaperWindow>(_ => true, UiMan.WindowRoot);
            Assert.That(GetControlFromChildren<TextEdit>(_ => true, editor).VisibleInTree, Is.True,
                "A different reader must not close the active editor.");
        });

        uint revision = 0;
        await Server.WaitPost(() => revision = SEntMan.GetComponent<PaperComponent>(serverSheet).ContentRevision);
        await SendBui(PaperComponent.PaperUiKey.Key, new PaperComponent.PaperInputTextMessage(edited, expectedRevision: revision), sheet);
        await Server.WaitAssertion(() => Assert.That(SEntMan.GetComponent<PaperComponent>(serverSheet).Content, Is.EqualTo(edited)));
        await SendBui(PaperComponent.PaperUiKey.Key, new PaperFieldMessage(PaperFieldKind.Signature, 0, "", edited), sheet);

        await Command(PaperClipboardAction.Rename, "Bad\u0007title");
        await Command(PaperClipboardAction.Rename, new string(' ', PaperClipboardComponent.TitleLimit) + "a");
        await Command(PaperClipboardAction.Rename, "   ");
        await Server.WaitAssertion(() => Assert.That(
            SEntMan.GetComponent<MetaDataComponent>(serverSheet).EntityName,
            Is.EqualTo(SEntMan.GetComponent<MetaDataComponent>(serverSheet).EntityPrototype!.Name)));
        await Command(PaperClipboardAction.Rename, " " + renamed + " ");

        await Server.WaitAssertion(() =>
        {
            var paper = SEntMan.GetComponent<PaperComponent>(serverSheet);
            Assert.That(paper.Content, Is.EqualTo(signed));
            Assert.That(SEntMan.GetComponent<MetaDataComponent>(serverSheet).EntityName, Is.EqualTo(renamed));
            var stamp = new StampDisplayInfo { StampedName = "Captain", StampLargeIcon = "large_stamp-cap.png" };
            Assert.That(SEntMan.System<PaperSystem>().TryStamp((serverSheet, paper), stamp, "paper_stamp-cap"), Is.True);
        });

        // Stamping the original does not prevent reading or retrieval, but an ordinary pen cannot modify it.
        await Command(PaperClipboardAction.Rename, "Must still not change", new PaperClipboardName(null, renamed));
        await Command(PaperClipboardAction.Eject);
        await Server.WaitAssertion(() =>
        {
            var paper = SEntMan.GetComponent<PaperComponent>(serverSheet);
            Assert.That(paper.Content, Is.EqualTo(signed));
            Assert.That(paper.StampedBy.Single().StampLargeIcon, Is.EqualTo("large_stamp-cap.png"));
            Assert.That(SEntMan.GetComponent<MetaDataComponent>(serverSheet).EntityName, Is.EqualTo(renamed));
            Assert.That(SEntMan.System<SharedContainerSystem>().TryGetContainingContainer(serverSheet, out var container) &&
                container.Owner == STarget, Is.False);
            Assert.That(HandSys.GetActiveItem(SPlayer), Is.EqualTo(serverSheet));
        });
        await CloseBui(PaperClipboardUiKey.Key);

        Task Command(PaperClipboardAction action, string title = "", PaperClipboardName? expectedName = null)
            => SendBui(PaperClipboardUiKey.Key, new PaperClipboardMessage(action, sheet, title,
                expectedName: expectedName ?? new PaperClipboardName("Paper", null)));
    }
    [Test]
    public async Task RenameConflictKeepsDraftAndRequiresAnotherConfirmation()
    {
        await SpawnTarget("BoxFolderClipboardEmpty");
        var sheet = await InsertPaper();
        const string originalName = "Original title";
        await Server.WaitPost(() =>
            SEntMan.System<MetaDataSystem>().SetEntityName(SEntMan.GetEntity(sheet), originalName));
        await InteractUsing("Pen");
        await Activate();
        await Pair.RunUntilSynced();
        LineEdit title = null!;
        await Client.WaitAssertion(() =>
        {
            var original = Loc.GetString("paper-clipboard-new-title");
            var window = GetControlFromChildren<PaperClipboardWindow>(_ => true, UiMan.WindowRoot);
            title = GetControlFromChildren<LineEdit>(edit => edit.PlaceHolder == original, window);
        });

        ContainerButton action = null!;
        await Client.WaitAssertion(() =>
        {
            var rename = Loc.GetString("paper-clipboard-rename");
            var window = GetControlFromChildren<PaperClipboardWindow>(_ => true, UiMan.WindowRoot);
            action = GetControlFromChildren<ContainerButton>(button => button.ToolTip == rename, window);
        });
        await ClickControl(action);
        await Client.WaitAssertion(() => Assert.That(title.Text, Is.EqualTo(originalName)));

        await Client.WaitPost(() => title.Text = "New draft");
        await Server.WaitPost(() =>
            SEntMan.System<MetaDataSystem>().SetEntityName(SEntMan.GetEntity(sheet), "Current name"));
        await Pair.RunUntilSynced();

        // Returning to the original text is not a no-op after another rename.
        await Client.WaitPost(() => title.Text = originalName);
        await ClickControl(title, EngineKeyFunctions.TextSubmit);
        await Pair.RunUntilSynced();
        await Server.WaitAssertion(() => Assert.That(SEntMan.GetComponent<MetaDataComponent>(SEntMan.GetEntity(sheet)).EntityName,
            Is.EqualTo("Current name")));
        await Client.WaitAssertion(() =>
        {
            Assert.That(title.VisibleInTree, Is.True);
            Assert.That(title.Text, Is.EqualTo(originalName));
        });

        // A second confirmation now uses the new authoritative name as its baseline.
        await ClickControl(title, EngineKeyFunctions.TextSubmit);
        await Pair.RunUntilSynced();
        await Server.WaitAssertion(() => Assert.That(SEntMan.GetComponent<MetaDataComponent>(SEntMan.GetEntity(sheet)).EntityName,
            Is.EqualTo(originalName)));
        await Client.WaitAssertion(() => Assert.That(title.VisibleInTree, Is.False));
        await CloseBui(PaperClipboardUiKey.Key);
    }

    [Test]
    public async Task RenameWithoutEditingDoesNotSendLocalizedPrototypeName()
    {
        await SpawnTarget("BoxFolderClipboardEmpty");
        await InsertPaper();
        await InteractUsing("Pen");
        await Activate();
        await Pair.RunUntilSynced();

        LineEdit title = null!;
        ContainerButton action = null!;
        var commands = 0;
        await Client.WaitAssertion(() =>
        {
            var window = GetControlFromChildren<PaperClipboardWindow>(_ => true, UiMan.WindowRoot);
            var rename = Loc.GetString("paper-clipboard-rename");
            action = GetControlFromChildren<ContainerButton>(button => button.ToolTip == rename, window);
            title = GetControlFromChildren<LineEdit>(_ => true, window);
            window.Command += command =>
            {
                if (command.Action == PaperClipboardAction.Rename)
                    commands++;
            };
        });

        await ClickControl(action);
        await ClickControl(title, EngineKeyFunctions.TextSubmit);
        await Client.WaitAssertion(() =>
        {
            Assert.That(commands, Is.Zero);
            Assert.That(title.VisibleInTree, Is.False);
        });
        await CloseBui(PaperClipboardUiKey.Key);
    }

    private async Task<NetEntity> InsertPaper()
    {
        // The helper that takes an item specification resolves "Paper" as a stack of crafting material.
        var sheet = await Spawn("Paper", PlayerCoords);
        await Server.WaitAssertion(() => Assert.That(SEntMan.HasComponent<PaperComponent>(SEntMan.GetEntity(sheet)), Is.True));
        await Pickup(sheet);
        await Interact();
        await Server.WaitAssertion(() =>
        {
            var storage = SEntMan.GetComponent<StorageComponent>(STarget!.Value);
            Assert.That(storage.Container.Contains(SEntMan.GetEntity(sheet)), Is.True);
        });
        return sheet;
    }

}
