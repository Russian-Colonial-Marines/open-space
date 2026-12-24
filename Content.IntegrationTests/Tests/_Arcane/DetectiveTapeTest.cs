using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Content.Arcane.Shared.TapeRecorder;
using Content.Client.Guidebook;
using Content.Client.UserInterface.Systems.Guidebook;
using Content.Goobstation.Client.TapeRecorder.UI;
using Content.Goobstation.Shared.TapeRecorder;
using Content.IntegrationTests.Tests.Interaction;
using Content.Shared._Arcane.TapeRecorder;
using Content.Shared.Access;
using Content.Shared.Access.Systems;
using Content.Shared.Containers.ItemSlots;
using Content.Shared.Damage;
using Content.Shared.Damage.Systems;
using Content.Shared.Guidebook;
using Content.Shared.Hands.Components;
using Content.Shared.Interaction;
using Content.Shared.Speech.EntitySystems;
using Content.Shared.Verbs;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Shared;
using Robust.Shared.Containers;
using Robust.Shared.GameObjects;
using Robust.Shared.Localization;
using Robust.Shared.Map;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests._Arcane;

public sealed class DetectiveTapeTest : InteractionTest
{
    [Test]
    public async Task DetectiveDevicesExposePairingHelpInExamineAndReceiverWindow()
    {
        var receiver = await PlaceInHands("ArcaneDetectiveReceiver");
        var bug = await Spawn("ArcaneDetectiveBug");
        await Client.WaitAssertion(() =>
        {
            var verbs = CEntMan.System<SharedVerbSystem>();
            foreach (var target in new[] { bug, receiver })
            {
                var examine = verbs.GetLocalVerbs(ToClient(target), CPlayer, typeof(ExamineVerb));
                Assert.That(examine.Select(verb => verb.Text), Does.Contain(Loc.GetString("guide-help-verb")));
            }
        });

        await Server.WaitAssertion(() =>
            Assert.That(SUiSys.TryOpenUi(ToServer(receiver), TapeRecorderUIKey.Key, SPlayer), Is.True));
        await Pair.RunUntilSynced();
        await Client.WaitAssertion(() =>
        {
            ProtoId<GuideEntryPrototype> guide = "ArcaneDetectiveBugGuide";
            var window = GetWindow<TapeRecorderWindow>();
            Assert.That(window.HelpGuidebookIds, Is.EqualTo(new[] { guide }));

            var guidebook = CEntMan.System<GuidebookSystem>();
            ProtoId<GuideEntryPrototype>? opened = null;
            void OnOpen(List<ProtoId<GuideEntryPrototype>> _, List<ProtoId<GuideEntryPrototype>> _2,
                ProtoId<GuideEntryPrototype>? _3, bool _4, ProtoId<GuideEntryPrototype>? selected)
                => opened = selected;

            guidebook.OnGuidebookOpen += OnOpen;
            try
            {
                window.Help(); // The receiver's contextual help button invokes this handler.
                Assert.That(opened, Is.EqualTo(guide));
            }
            finally
            {
                guidebook.OnGuidebookOpen -= OnOpen;
                Client.ResolveDependency<IUserInterfaceManager>().GetUIController<GuidebookUIController>().CloseGuidebook();
            }
        });
    }

    [Test]
    public async Task OpenIdleRecorderRefreshesCaptionsWithoutChangingPlayback()
    {
        var recorder = await PlaceInHands("TapeRecorderFilled");
        await UseInHand();
        await Pair.RunUntilSynced();
        await RunTicks(15);
        await Client.WaitAssertion(() =>
        {
            var window = GetWindow<TapeRecorderWindow>();
            var cassette = window.FindControl<Label>("CassetteLabel");
            var slider = window.FindControl<Slider>("PlaybackSlider");
            var print = window.FindControl<Button>("PrintButton");
            var loc = Client.ResolveDependency<ILocalizationManager>();
            var originalCulture = Client.CfgMan.GetCVar(CVars.LocCultureName);
            try
            {
                Client.CfgMan.SetCVar(CVars.LocCultureName, "en-US");
                var original = cassette.Text;
                var position = slider.Value;
                var maximum = slider.MaxValue;
                var printDisabled = print.Disabled;
                Assert.That(original, Is.EqualTo(loc.GetString("tape-recorder-menu-cassette-label",
                    ("cassetteName", loc.GetString("arcane-tape-unnamed")))));
                Assert.That(maximum, Is.GreaterThan(0));

                Client.CfgMan.SetCVar(CVars.LocCultureName, "ru-RU");
                Assert.That(GetWindow<TapeRecorderWindow>(), Is.SameAs(window));
                Assert.That(cassette.Text, Is.Not.EqualTo(original));
                Assert.That(cassette.Text, Is.EqualTo(loc.GetString("tape-recorder-menu-cassette-label",
                    ("cassetteName", loc.GetString("arcane-tape-unnamed")))));
                Assert.That(window.Title, Is.EqualTo(loc.GetString("tape-recorder-menu-title")));
                Assert.That(window.FindControl<Label>("ControlsLabel").Text,
                    Is.EqualTo(loc.GetString("tape-recorder-menu-controls-label")));
                Assert.That(print.Text, Is.EqualTo(loc.GetString("tape-recorder-menu-print-button")));
                Assert.That(print.Disabled, Is.EqualTo(printDisabled));
                Assert.That(slider.Value, Is.EqualTo(position));
                Assert.That(slider.MaxValue, Is.EqualTo(maximum));
            }
            finally
            {
                Client.CfgMan.SetCVar(CVars.LocCultureName, originalCulture);
            }
        });
        await Server.WaitAssertion(() => Assert.That(
            SEntMan.GetComponent<TapeRecorderComponent>(ToServer(recorder)).Mode, Is.EqualTo(TapeRecorderMode.Stopped)));
    }

    [Test]
    public async Task FilledRecorderAndUnpairedReceiverObserveDifferentSources()
    {
        await Server.WaitAssertion(() =>
        {
            var coords = SEntMan.GetCoordinates(PlayerCoords);
            var voice = SEntMan.SpawnAtPosition("MobHuman", coords);
            var local = SEntMan.SpawnAtPosition("TapeRecorderFilled", coords);
            var receiver = SEntMan.SpawnAtPosition("ArcaneDetectiveReceiver", coords);
            var containers = SEntMan.System<SharedContainerSystem>();
            TapeCassetteComponent Tape(EntityUid uid)
            {
                var slot = containers.GetContainer(uid, "cassette_tape");
                return SEntMan.GetComponent<TapeCassetteComponent>(slot.ContainedEntities[0]);
            }

            var listeners = SEntMan.System<ListeningSystem>();
            listeners.PingListeners(voice, "stopped", false, "TauCetiBasic");
            Assert.That(Tape(local).Buffer, Is.Empty);

            var startLocal = new ChangeModeTapeRecorderMessage(TapeRecorderMode.Recording);
            var startReceiver = new ChangeModeTapeRecorderMessage(TapeRecorderMode.Recording);
            SEntMan.EventBus.RaiseLocalEvent(local, startLocal);
            SEntMan.EventBus.RaiseLocalEvent(receiver, startReceiver);
            listeners.PingListeners(voice, "public local speech", false, "TauCetiBasic");

            listeners.PingListeners(voice, "private radio content", true, "TauCetiBasic", isRadioTransmission: true);
            var sound = new AudibleTapeEvent(voice, 4f, "arcane-tape-gunshot");
            SEntMan.EventBus.RaiseLocalEvent(voice, ref sound, true);
            Assert.That(Tape(local).Buffer.Count, Is.EqualTo(2));
            Assert.That(Tape(local).Buffer[0].Message, Is.EqualTo("public local speech"));
            Assert.That(Tape(local).Buffer[1].AudibleCue, Is.True);
            Assert.That(Tape(receiver).Buffer, Is.Empty);

            for (var i = 0; i < 270; i++)
                listeners.PingListeners(voice, "bounded", false, "TauCetiBasic");
            Assert.That(Tape(local).Buffer, Is.Empty);
            Assert.That(Tape(local).RecordedData.Count, Is.EqualTo(256));
            Assert.That(SEntMan.GetComponent<TapeRecorderComponent>(local).Mode, Is.EqualTo(TapeRecorderMode.Stopped));
        });
    }

    [Test]
    public async Task FullCassetteCanOverwriteImmediatelyAfterRewind()
    {
        var recorder = ToServer(await PlaceInHands("TapeRecorderFilled"));
        EntityUid voice = default;
        await Server.WaitAssertion(() =>
        {
            voice = SEntMan.SpawnAtPosition("MobHuman", SEntMan.GetCoordinates(PlayerCoords));
            var listeners = SEntMan.System<ListeningSystem>();
            SEntMan.EventBus.RaiseLocalEvent(recorder, new ChangeModeTapeRecorderMessage(TapeRecorderMode.Recording));
            for (var i = 0; i <= 256; i++)
                listeners.PingListeners(voice, "old entry", false, "TauCetiBasic");

            var comp = SEntMan.GetComponent<TapeRecorderComponent>(recorder);
            Assert.That(comp.Mode, Is.EqualTo(TapeRecorderMode.Stopped));
            SEntMan.EventBus.RaiseLocalEvent(recorder, new ChangeModeTapeRecorderMessage(TapeRecorderMode.Rewinding));
        });

        await Pair.RunTicksSync(2);
        await Server.WaitAssertion(() =>
        {
            var slot = SEntMan.System<SharedContainerSystem>().GetContainer(recorder, "cassette_tape");
            var tape = SEntMan.GetComponent<TapeCassetteComponent>(slot.ContainedEntities[0]);
            Assert.That(tape.CurrentPosition, Is.Zero);
            Assert.That(tape.RecordedData, Has.Count.EqualTo(256));
            SEntMan.EventBus.RaiseLocalEvent(recorder, new ChangeModeTapeRecorderMessage(TapeRecorderMode.Recording));
            SEntMan.System<ListeningSystem>().PingListeners(voice, "replacement", false, "TauCetiBasic");
            Assert.That(tape.Buffer, Has.Count.EqualTo(1));
            SEntMan.EventBus.RaiseLocalEvent(recorder, new ChangeModeTapeRecorderMessage(TapeRecorderMode.Stopped));
            Assert.That(tape.Buffer, Is.Empty);
            Assert.That(tape.RecordedData, Has.Count.EqualTo(1));
            Assert.That(tape.RecordedData[0].Message, Is.EqualTo("replacement"));
        });
    }

    [Test]
    public async Task NearbyHeldRecorderIgnoresDistantAndOffMapSounds()
    {
        var recorder = ToServer(await PlaceInHands("TapeRecorderFilled"));
        await Server.WaitAssertion(() =>
        {
            SEntMan.EventBus.RaiseLocalEvent(recorder, new ChangeModeTapeRecorderMessage(TapeRecorderMode.Recording));
            var slot = SEntMan.System<SharedContainerSystem>().GetContainer(recorder, "cassette_tape");
            var tape = SEntMan.GetComponent<TapeCassetteComponent>(slot.ContainedEntities[0]);
            var coords = SEntMan.GetCoordinates(PlayerCoords);
            var far = SEntMan.SpawnAtPosition("Wrench", coords.Offset(new Vector2(6f, 0f)));
            var otherMap = MapSystem.CreateMap(out var otherId);
            var other = SEntMan.SpawnAtPosition("Wrench", new EntityCoordinates(otherMap, coords.Position));
            var near = SEntMan.SpawnAtPosition("Wrench", coords);
            foreach (var source in new[] { far, other, near })
            {
                var cue = new AudibleTapeEvent(source, 3f, "arcane-tape-audible-emote");
                SEntMan.EventBus.RaiseLocalEvent(source, ref cue, true);
                Assert.That(tape.Buffer.Count, Is.EqualTo(source == near ? 1 : 0));
            }

            MapSystem.DeleteMap(otherId);
            SEntMan.EventBus.RaiseLocalEvent(recorder, new ChangeModeTapeRecorderMessage(TapeRecorderMode.Stopped));
            Assert.That(tape.Buffer, Is.Empty);
            Assert.That(tape.RecordedData, Has.Count.EqualTo(1));
            Assert.That(tape.RecordedData[0].AudibleCue, Is.True);
            Assert.That(SEntMan.System<ItemSlotsSystem>().TryEject(recorder, "cassette_tape", null, out _), Is.True);
        });
    }

    [Test]
    public async Task PairedBugRelaysOnlyWhenEnabledAndWithinSignalRange()
    {
        var receiver = ToServer(await PlaceInHands("ArcaneDetectiveReceiver"));
        var bug = ToServer(await SpawnTarget("ArcaneDetectiveBug"));
        await Server.WaitAssertion(() =>
        {
            var coords = SEntMan.GetCoordinates(PlayerCoords);
            var position = SEntMan.GetComponent<TransformComponent>(bug).Coordinates;
            var voice = SEntMan.SpawnAtPosition("MobHuman", position);
            var stranger = SEntMan.SpawnAtPosition("ArcaneDetectiveReceiver", coords);
            var mode = new ChangeModeTapeRecorderMessage(TapeRecorderMode.Recording);
            var otherMode = new ChangeModeTapeRecorderMessage(TapeRecorderMode.Recording);
            SEntMan.EventBus.RaiseLocalEvent(receiver, mode);
            SEntMan.EventBus.RaiseLocalEvent(stranger, otherMode);

            var containers = SEntMan.System<SharedContainerSystem>();
            TapeCassetteComponent Tape(EntityUid uid) => SEntMan.GetComponent<TapeCassetteComponent>(
                containers.GetContainer(uid, "cassette_tape").ContainedEntities[0]);

            var listeners = SEntMan.System<ListeningSystem>();
            listeners.PingListeners(voice, "disabled", false, "TauCetiBasic");
            Assert.That(Tape(receiver).Buffer, Is.Empty);

            SEntMan.GetComponent<DetectiveBugComponent>(bug).Enabled = true;
            var deniedPair = new InteractUsingEvent(SPlayer, receiver, bug, position);
            SEntMan.EventBus.RaiseLocalEvent(bug, deniedPair);
            listeners.PingListeners(voice, "unauthorized", false, "TauCetiBasic");
            Assert.That(Tape(receiver).Buffer, Is.Empty);

            HandSys.AddHand((SPlayer, Hands), "hand_left", HandLocation.Left);
            var id = SEntMan.SpawnAtPosition("DetectiveIDCard", coords);
            Assert.That(HandSys.TryPickupAnyHand(SPlayer, id), Is.True);
            Assert.That(SEntMan.System<AccessReaderSystem>().FindAccessTags(SPlayer),
                Does.Contain(new ProtoId<AccessLevelPrototype>("Security")));

            var pair = new InteractUsingEvent(SPlayer, receiver, bug, position);
            SEntMan.EventBus.RaiseLocalEvent(bug, pair);
            Assert.That(pair.Handled, Is.True);

            listeners.PingListeners(voice, "paired", false, "TauCetiBasic");
            Assert.That(Tape(receiver).Buffer.Count, Is.EqualTo(1));
            Assert.That(Tape(stranger).Buffer, Is.Empty);

            SEntMan.GetComponent<DetectiveBugComponent>(bug).Enabled = false;
            listeners.PingListeners(voice, "disabled while paired", false, "TauCetiBasic");
            Assert.That(Tape(receiver).Buffer.Count, Is.EqualTo(1));
            SEntMan.GetComponent<DetectiveBugComponent>(bug).Enabled = true;

            var transforms = SEntMan.System<SharedTransformSystem>();
            transforms.SetCoordinates(bug, position.Offset(new Vector2(22, 0)));
            transforms.SetCoordinates(voice, SEntMan.GetComponent<TransformComponent>(bug).Coordinates);
            listeners.PingListeners(voice, "out of range", false, "TauCetiBasic");
            Assert.That(Tape(receiver).Buffer.Count, Is.EqualTo(1));
            var shot = new AudibleTapeEvent(voice, 4f, "arcane-tape-gunshot");
            SEntMan.EventBus.RaiseLocalEvent(voice, ref shot, true);
            Assert.That(Tape(receiver).Buffer.Count, Is.EqualTo(1));
            transforms.SetCoordinates(bug, position);
            transforms.SetCoordinates(voice, position);
            SEntMan.EventBus.RaiseLocalEvent(voice, ref shot, true);
            Assert.That(Tape(receiver).Buffer.Count, Is.EqualTo(2));
            Assert.That(Tape(receiver).Buffer[1].AudibleCue, Is.True);
            Assert.That(Tape(stranger).Buffer, Is.Empty);

            var slots = SEntMan.System<ItemSlotsSystem>();
            foreach (var recorder in new[] { receiver, stranger })
            {
                SEntMan.EventBus.RaiseLocalEvent(recorder, new ChangeModeTapeRecorderMessage(TapeRecorderMode.Stopped));
                Assert.That(slots.TryEject(recorder, "cassette_tape", null, out _), Is.True);
            }

            HandSys.DropAll((SPlayer, Hands));
        });

        await Pair.RunUntilSynced();
    }

    [Test]
    public async Task DamagingRecordedCueClearsItsLocalizationIdentityButKeepsItsCueFlag()
    {
        await Server.WaitAssertion(() =>
        {
            var coords = SEntMan.GetCoordinates(PlayerCoords);
            var recorder = SEntMan.SpawnAtPosition("TapeRecorderFilled", coords);
            var cassette = SEntMan.System<SharedContainerSystem>().GetContainer(recorder, "cassette_tape").ContainedEntities.Single();
            var tape = SEntMan.GetComponent<TapeCassetteComponent>(cassette);
            SEntMan.EventBus.RaiseLocalEvent(recorder, new ChangeModeTapeRecorderMessage(TapeRecorderMode.Recording));
            var cue = new AudibleTapeEvent(SPlayer, 4f, "arcane-tape-gunshot");
            SEntMan.EventBus.RaiseLocalEvent(SPlayer, ref cue, true);
            SEntMan.EventBus.RaiseLocalEvent(recorder, new ChangeModeTapeRecorderMessage(TapeRecorderMode.Stopped));

            var entry = tape.RecordedData.Single();
            Assert.That(entry.CueText?.Id, Is.EqualTo("arcane-tape-gunshot"));
            Assert.That(entry.Message, Is.Empty);
            Assert.That(SEntMan.System<ItemSlotsSystem>().TryEject(recorder, "cassette_tape", null, out _, excludeUserAudio: true), Is.True);

            var damage = new DamageSpecifier { DamageDict = { ["Blunt"] = 5 } };
            var damaged = new DamageDealtEvent(damage, null, true, false, damage);
            SEntMan.EventBus.RaiseLocalEvent(cassette, ref damaged, true);

            Assert.That(entry.CueText, Is.Null);
            Assert.That(entry.AudibleCue, Is.True); // A damaged cue must not turn into playback speech.
            Assert.That(entry.Name, Is.EqualTo(Loc.GetString("tape-recorder-voice-unintelligible")));
            Assert.That(entry.Message, Is.Not.Empty);
        });
    }

    [Test]
    public async Task WallOccludesTapeRecordingWithinVoiceRange()
    {
        EntityUid wall = default;
        EntityUid voice = default;
        EntityUid local = default;
        await Server.WaitPost(() =>
        {
            var coords = SEntMan.GetCoordinates(PlayerCoords);
            var barrier = SEntMan.GetCoordinates(TargetCoords);
            local = SEntMan.SpawnAtPosition("TapeRecorderFilled", coords);
            voice = SEntMan.SpawnAtPosition("MobHuman", barrier.Offset(new Vector2(1f, 0f)));
            wall = SEntMan.SpawnAtPosition("WallSolid", barrier);
            SEntMan.EventBus.RaiseLocalEvent(local, new ChangeModeTapeRecorderMessage(TapeRecorderMode.Recording));
        });

        await Pair.RunTicksSync(3);
        await Server.WaitAssertion(() =>
        {
            var listeners = SEntMan.System<ListeningSystem>();
            var slot = SEntMan.System<SharedContainerSystem>().GetContainer(local, "cassette_tape");
            var tape = SEntMan.GetComponent<TapeCassetteComponent>(slot.ContainedEntities[0]);
            listeners.PingListeners(voice, "behind a wall", false, "TauCetiBasic");
            var cue = new AudibleTapeEvent(voice, 4f, "arcane-tape-audible-emote");
            SEntMan.EventBus.RaiseLocalEvent(voice, ref cue, true);
            Assert.That(tape.Buffer, Is.Empty);
            SEntMan.DeleteEntity(wall);
        });

        await Pair.RunTicksSync(3);
        await Server.WaitAssertion(() =>
        {
            var listeners = SEntMan.System<ListeningSystem>();
            var slot = SEntMan.System<SharedContainerSystem>().GetContainer(local, "cassette_tape");
            var tape = SEntMan.GetComponent<TapeCassetteComponent>(slot.ContainedEntities[0]);
            listeners.PingListeners(voice, "no wall", false, "TauCetiBasic");
            Assert.That(tape.Buffer.Count, Is.EqualTo(1));
            SEntMan.EventBus.RaiseLocalEvent(local, new ChangeModeTapeRecorderMessage(TapeRecorderMode.Stopped));
            Assert.That(tape.Buffer, Is.Empty);
            Assert.That(tape.RecordedData.Count, Is.EqualTo(1));
            Assert.That(SEntMan.System<ItemSlotsSystem>().TryEject(local, "cassette_tape", null, out _), Is.True);
        });

        await Pair.RunUntilSynced();
    }
}
