#nullable enable
using Content.Client.Paper.UI;
using Content.IntegrationTests.Tests.Interaction;
using Content.Shared.Paper;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Shared.GameObjects;
using Robust.Shared.Input;
using static Content.Shared.Paper.PaperComponent;

namespace Content.IntegrationTests.Tests._Arcane;

public sealed class PaperClipboardConflictTest : InteractionTest
{
    [Test]
    public async Task RepeatedSaveBeforeAcknowledgementKeepsSubsequentEdits()
    {
        const string sent = "First version";
        const string added = " with the remaining notes";

        await SpawnTarget("Paper");
        uint revision = 0;
        await Server.WaitPost(() => revision = SEntMan.GetComponent<PaperComponent>(STarget!.Value).ContentRevision);
        await InteractUsing("Pen");
        await Pair.RunUntilSynced();

        PaperWindow editor = null!;
        RichTextLabel status = null!;
        await Client.WaitAssertion(() =>
        {
            editor = GetWindow<PaperWindow>();
            status = GetControlFromChildren<RichTextLabel>(label => label.Name == "FillStatus", editor);
        });
        await WaitForClient(() => editor.Input.VisibleInTree, "The native paper editor did not open.");
        await Client.WaitPost(() => editor.Input.InsertAtCursor(sent));

        // Do not advance the server between the two UI submissions: the second is a retry of the
        // original operation, not a save of the local text typed after clicking the first time.
        await Submit();
        await Client.WaitPost(() => editor.Input.InsertAtCursor(added));
        await Submit();

        await WaitForClient(() => editor.Input.VisibleInTree &&
            status.Text?.Contains(Loc.GetString("paper-ui-fill-level", ("currentLength", sent.Length + added.Length),
                ("maxLength", editor.MaxInputLength)), StringComparison.Ordinal) == true,
            "The acknowledgement should leave newer local edits visible and saveable.");
        await Server.WaitAssertion(() =>
        {
            var paper = SEntMan.GetComponent<PaperComponent>(STarget!.Value);
            Assert.That(paper.Content, Is.EqualTo(sent));
            Assert.That(paper.ContentRevision, Is.EqualTo(revision + 1));
        });
        await Client.WaitAssertion(() => Assert.That(Rope.Collapse(editor.Input.TextRope), Is.EqualTo(sent + added)));

        await Submit();
        await WaitForClient(() => !editor.Input.VisibleInTree, "The remaining notes were not acknowledged.");
        await Server.WaitAssertion(() =>
        {
            var paper = SEntMan.GetComponent<PaperComponent>(STarget!.Value);
            Assert.That(paper.Content, Is.EqualTo(sent + added));
            Assert.That(paper.ContentRevision, Is.EqualTo(revision + 2));
        });
        await CloseBui(PaperUiKey.Key);

        Task Submit() => Client.DoGuiEvent(editor.Input, new GUIBoundKeyEventArgs(
            EngineKeyFunctions.MultilineTextSubmit, BoundKeyState.Down, default, false, default, default));

        async Task WaitForClient(Func<bool> predicate, string failure)
        {
            for (var i = 0; i < 60; i++)
            {
                var ready = false;
                await Client.WaitPost(() => ready = predicate());
                if (ready)
                    return;
                await RunTicks(1);
            }

            Assert.Fail(failure);
        }
    }

    [Test]
    public async Task OutdatedDraftDoesNotReplaceNewerSavedText()
    {
        const string baseline = "Original shift report";
        const string newer = "Updated shift report";
        const string draft = "Notes from the earlier draft";
        const string reconciled = "Updated shift report with reviewed notes";

        await SpawnTarget("Paper");
        await PlaceInHands("Pen");
        await Server.WaitPost(() => SEntMan.System<PaperSystem>().SetContent(STarget!.Value, baseline));
        await Activate();
        await Pair.RunUntilSynced();
        var draftRevision = await ReadRevision(baseline);

        // A second editor's text is committed to this original while the first is still drafting.
        await Server.WaitPost(() => SEntMan.System<PaperSystem>().SetContent(STarget!.Value, newer));
        await Pair.RunUntilSynced();
        var latestRevision = await ReadRevision(newer);
        Assert.That(latestRevision, Is.Not.EqualTo(draftRevision));

        await SendBui(PaperUiKey.Key, new PaperInputTextMessage(draft, Guid.NewGuid(), draftRevision));
        Assert.That(await ReadRevision(newer), Is.EqualTo(latestRevision));

        var save = new PaperInputTextMessage(reconciled, Guid.NewGuid(), latestRevision);
        await SendBui(PaperUiKey.Key, save);
        var acceptedRevision = await ReadRevision(reconciled);
        Assert.That(acceptedRevision, Is.Not.EqualTo(latestRevision));
        await SendBui(PaperUiKey.Key, new PaperInputTextMessage(reconciled, save.SaveId, latestRevision));
        Assert.That(await ReadRevision(reconciled), Is.EqualTo(acceptedRevision));
        await CloseBui(PaperUiKey.Key);

        async Task<uint> ReadRevision(string expected)
        {
            uint revision = 0;
            await Server.WaitAssertion(() =>
            {
                var paper = SEntMan.GetComponent<PaperComponent>(STarget!.Value);
                Assert.That(paper.Content, Is.EqualTo(expected));
                Assert.That(SUiSys.TryGetUiState<PaperBoundUserInterfaceState>(STarget.Value, PaperUiKey.Key, out var state), Is.True);
                Assert.That(state!.ContentRevision, Is.EqualTo(paper.ContentRevision));
                revision = state.ContentRevision;
            });
            return revision;
        }
    }
}
