using System.Linq;
using Content.Arcane.Server.Forensics;
using Content.IntegrationTests.Tests.Interaction;
using Content.Shared._Arcane.Forensics;
using Content.Shared.Body;
using Content.Shared.Forensics.Components;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Interaction;
using Content.Shared.Inventory;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests._Arcane;

public sealed class HandFingerprintTest : InteractionTest
{
    [TestCase("ClothingHandsGlovesLatex", 1)]
    [TestCase("ClothingHandsGlovesLeather", 2)]
    [TestCase("ClothingHandsGlovesForensic", 0)]
    [TestCase("ClothingHandsGlovesColorBlack", 0)]
    public async Task ServerContactRecordsOnlyAllowedCharacters(string glove, int visible)
    {
        await Server.WaitAssertion(() =>
        {
            var coords = SEntMan.GetCoordinates(PlayerCoords);
            var wearer = SEntMan.SpawnAtPosition("MobHuman", coords);
            var surface = SEntMan.SpawnAtPosition("Wrench", coords);
            var gloves = SEntMan.SpawnAtPosition(glove, coords);
            Assert.That(SEntMan.System<InventorySystem>().TryEquip(wearer, gloves, "gloves", force: true), Is.True);
            var hands = SEntMan.System<SharedHandsSystem>();
            hands.TrySetActiveHand(wearer, "left");
            Assert.That(hands.GetActiveHand(wearer), Is.EqualTo("left"));

            var contact = SEntMan.System<SharedInteractionSystem>();
            contact.DoContactInteraction(wearer, surface);
            contact.DoContactInteraction(wearer, surface);
            var traces = SEntMan.System<ArcaneForensicFingerprintSystem>().GetTraces(surface);
            Assert.That(traces, Has.Count.EqualTo(visible == 0 ? 0 : 1));
            if (visible == 0)
                return;

            var trace = traces[0];
            var fingerprint = SEntMan.GetComponent<FingerprintComponent>(wearer).Fingerprint!;
            Assert.That(trace.IsPartial, Is.True);
            Assert.That(trace.Pattern.Count(c => c != '?'), Is.EqualTo(visible));
            Assert.That(HandFingerprint.Matches(trace.Pattern, HandFingerprint.OrganicCode(fingerprint, "left")), Is.True);
        });
    }

    [Test]
    public async Task ActiveHandChangesTheTraceAndMaskedTransferDoesNotRevealTheSource()
    {
        await Server.WaitAssertion(() =>
        {
            var coords = SEntMan.GetCoordinates(PlayerCoords);
            var wearer = SEntMan.SpawnAtPosition("MobHuman", coords);
            var surface = SEntMan.SpawnAtPosition("Wrench", coords);
            var hands = SEntMan.System<SharedHandsSystem>();
            var contact = SEntMan.System<SharedInteractionSystem>();
            var fingerprints = SEntMan.System<ArcaneForensicFingerprintSystem>();
            hands.TrySetActiveHand(wearer, "left");
            Assert.That(hands.GetActiveHand(wearer), Is.EqualTo("left"));
            contact.DoContactInteraction(wearer, surface);
            Assert.That(hands.TrySetActiveHand(wearer, "right"), Is.True);
            contact.DoContactInteraction(wearer, surface);
            var traces = fingerprints.GetTraces(surface);
            Assert.That(traces, Has.Count.EqualTo(2));
            Assert.That(traces.Select(t => t.Pattern).Distinct().Count(), Is.EqualTo(2));
            Assert.That(traces.All(t => !t.IsPartial), Is.True);

            var mask = HandFingerprint.Mask(traces[0].Pattern, 1);
            var destination = SEntMan.SpawnAtPosition("Wrench", coords);
            Assert.That(fingerprints.TryApplyTrace(destination, mask), Is.True);
            Assert.That(fingerprints.TryApplyTrace(destination, mask), Is.False);
            Assert.That(fingerprints.GetTraces(destination), Is.EqualTo(new[] { new ForensicFingerprintTrace(mask, true) }));
            Assert.That(fingerprints.FindCandidates(wearer, destination, mask, out _), Is.Empty);
        });
    }

    [Test]
    public async Task MissingHandLeavesNoTraceAndCyberneticHandRetainsItsOwnCode()
    {
        await Server.WaitAssertion(() =>
        {
            var coords = SEntMan.GetCoordinates(PlayerCoords);
            var wearer = SEntMan.SpawnAtPosition("MobHuman", coords);
            var surface = SEntMan.SpawnAtPosition("Wrench", coords);
            var body = SEntMan.System<BodySystem>();
            var hands = SEntMan.System<SharedHandsSystem>();
            var contact = SEntMan.System<SharedInteractionSystem>();
            var fingerprints = SEntMan.System<ArcaneForensicFingerprintSystem>();
            var handOrgan = body.EnumerateOrgans<HandOrganComponent>(wearer)
                .Single(organ => organ.Comp2.HandID == "left").Owner;
            Assert.That(body.RemoveOrgan(wearer, handOrgan), Is.True);
            hands.SetActiveHand(wearer, null);
            contact.DoContactInteraction(wearer, surface);
            Assert.That(fingerprints.GetTraces(surface), Is.Empty);

            var prosthetic = SEntMan.SpawnAtPosition("OrganCyberneticHandLeft", coords);
            Assert.That(body.InsertOrgan(wearer, prosthetic), Is.True);
            hands.TrySetActiveHand(wearer, "left");
            Assert.That(hands.GetActiveHand(wearer), Is.EqualTo("left"));
            contact.DoContactInteraction(wearer, surface);
            var trace = fingerprints.GetTraces(surface).Single();
            Assert.That(trace.IsPartial, Is.False);
            var gameIdentity = SEntMan.GetComponent<FingerprintComponent>(wearer).Fingerprint!;
            Assert.That(trace.Pattern, Is.Not.EqualTo(HandFingerprint.OrganicCode(gameIdentity, "left")));

            var secondWearer = SEntMan.SpawnAtPosition("MobHuman", coords);
            var secondSurface = SEntMan.SpawnAtPosition("Wrench", coords);
            var secondOrganicHand = body.EnumerateOrgans<HandOrganComponent>(secondWearer)
                .Single(organ => organ.Comp2.HandID == "left").Owner;
            Assert.That(body.RemoveOrgan(wearer, prosthetic), Is.True);
            Assert.That(body.RemoveOrgan(secondWearer, secondOrganicHand), Is.True);
            Assert.That(body.InsertOrgan(secondWearer, prosthetic), Is.True);
            hands.TrySetActiveHand(secondWearer, "left");
            contact.DoContactInteraction(secondWearer, secondSurface);
            Assert.That(fingerprints.GetTraces(secondSurface).Single(), Is.EqualTo(trace));
        });
    }
}
