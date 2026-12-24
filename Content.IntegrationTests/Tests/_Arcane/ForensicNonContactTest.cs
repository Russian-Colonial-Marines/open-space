#nullable enable
using System.Linq;
using Content.Arcane.Server.Forensics;
using Content.Client.Popups;
using Content.IntegrationTests.Tests.Interaction;
using Content.Shared.Forensics.Components;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.IdentityManagement;
using Content.Shared.Interaction;
using Content.Shared.Inventory;
using Content.Shared.Labels.EntitySystems;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests._Arcane;

public sealed class ForensicNonContactTest : InteractionTest
{
    [TestCase("ArcaneFingerprintLift", null)]
    [TestCase("ArcaneFiberCollector", "ClothingHandsGlovesLeather")]
    [TestCase("ArcaneFingerprintLift", "ClothingHandsGlovesForensic")]
    [TestCase("ForensicPad", null)]
    [TestCase("ForensicPad", "ClothingHandsGlovesLeather")]
    public async Task FieldInstrumentDoesNotContaminateTheTarget(string prototype, string? glove)
    {
        EntityUid user = default;
        EntityUid tool = default;
        EntityUid target = default;
        await Server.WaitAssertion(() =>
        {
            var coords = SEntMan.GetCoordinates(PlayerCoords);
            user = SEntMan.SpawnAtPosition("MobHuman", coords);
            tool = SEntMan.SpawnAtPosition(prototype, coords);
            target = SEntMan.SpawnAtPosition("Wrench", coords);
            if (glove != null)
            {
                var gloves = SEntMan.SpawnAtPosition(glove, coords);
                Assert.That(SEntMan.System<InventorySystem>().TryEquip(user, gloves, "gloves", force: true), Is.True);
            }

            Assert.That(SEntMan.System<SharedHandsSystem>().TryPickupAnyHand(user, tool), Is.True);
            Assert.That(SEntMan.System<SharedInteractionSystem>().InteractDoAfter(user, tool, target, coords, true), Is.True);
        });
        await RunTicks(170);
        await Server.WaitAssertion(() =>
        {
            Assert.That(SEntMan.HasComponent<ArcaneCollectedSampleComponent>(tool), Is.False);
            var forensics = SEntMan.EnsureComponent<ForensicsComponent>(target);
            Assert.That(forensics.Fingerprints, Is.Empty);
            Assert.That(forensics.Fibers, Is.Empty);
            forensics.Fingerprints.Add("existing foreign trace");
            forensics.Fibers.Add("existing foreign fiber");
            var coords = SEntMan.GetComponent<TransformComponent>(target).Coordinates;
            Assert.That(SEntMan.System<SharedInteractionSystem>().InteractDoAfter(user, tool, target, coords, true), Is.True);
        });
        await RunTicks(170);
        await Server.WaitAssertion(() =>
        {
            if (prototype == "ForensicPad")
                Assert.That(SEntMan.GetComponent<ForensicPadComponent>(tool).Used, Is.False);
            else
                Assert.That(SEntMan.HasComponent<ArcaneCollectedSampleComponent>(tool), Is.True);
            var forensics = SEntMan.GetComponent<ForensicsComponent>(target);
            Assert.That(forensics.Fingerprints, Is.EquivalentTo(new[] { "existing foreign trace" }));
            Assert.That(forensics.Fibers, Is.EquivalentTo(new[] { "existing foreign fiber" }));
        });
    }

    [Test]
    public async Task EarlierControlScanCannotOverwriteACompletedPad()
    {
        var pad = ToServer(await PlaceInHands("ForensicPad"));
        var first = ToServer(await SpawnTarget("MobHuman"));
        string? expected = null;
        await Server.WaitAssertion(() =>
        {
            var coords = SEntMan.GetCoordinates(TargetCoords);
            var second = SEntMan.SpawnAtPosition("MobHuman", coords);
            var state = SEntMan.GetComponent<ForensicPadComponent>(pad);
            Assert.That(InteractSys.InteractDoAfter(SPlayer, pad, first, coords, true), Is.True);
            Assert.That(ActiveDoAfters.Count(), Is.EqualTo(1));
            state.ScanDelay = TimeSpan.Zero;
            Assert.That(InteractSys.InteractDoAfter(SPlayer, pad, second, coords, true), Is.True);
            Assert.That(state.Used, Is.True);
            expected = SEntMan.GetComponent<FingerprintComponent>(second).Fingerprint;
            Assert.That(state.Sample, Is.EqualTo(expected));
            SEntMan.System<LabelSystem>().Label(pad, "second");
            SEntMan.DeleteEntity(second);
        });
        await AwaitDoAfters();
        await Server.WaitAssertion(() =>
        {
            var state = SEntMan.GetComponent<ForensicPadComponent>(pad);
            Assert.That(state.Sample, Is.EqualTo(expected));
            Assert.That(SEntMan.System<LabelSystem>().GetLabelText(pad), Is.EqualTo("second"));
        });
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task ControlPadRechecksPrintAndAccessBeforeLabeling(bool gloves)
    {
        var pad = ToServer(await PlaceInHands("ForensicPad"));
        var target = ToServer(await SpawnTarget("MobHuman"));
        await Server.WaitAssertion(() =>
        {
            var coords = SEntMan.GetCoordinates(TargetCoords);
            Assert.That(InteractSys.InteractDoAfter(SPlayer, pad, target, coords, true), Is.True);
            Assert.That(ActiveDoAfters.Count(), Is.EqualTo(1));
            if (gloves)
            {
                var item = SEntMan.SpawnAtPosition("ClothingHandsGlovesLeather", coords);
                Assert.That(SEntMan.System<InventorySystem>().TryEquip(target, item, "gloves", force: true), Is.True);
            }
            else
                SEntMan.GetComponent<FingerprintComponent>(target).Fingerprint = "changed";
        });
        await AwaitDoAfters();
        await Server.WaitAssertion(() =>
        {
            var state = SEntMan.GetComponent<ForensicPadComponent>(pad);
            Assert.That(state.Used, Is.False);
            Assert.That(state.Sample, Is.Empty);
            Assert.That(SEntMan.System<LabelSystem>().GetLabelText(pad), Is.Null);
        });
    }

    [TestCase(true, false)]
    [TestCase(false, false)]
    [TestCase(true, true)]
    public async Task SoapDoesNotPredictCleaningFromPrivateEvidence(bool hasPrint, bool repeat)
    {
        var soap = await PlaceInHands("Soap");
        var target = ToServer(await SpawnTarget("Wrench"));
        string success = string.Empty;
        string failure = string.Empty;
        await Server.WaitPost(() =>
        {
            // Keep the act of touching in this test from adding a new trace.
            SEntMan.EnsureComponent<IgnoresFingerprintsComponent>(target);
            var forensics = SEntMan.EnsureComponent<ForensicsComponent>(target);
            forensics.Fingerprints.Clear();
            if (hasPrint)
                forensics.Fingerprints.Add("existing foreign trace");
            var loc = Server.ResolveDependency<ILocalizationManager>();
            var identity = Identity.Entity(target, SEntMan);
            success = loc.GetString("forensics-cleaning-user", ("target", identity));
            failure = loc.GetString("forensics-cleaning-cannot-clean", ("target", identity));
        });
        await Pair.RunUntilSynced();

        await Client.WaitAssertion(() =>
        {
            var clientTarget = CTarget!.Value;
            Assert.That(CEntMan.GetComponent<ForensicsComponent>(clientTarget).Fingerprints, Is.Empty);
            CEntMan.System<SharedInteractionSystem>().InteractDoAfter(CPlayer, CEntMan.GetEntity(soap), clientTarget,
                CEntMan.GetComponent<TransformComponent>(clientTarget).Coordinates, true);
            Assert.That(CEntMan.System<PopupSystem>().WorldLabels.Select(label => label.Text),
                Does.Not.Contain(failure).And.Not.Contain(success));
        });

        await Interact(awaitDoAfters: false);
        if (repeat)
        {
            await Server.WaitAssertion(() =>
            {
                Assert.That(ActiveDoAfters.Count(), Is.EqualTo(1));
                SEntMan.RemoveComponent<IgnoresFingerprintsComponent>(target);
                Assert.That(InteractSys.InteractDoAfter(SPlayer, ToServer(soap), target,
                    SEntMan.GetCoordinates(TargetCoords), true), Is.False);
                Assert.That(ActiveDoAfters, Is.Empty);
                Assert.That(SEntMan.GetComponent<ForensicsComponent>(target).Fingerprints,
                    Is.EquivalentTo(new[] { "existing foreign trace" }));
            });
        }
        await Pair.RunUntilSynced();
        await Client.WaitAssertion(() =>
        {
            var messages = CEntMan.System<PopupSystem>().WorldLabels.Select(label => label.Text).ToArray();
            Assert.That(messages.Count(text => text == (hasPrint ? success : failure)), Is.EqualTo(1));
            Assert.That(messages, Does.Not.Contain(hasPrint ? failure : success));
        });
        if (repeat)
            return;
        if (hasPrint)
            await AwaitDoAfters();
        await Server.WaitAssertion(() =>
            Assert.That(SEntMan.GetComponent<ForensicsComponent>(target).Fingerprints, Is.Empty));
    }

    [Test]
    public async Task TwoCollectorsShareOnlyTheOriginAndOrdinaryContactStillLeavesTraces()
    {
        EntityUid first = default;
        EntityUid second = default;
        await Server.WaitAssertion(() =>
        {
            var coords = SEntMan.GetCoordinates(PlayerCoords);
            var source = SEntMan.SpawnAtPosition("Wrench", coords);
            var hands = SEntMan.System<SharedHandsSystem>();
            var interaction = SEntMan.System<SharedInteractionSystem>();
            var witness = SEntMan.SpawnAtPosition("MobHuman", coords);
            Assert.That(interaction.InteractHand(witness, source), Is.True);
            var original = SEntMan.System<ArcaneForensicFingerprintSystem>().GetTraces(source);
            Assert.That(original, Has.Count.EqualTo(1));
            Assert.That(original.Single().IsPartial, Is.False);
            // Put the ordinarily touched item back on the ground before the investigators approach.
            Assert.That(hands.TryDrop(witness, source), Is.True);

            var firstUser = SEntMan.SpawnAtPosition("MobHuman", coords);
            var secondUser = SEntMan.SpawnAtPosition("MobHuman", coords);
            first = SEntMan.SpawnAtPosition("ArcaneFingerprintLift", coords);
            second = SEntMan.SpawnAtPosition("ArcaneFingerprintLift", coords);
            Assert.That(hands.TryPickupAnyHand(firstUser, first), Is.True);
            Assert.That(hands.TryPickupAnyHand(secondUser, second), Is.True);
            Assert.That(interaction.InteractDoAfter(firstUser, first, source, coords, true), Is.True);
            Assert.That(interaction.InteractDoAfter(secondUser, second, source, coords, true), Is.True);
        });
        await RunTicks(170);
        await Server.WaitAssertion(() =>
        {
            var firstSample = SEntMan.GetComponent<ArcaneCollectedSampleComponent>(first).Sample!;
            var secondSample = SEntMan.GetComponent<ArcaneCollectedSampleComponent>(second).Sample!;
            Assert.That(firstSample.Summary.SampleId, Is.Positive);
            Assert.That(secondSample.Summary.SampleId, Is.Positive.And.Not.EqualTo(firstSample.Summary.SampleId));
            Assert.That(firstSample.Summary.OriginId, Is.Positive.And.EqualTo(secondSample.Summary.OriginId));
            Assert.That(firstSample.Fingerprints, Has.Length.EqualTo(1));
            Assert.That(secondSample.Fingerprints, Is.EqualTo(firstSample.Fingerprints));
        });
    }
}
