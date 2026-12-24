using System;
using Content.Goobstation.Server.Bloodtrak;
using Content.Goobstation.Shared.Bloodtrak;
using Content.IntegrationTests.Tests.Interaction;
using Content.Shared.Chemistry.Components;
using Content.Shared.Chemistry.Reagent;
using Content.Shared.Fluids;
using Content.Shared.Forensics.Components;
using Content.Shared.Forensics.Systems;
using Content.Shared.Interaction;
using Robust.Shared.GameObjects;
using Robust.Shared.Timing;

namespace Content.IntegrationTests.Tests._Arcane;

public sealed class BloodtrakSampleTest : InteractionTest
{
    [TestCase(false)]
    [TestCase(true)]
    public async Task TrackerOnlyAcceptsFreshAnalyzedBloodSamples(bool archived)
    {
        const string signature = "bloodtrak-training-signature";
        var collector = ToServer(await PlaceInHands("ArcaneBloodSwab"));
        var source = ToServer(await SpawnTarget("Wrench"));
        EntityUid puddle = default;
        EntityUid donor = default;
        TimeSpan original = default;
        await Server.WaitAssertion(() =>
        {
            var blood = new Solution();
            original = Server.ResolveDependency<IGameTiming>().CurTime -
                (archived ? TimeSpan.FromHours(1) : TimeSpan.FromSeconds(20));
            blood.AddReagent(new ReagentId("Blood", [new DnaData { DNA = signature, Freshness = original }]), 10);
            Assert.That(SEntMan.System<SharedPuddleSystem>().TrySpillAt(MapData.Tile, blood, out puddle, false), Is.True);
            Assert.That(SEntMan.System<ForensicsSystem>().GetSolutionsDNA(puddle), Does.Contain((signature, original)));
            donor = SEntMan.SpawnAtPosition("MobHuman", SEntMan.GetCoordinates(PlayerCoords));
            SEntMan.EnsureComponent<DnaComponent>(donor).DNA = signature;
            SEntMan.EnsureComponent<ForensicsComponent>(source).DNAs.Add((signature, original));
        });

        await Interact();
        await Drop();
        var trackerNet = await PlaceInHands("BloodTrak");
        var tracker = ToServer(trackerNet);
        await Server.WaitAssertion(() =>
        {
            var comp = SEntMan.GetComponent<BloodtrakComponent>(tracker);
            Assert.That(comp.RequiresAnalyzedSample, Is.True);
            UseOn(tracker, puddle);
            Assert.That(comp.Target, Is.Null);
            UseOn(tracker, collector);
            Assert.That(comp.Target, Is.Null);
        });

        await Drop();
        await PlaceInHands("ArcaneAdvancedForensicScanner");
        await Interact(collector, SEntMan.GetCoordinates(PlayerCoords));
        await RunTicks(120);
        await Pickup(trackerNet);
        await Server.WaitAssertion(() =>
        {
            var comp = SEntMan.GetComponent<BloodtrakComponent>(tracker);
            UseOn(tracker, collector);
            if (archived)
            {
                Assert.That(comp.Target, Is.Null);
                Assert.That(SEntMan.System<BloodtrakSystem>().TogglePinpointer(tracker), Is.False);
                return;
            }

            Assert.That(comp.Target, Is.EqualTo(donor));
            Assert.That(comp.Freshness, Is.EqualTo(original));
            Assert.That(SEntMan.System<BloodtrakSystem>().TogglePinpointer(tracker), Is.True);
            Assert.That(comp.ExpirationTime, Is.EqualTo(original + comp.MaximumTrackingDuration));
        });
    }

    private void UseOn(EntityUid tracker, EntityUid target)
    {
        SEntMan.EventBus.RaiseLocalEvent(tracker, new AfterInteractEvent(SPlayer, tracker, target,
            SEntMan.GetComponent<TransformComponent>(target).Coordinates, true));
    }
}
