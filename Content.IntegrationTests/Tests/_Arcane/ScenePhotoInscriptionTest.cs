using System.IO;
using Content.Arcane.Shared.Photography;
using Content.IntegrationTests.Tests.Interaction;
using Content.Shared.Labels.Components;
using Content.Shared.Labels.EntitySystems;
using Content.Shared.Paper;
using Robust.Shared.EntitySerialization.Systems;

namespace Content.IntegrationTests.Tests._Arcane;

public sealed class ScenePhotoInscriptionTest : InteractionTest
{
    protected override string PlayerPrototype => "MobHuman";

    [Test]
    public async Task PenSavesOneCaptionButBlankDoesNotFinalizeAndStampCannotReplaceIt()
    {
        var photo = ToServer(await SpawnTarget("PhotographBlack"));
        await InteractUsing("Pen");
        await Pair.RunUntilSynced();
        Assert.That(TryGetBui(ScenePhotoUiKey.EditCaption, out _), Is.True);

        await SendBui(ScenePhotoUiKey.EditCaption, new ScenePhotoSaveCaptionMessage("   "));
        await Server.WaitAssertion(() =>
        {
            var state = SEntMan.GetComponent<ScenePhotoInscriptionComponent>(photo);
            Assert.That(state.IsFinalized, Is.False);
            Assert.That(state.Caption, Is.Null);
        });

        await SendBui(ScenePhotoUiKey.EditCaption, new ScenePhotoSaveCaptionMessage("Airlock three"));
        await Server.WaitAssertion(() => AssertCaption(photo, "Airlock three"));

        await InteractUsing("RubberStampCaptain");
        await InteractUsing("Pen");
        await Pair.RunUntilSynced();
        Assert.That(TryGetBui(ScenePhotoUiKey.EditCaption, out _, shouldSucceed: false), Is.False);
        var labeler = ToServer(await PlaceInHands("HandLabeler"));
        await Server.WaitPost(() => SEntMan.GetComponent<HandLabelerComponent>(labeler).AssignedLabel = "Replacement");
        await Interact();
        await Server.WaitAssertion(() =>
        {
            AssertCaption(photo, "Airlock three");
            Assert.That(SEntMan.System<LabelSystem>().HasLabel(photo), Is.False);
        });

        await Pickup();
        await Server.WaitAssertion(() =>
        {
            Assert.That(InteractSys.UseInHandInteraction(SPlayer, photo), Is.True);
            Assert.That(SUiSys.TryGetUiState<ScenePhotoInscriptionState>(photo, ScenePhotoUiKey.Key, out var view), Is.True);
            Assert.That(view!.Caption, Is.EqualTo("Airlock three"));
            Assert.That(view.StampName, Is.Null);
        });
    }

    [Test]
    public async Task PhotoKeepsTheFirstRealStampAndRejectsLaterWriting()
    {
        var photo = ToServer(await SpawnTarget("PhotographBlue"));
        var captain = ToServer(await PlaceInHands("RubberStampCaptain"));
        var expected = string.Empty;
        await Server.WaitAssertion(() => expected = SEntMan.GetComponent<StampComponent>(captain).StampedName);
        await Interact();

        await InteractUsing("RubberStampDetective");
        await InteractUsing("Pen");
        await Pair.RunUntilSynced();
        Assert.That(TryGetBui(ScenePhotoUiKey.EditCaption, out _, shouldSucceed: false), Is.False);

        await Server.WaitAssertion(() =>
        {
            var state = SEntMan.GetComponent<ScenePhotoInscriptionComponent>(photo);
            Assert.That(state.IsFinalized, Is.True);
            Assert.That(state.StampName, Is.EqualTo(expected));
            Assert.That(state.Caption, Is.Null);

            var loader = SEntMan.System<MapLoaderSystem>();
            using var output = new StringWriter();
            Assert.That(loader.TrySaveEntity(photo, output), Is.True);
            using var input = new StringReader(output.ToString());
            Assert.That(loader.TryLoadEntity(input, "stamped scene photograph", out var loaded), Is.True);
            var restored = loaded!.Value.Owner;
            Assert.That(SEntMan.GetComponent<ScenePhotoInscriptionComponent>(restored).StampName, Is.EqualTo(expected));
            Assert.That(SEntMan.HasComponent<FinalizedScenePhotoComponent>(restored), Is.True);
            SEntMan.DeleteEntity(restored);
        });
    }

    [Test]
    public async Task BlockedWriterCannotOpenOrSavePhotoCaption()
    {
        var photo = ToServer(await SpawnTarget("PhotographBlack"));
        await Server.WaitPost(() => SEntMan.EnsureComponent<BlockWritingComponent>(SPlayer));

        await InteractUsing("Pen");
        await Pair.RunUntilSynced();
        Assert.That(TryGetBui(ScenePhotoUiKey.EditCaption, out _, shouldSucceed: false), Is.False);

        await Server.WaitPost(() => SEntMan.RemoveComponent<BlockWritingComponent>(SPlayer));
        await InteractUsing("Pen");
        await Pair.RunUntilSynced();
        Assert.That(TryGetBui(ScenePhotoUiKey.EditCaption, out _), Is.True);

        await Server.WaitPost(() => SEntMan.EnsureComponent<BlockWritingComponent>(SPlayer));
        await SendBui(ScenePhotoUiKey.EditCaption, new ScenePhotoSaveCaptionMessage("Blocked caption"));
        await Pair.RunUntilSynced();
        Assert.That(TryGetBui(ScenePhotoUiKey.EditCaption, out _, shouldSucceed: false), Is.False);
        await Server.WaitAssertion(() =>
        {
            var state = SEntMan.GetComponent<ScenePhotoInscriptionComponent>(photo);
            Assert.That(state.IsFinalized, Is.False);
            Assert.That(state.Caption, Is.Null);
        });
    }

    private void AssertCaption(EntityUid photo, string caption)
    {
        var state = SEntMan.GetComponent<ScenePhotoInscriptionComponent>(photo);
        Assert.That(state.IsFinalized, Is.True);
        Assert.That(state.Caption, Is.EqualTo(caption));
        Assert.That(SEntMan.GetComponent<MetaDataComponent>(photo).EntityName, Is.EqualTo(caption));
        Assert.That(state.StampName, Is.Null);
    }
}
