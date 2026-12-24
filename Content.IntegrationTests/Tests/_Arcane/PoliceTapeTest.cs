using System.Linq;
using Content.Arcane.Shared.PoliceTape;
using Content.IntegrationTests.Tests.Interaction;
using Content.Server.Doors.Systems;
using Content.Server.Power.EntitySystems;
using Content.Shared.Doors.Components;
using Content.Shared.Examine;
using Content.Shared.Power;
using Content.Shared.Stacks;
using Content.Shared.Verbs;
using Robust.Client.GameObjects;
using Robust.Shared.GameObjects;
using Robust.Shared.Localization;
using Robust.Shared.Maths;

namespace Content.IntegrationTests.Tests._Arcane;

public sealed class PoliceTapeTest : InteractionTest
{
    [Test]
    public async Task OnlyClosedFullAirlocksAcceptTapeAndRepeatingDoesNotSpendIt()
    {
        await SpawnTarget("Windoor");
        var roll = ToServer(await PlaceInHands("ArcanePoliceTapeRoll", quantity: 6));
        await Interact();
        await AssertCount(roll, 6);
        await Server.WaitAssertion(() => Assert.That(SEntMan.HasComponent<PoliceTapeAttachedComponent>(STarget!.Value), Is.False));

        await Server.WaitPost(() => SEntMan.DeleteEntity(STarget!.Value));
        await SpawnTarget("Airlock");
        var door = STarget!.Value;
        var doors = SEntMan.System<DoorSystem>();
        await Server.WaitPost(() => SEntMan.System<PowerReceiverSystem>().SetNeedsPower(door, false));
        await RunTicks(5);
        await Server.WaitPost(() =>
        {
            var power = new PowerChangedEvent(true, 200);
            SEntMan.EventBus.RaiseLocalEvent(door, ref power);
            Assert.That(doors.CanOpen(door, user: SPlayer), Is.True, "Unsealed, powered airlock should permit opening.");
            Assert.That(doors.CanOpen(door), Is.True, "Unsealed airlock should accept a remote open signal.");
            doors.SetState(door, DoorState.Open);
        });
        await Interact();
        await AssertCount(roll, 6);
        await Server.WaitAssertion(() => Assert.That(SEntMan.HasComponent<PoliceTapeAttachedComponent>(door), Is.False));

        await Server.WaitPost(() => doors.SetState(door, DoorState.Closed));
        await Interact();
        await Interact();
        await AssertCount(roll, 5);
        await Server.WaitAssertion(() =>
        {
            Assert.That(SEntMan.HasComponent<PoliceTapeAttachedComponent>(door), Is.True);
            Assert.That(doors.TryOpen(door, user: SPlayer), Is.False);
            Assert.That(doors.TryOpen(door), Is.False);
            Assert.That(SEntMan.GetComponent<DoorComponent>(door).State, Is.EqualTo(DoorState.Closed));
        });
    }

    [Test]
    public async Task AnyRubberStampLeavesItsOwnInkAndTearingClearsIt()
    {
        await SpawnTarget("AirlockSecurityLocked");
        var door = STarget!.Value;
        await SpawnEntity("APCBasic", SEntMan.GetCoordinates(TargetCoords));
        await RunTicks(1);
        await PlaceInHands("ArcanePoliceTapeStrip");
        await Interact();

        await PlaceInHands("Pen");
        await Interact();
        await Server.WaitAssertion(() =>
            Assert.That(SEntMan.GetComponent<PoliceTapeAttachedComponent>(door).StampName, Is.Null));

        var approved = ToServer(await PlaceInHands("RubberStampApproved"));
        await Server.WaitPost(() => SEntMan.System<MetaDataSystem>().SetEntityName(approved, "Not the real imprint"));
        await Interact();
        await AssertStamp("stamp-component-stamped-name-approved", Color.FromHex("#00be00"));
        await Drop();

        await Server.WaitPost(() =>
        {
            var verbs = SEntMan.System<SharedVerbSystem>();
            var tear = verbs.GetLocalVerbs(door, SPlayer, typeof(AlternativeVerb))
                .Single(v => v.Text == Loc.GetString("police-tape-tear"));
            verbs.ExecuteVerb(tear, SPlayer, door);
            verbs.ExecuteVerb(tear, SPlayer, door);
        });
        await Pair.RunUntilSynced();

        await Server.WaitAssertion(() =>
        {
            Assert.That(SEntMan.HasComponent<PoliceTapeAttachedComponent>(door), Is.False);
            var held = HandSys.GetActiveItem(SPlayer);
            Assert.That(held, Is.Not.Null);
            Assert.That(SEntMan.GetComponent<StackComponent>(held!.Value).Count, Is.EqualTo(1));
            Assert.That(SEntMan.GetComponent<DoorComponent>(door).State, Is.EqualTo(DoorState.Closed));
            Assert.That(SEntMan.System<DoorSystem>().TryOpen(door, user: SPlayer, quiet: true), Is.False);
        });

        await Interact();
        await Server.WaitAssertion(() =>
        {
            var tape = SEntMan.GetComponent<PoliceTapeAttachedComponent>(door);
            Assert.That(tape.StampName, Is.Null);
            Assert.That(tape.Visual, Is.Not.Null);
            Assert.That(SEntMan.System<SharedAppearanceSystem>()
                .TryGetData<Color>(tape.Visual!.Value, PoliceTapeVisuals.StampColor, out _), Is.False);
        });

        await PlaceInHands("RubberStampDetective");
        await Interact();
        await AssertStamp("stamp-component-stamped-name-detective", Color.FromHex("#754d36"));

        EntityUid visual = default;
        await Server.WaitPost(() =>
        {
            visual = SEntMan.GetComponent<PoliceTapeAttachedComponent>(door).Visual!.Value;
            SEntMan.DeleteEntity(door);
        });
        await RunTicks(5);
        await Server.WaitAssertion(() => Assert.That(SEntMan.EntityExists(visual), Is.False));

        async Task AssertStamp(string name, Color color)
        {
            var visualNet = NetEntity.Invalid;
            await Server.WaitAssertion(() =>
            {
                var tape = SEntMan.GetComponent<PoliceTapeAttachedComponent>(door);
                var examine = SEntMan.System<ExamineSystemShared>().GetExamineText(door, SPlayer);
                Assert.That(examine.ToString(), Does.Contain(Loc.GetString("police-tape-examine-stamped",
                    ("stamp", Loc.GetString(name)))));
                Assert.That(SEntMan.System<SharedAppearanceSystem>()
                    .TryGetData<Color>(tape.Visual!.Value, PoliceTapeVisuals.StampColor, out var visualColor), Is.True);
                Assert.That(visualColor, Is.EqualTo(color));
                visualNet = SEntMan.GetNetEntity(tape.Visual!.Value);
            });
            await RunTicks(5);
            await Pair.RunUntilSynced();
            await Client.WaitAssertion(() =>
            {
                var clientVisual = ToClient(visualNet);
                var sprites = CEntMan.System<SpriteSystem>();
                Assert.That(sprites.TryGetLayer(clientVisual, "seal", out var layer, false), Is.True);
                Assert.That(layer!.Visible, Is.True);
                Assert.That(layer.Color, Is.EqualTo(color));
            });
        }
    }

    private async Task AssertCount(EntityUid roll, int count) =>
        await Server.WaitAssertion(() => Assert.That(SEntMan.GetComponent<StackComponent>(roll).Count, Is.EqualTo(count)));
}
