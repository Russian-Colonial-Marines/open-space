using System.Linq;
using Content.Arcane.Client.Forensics;
using Content.Arcane.Server.Forensics;
using Content.Arcane.Shared.Forensics;
using Content.IntegrationTests.Tests.Interaction;
using Content.Shared._Arcane.Forensics;
using Content.Shared.Forensics.Components;
using Content.Shared.Paper;
using Content.Shared.Verbs;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests._Arcane;

public sealed class ForensicSpooferTest : InteractionTest
{
    [Test]
    public async Task CopiesOnlyExistingTraceAndNeverChangesOldEvidence()
    {
        var source = ToServer(await SpawnTarget("Wrench"));
        var spooferNet = await PlaceInHands("ArcaneForensicSpoofer");
        var spoofer = ToServer(spooferNet);
        var copied = HandFingerprint.Mask(HandFingerprint.OrganicCode("training-A", "left"), 2);
        var original = HandFingerprint.OrganicCode("training-B", "right");
        var report = EntityUid.Invalid;
        await Server.WaitPost(() =>
        {
            SEntMan.EnsureComponent<ForensicsComponent>(source).Fingerprints.Add(copied);
            report = SEntMan.SpawnAtPosition("ForensicReportPaper", SEntMan.GetCoordinates(PlayerCoords));
            SEntMan.System<PaperSystem>().SetContent(report, "Earlier result");
        });
        await Interact();
        await Server.WaitAssertion(() =>
        {
            var labels = SEntMan.System<SharedVerbSystem>().GetLocalVerbs(spoofer, SPlayer, typeof(AlternativeVerb))
                .Select(verb => verb.Text).ToArray();
            Assert.That(labels, Has.Some.EqualTo(Server.ResolveDependency<ILocalizationManager>()
                .GetString("arcane-forensic-spoof-print", ("slot", 1))));
            Assert.That(labels, Has.None.Contains(copied));
        });
        await UseInHand();
        await Pair.RunUntilSynced();
        await Client.WaitAssertion(() => Assert.That(TryFindWindow<ArcaneForensicSpooferWindow>(out _), Is.True));

        const ForensicSpooferUiKey key = ForensicSpooferUiKey.Key;
        await SendBui(key, new ForensicSpooferCommand(ForensicSpooferAction.Rename, 1, "Captain"), spooferNet);
        await SendBui(key, new ForensicSpooferCommand(ForensicSpooferAction.Rename, 1, new string('x', 33)), spooferNet);
        await SendBui(key, new ForensicSpooferCommand(ForensicSpooferAction.Select, int.MaxValue), spooferNet);
        await SendBui(key, new ForensicSpooferCommand(ForensicSpooferAction.Apply), spooferNet);
        await Server.WaitAssertion(() =>
        {
            Assert.That(SUiSys.TryGetUiState<ForensicSpooferState>(spoofer, key, out var state), Is.True);
            Assert.That(state!.Applying, Is.True);
            Assert.That(state.Selected, Is.EqualTo(1));
            Assert.That(state.Slots, Is.EqualTo(new[] { new ForensicSpooferSlot(1, 1, false, "Captain") }));
        });

        var other = ToServer(await SpawnTarget("Crowbar"));
        await Server.WaitPost(() => SEntMan.EnsureComponent<ForensicsComponent>(other).Fingerprints.Add(original));
        await RunTicks(150);
        await Interact();
        await Server.WaitAssertion(() =>
        {
            Assert.That(SEntMan.GetComponent<ForensicsComponent>(other).Fingerprints, Is.SupersetOf(new[] { original, copied }));
            Assert.That(SEntMan.GetComponent<ForensicsComponent>(source).Fingerprints, Does.Contain(copied));
            Assert.That(SEntMan.GetComponent<PaperComponent>(report).Content, Is.EqualTo("Earlier result"));
            Assert.That(HandSys.GetActiveItem(SPlayer), Is.EqualTo(spoofer));
        });

        var bag = ToServer(await SpawnTarget("ArcaneEvidenceBag"));
        await RunTicks(150);
        await Interact();
        await Server.WaitAssertion(() =>
        {
            Assert.That(!SEntMan.TryGetComponent<ForensicsComponent>(bag, out var bagTraces) ||
                        !bagTraces.Fingerprints.Contains(copied), Is.True);
        });
    }

    [Test]
    public async Task DeletingSelectedTraceFreesOnlyItsSlotAndKeepsOtherLabel()
    {
        var source = ToServer(await SpawnTarget("Wrench"));
        var spooferNet = await PlaceInHands("ArcaneForensicSpoofer");
        var spoofer = ToServer(spooferNet);
        await Server.WaitPost(() =>
        {
            var traces = SEntMan.EnsureComponent<ForensicsComponent>(source);
            for (var i = 0; i < 6; i++)
                traces.Fingerprints.Add(HandFingerprint.OrganicCode($"training-{i}", "left"));
            traces.Fibers.Add("blue training fiber");
        });

        await Interact();
        await UseInHand();
        await Pair.RunUntilSynced();

        const ForensicSpooferUiKey key = ForensicSpooferUiKey.Key;
        ForensicSpooferState State()
        {
            Assert.That(SUiSys.TryGetUiState<ForensicSpooferState>(spoofer, key, out var state), Is.True);
            return state!;
        }

        var remove = 0;
        var keep = 0;
        await Server.WaitAssertion(() =>
        {
            var slots = State().Slots;
            Assert.That(slots.Count(slot => !slot.Fiber), Is.EqualTo(5));
            Assert.That(slots.Count(slot => slot.Fiber), Is.EqualTo(1));
            remove = slots[0].Id;
            keep = slots[1].Id;
        });
        await SendBui(key, new ForensicSpooferCommand(ForensicSpooferAction.Rename, keep, "Captain"), spooferNet);
        await SendBui(key, new ForensicSpooferCommand(ForensicSpooferAction.Apply), spooferNet);
        await SendBui(key, new ForensicSpooferCommand(ForensicSpooferAction.Delete, remove), spooferNet);
        await SendBui(key, new ForensicSpooferCommand(ForensicSpooferAction.Rename, remove, "Stale edit"), spooferNet);
        await Server.WaitAssertion(() =>
        {
            var state = State();
            Assert.That(state.Selected, Is.Zero);
            Assert.That(state.Applying, Is.False);
            Assert.That(state.Slots[0], Is.EqualTo(new ForensicSpooferSlot(keep, 1, false, "Captain")));
            Assert.That(state.Slots.Any(slot => slot.Id == remove), Is.False);
        });

        await RunTicks(150);
        await Interact();
        await SendBui(key, new ForensicSpooferCommand(ForensicSpooferAction.Delete, remove), spooferNet);
        await Server.WaitAssertion(() =>
        {
            Assert.That(State().Slots.Count(slot => !slot.Fiber), Is.EqualTo(5));
            Assert.That(State().Slots[0].Note, Is.EqualTo("Captain"));
            Assert.That(State().Slots.Any(slot => slot.Id == remove), Is.False);
        });
    }

    [TestCase("ArcaneEvidenceBag")]
    [TestCase("ArcaneFingerprintLift")]
    [TestCase("MobHuman")]
    public async Task DeviceCannotReadOrPlantOnSealsCollectorsOrCharacters(string prototype)
    {
        var target = ToServer(await SpawnTarget(prototype));
        var spoofer = ToServer(await PlaceInHands("ArcaneForensicSpoofer"));
        var existing = HandFingerprint.OrganicCode("protected-evidence", "left");
        var plant = HandFingerprint.OrganicCode("different-trace", "right");

        await Server.WaitPost(() => SEntMan.EnsureComponent<ForensicsComponent>(target).Fingerprints.Add(existing));
        await Interact();
        await Server.WaitAssertion(() =>
        {
            var device = SEntMan.GetComponent<ArcaneForensicSpooferComponent>(spoofer);
            Assert.That(device.Samples, Is.Empty);
            var trace = new ImitationTrace(plant, false);
            device.Samples.Add(trace);
            device.Selected = trace;
            device.Applying = true;
        });
        await RunTicks(150);
        await Interact();
        await Server.WaitAssertion(() =>
        {
            Assert.That(SEntMan.GetComponent<ForensicsComponent>(target).Fingerprints, Does.Contain(existing));
            Assert.That(SEntMan.GetComponent<ForensicsComponent>(target).Fingerprints, Does.Not.Contain(plant));
        });
    }
}
