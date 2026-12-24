using Content.IntegrationTests.Fixtures;
using Content.Medical.Shared.Abductor;
using Content.Shared.Body;
using Content.Shared.Humanoid;
using Content.Shared.Humanoid.Markings;
using Content.Trauma.Server.Abductor;
using Robust.Client.GameObjects;
using Robust.Shared.GameObjects;
using Robust.Shared.Maths;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests._Arcane.Species;

[TestFixture]
public sealed class DemonHoofedLegsTest : GameTest
{
    private static readonly EntProtoId MobDemon = "MobDemon";
    private static readonly EntProtoId OrganDemonFootLeft = "OrganDemonFootLeft";
    private static readonly ProtoId<OrganCategoryPrototype> LegLeft = "LegLeft";
    private static readonly ProtoId<OrganCategoryPrototype> FootLeft = "FootLeft";
    private static readonly ProtoId<OrganCategoryPrototype> FootRight = "FootRight";

    [Test]
    public async Task DisguiseRestorePreservesGraftedDemonFootAndDoesNotReturnMissingFoot()
    {
        var map = await Pair.CreateTestMap();
        NetEntity demonNet = default;
        EntityUid demon = default;
        EntityUid graftedFoot = default;

        await Server.WaitAssertion(() =>
        {
            demon = SSpawnAtPosition(MobDemon, map.GridCoords);
            demonNet = SEntMan.GetNetEntity(demon);

            var visualBody = SEntMan.System<SharedVisualBodySystem>();
            visualBody.ApplyMarkings(demon, new()
            {
                [LegLeft] = new()
                {
                    [HumanoidVisualLayers.LLegShape] = [new Marking("DemonLLegHoofed", [Color.White])],
                },
                [FootLeft] = new()
                {
                    [HumanoidVisualLayers.LFootShape] = [new Marking("DemonLFootHoofed", [Color.Lime])],
                },
            });

            var disguise = SEntMan.System<AbductorVestDisguiseSystem>();
            disguise.ApplyDisguise(demon);

            var body = SEntMan.System<BodySystem>();
            var originalRightFoot = body.GetOrgan(demon, FootRight)!.Value;
            var originalLeftFoot = body.GetOrgan(demon, FootLeft)!.Value;
            Assert.That(SEntMan.TryGetComponent<AbductorDisguiseStateComponent>(demon, out var disguiseState), Is.True);
            Assert.Multiple(() =>
            {
                Assert.That(disguiseState!.OriginalOrgans, Is.Not.Null);
                Assert.That(disguiseState.OriginalOrgans, Does.Contain(originalLeftFoot).And.Contain(originalRightFoot));
                Assert.That(disguiseState.OriginalOrganData, Is.Not.Null);
                Assert.That(disguiseState.OriginalOrganData, Does.ContainKey(originalLeftFoot).And.ContainKey(originalRightFoot));
                Assert.That(disguiseState.OriginalProfile, Is.Not.Null);
            });

            Assert.That(body.RemoveOrgan(demon, originalRightFoot), Is.True);
            Assert.That(body.RemoveOrgan(demon, originalLeftFoot), Is.True);

            graftedFoot = SSpawnAtPosition(OrganDemonFootLeft, map.GridCoords);
            Assert.That(body.InsertOrgan(demon, graftedFoot), Is.True);
            visualBody.ApplyMarkings(demon, new()
            {
                [FootLeft] = new()
                {
                    [HumanoidVisualLayers.LFootShape] = [new Marking("DemonLFootHoofed", [Color.Cyan])],
                },
            });

            disguise.RestoreAppearance(demon);

            Assert.That(body.GetOrgan(demon, FootRight), Is.Null);
            Assert.That(body.GetOrgan(demon, FootLeft), Is.EqualTo(graftedFoot));

            var graftedMarkings = SComp<VisualOrganMarkingsComponent>(graftedFoot);
            Assert.That(graftedMarkings.Markings[HumanoidVisualLayers.LFootShape], Has.Count.EqualTo(1));
            Assert.That(graftedMarkings.Markings[HumanoidVisualLayers.LFootShape][0].MarkingId, Is.EqualTo("DemonLFootHoofed"));
            Assert.That(graftedMarkings.Markings[HumanoidVisualLayers.LFootShape][0].MarkingColors, Is.EqualTo(new[] { Color.Cyan }));

            var leftLeg = body.GetOrgan(demon, LegLeft)!.Value;
            var legMarkings = SComp<VisualOrganMarkingsComponent>(leftLeg);
            Assert.That(legMarkings.Markings[HumanoidVisualLayers.LLegShape][0].MarkingId, Is.EqualTo("DemonLLegHoofed"));
        });

        await Pair.RunUntilSynced();

        await Client.WaitAssertion(() =>
        {
            var clientDemon = CEntMan.GetEntity(demonNet);
            var sprites = Client.System<SpriteSystem>();
            var sprite = CComp<SpriteComponent>(clientDemon);

            Assert.That(sprites.LayerMapTryGet(clientDemon, "DemonLFootHoofed-l_foot_digi", out var footLayer, false), Is.True);
            var footLayerData = (SpriteComponent.Layer) sprite[footLayer];
            Assert.That(footLayerData.Visible, Is.True);
            Assert.That(footLayerData.Color, Is.EqualTo(Color.Cyan));
            Assert.That(sprites.LayerMapTryGet(clientDemon, "DemonLLegHoofed-l_leg_digi", out var legLayer, false), Is.True);
            Assert.That(((SpriteComponent.Layer) sprite[legLayer]).Visible, Is.True);
        });
    }

    [Test]
    public async Task ReinsertedEmptyDemonFootGetsDefaultShapeWhileColoredHoofStaysIntact()
    {
        var map = await Pair.CreateTestMap();

        await Server.WaitAssertion(() =>
        {
            var demon = SSpawnAtPosition(MobDemon, map.GridCoords);
            var body = SEntMan.System<BodySystem>();
            var visualBody = SEntMan.System<SharedVisualBodySystem>();

            var originalFoot = body.GetOrgan(demon, FootLeft)!.Value;
            Assert.That(body.RemoveOrgan(demon, originalFoot), Is.True);

            var freshFoot = SSpawnAtPosition(OrganDemonFootLeft, map.GridCoords);
            Assert.That(body.InsertOrgan(demon, freshFoot), Is.True);

            var freshMarkings = SComp<VisualOrganMarkingsComponent>(freshFoot);
            Assert.That(freshMarkings.Markings[HumanoidVisualLayers.LFootShape], Has.Count.EqualTo(1));
            Assert.That(freshMarkings.Markings[HumanoidVisualLayers.LFootShape][0].MarkingId, Is.EqualTo("DemonLFootDefault"));

            visualBody.ApplyMarkings(demon, new()
            {
                [FootLeft] = new()
                {
                    [HumanoidVisualLayers.LFootShape] = [new Marking("DemonLFootHoofed", [Color.Magenta])],
                },
            });
            Assert.That(body.RemoveOrgan(demon, freshFoot), Is.True);
            Assert.That(body.InsertOrgan(demon, freshFoot), Is.True);

            Assert.That(freshMarkings.Markings[HumanoidVisualLayers.LFootShape], Has.Count.EqualTo(1));
            Assert.That(freshMarkings.Markings[HumanoidVisualLayers.LFootShape][0].MarkingId, Is.EqualTo("DemonLFootHoofed"));
            Assert.That(freshMarkings.Markings[HumanoidVisualLayers.LFootShape][0].MarkingColors, Is.EqualTo(new[] { Color.Magenta }));
        });
    }

    [Test]
    public async Task MixedLegAndFootShapesSwitchFootSpriteStateWithLegShape()
    {
        var map = await Pair.CreateTestMap();
        NetEntity demonNet = default;
        EntityUid demon = default;

        await Server.WaitPost(() =>
        {
            demon = SSpawnAtPosition(MobDemon, map.GridCoords);
            demonNet = SEntMan.GetNetEntity(demon);
            SEntMan.System<SharedVisualBodySystem>().ApplyMarkings(demon, new()
            {
                [LegLeft] = new()
                {
                    [HumanoidVisualLayers.LLegShape] = [new Marking("DemonLLegDefault", [Color.White])],
                },
                [FootLeft] = new()
                {
                    [HumanoidVisualLayers.LFootShape] = [new Marking("DemonLFootHoofed", [Color.Cyan])],
                },
            });
        });

        await Pair.RunUntilSynced();
        await Client.WaitAssertion(() =>
        {
            var clientDemon = CEntMan.GetEntity(demonNet);
            var sprites = Client.System<SpriteSystem>();
            var sprite = CComp<SpriteComponent>(clientDemon);
            var layer = sprites.LayerMapGet(clientDemon, "DemonLFootHoofed-l_foot_digi");
            Assert.That(((SpriteComponent.Layer) sprite[layer]).State.Name, Is.EqualTo("l_foot_digi_straight"));
        });

        await Server.WaitPost(() =>
        {
            SEntMan.System<SharedVisualBodySystem>().ApplyMarkings(demon, new()
            {
                [LegLeft] = new()
                {
                    [HumanoidVisualLayers.LLegShape] = [new Marking("DemonLLegHoofed", [Color.White])],
                },
            });
        });

        await Pair.RunUntilSynced();
        await Client.WaitAssertion(() =>
        {
            var clientDemon = CEntMan.GetEntity(demonNet);
            var sprites = Client.System<SpriteSystem>();
            var sprite = CComp<SpriteComponent>(clientDemon);
            var layer = sprites.LayerMapGet(clientDemon, "DemonLFootHoofed-l_foot_digi");
            Assert.That(((SpriteComponent.Layer) sprite[layer]).State.Name, Is.EqualTo("l_foot_digi"));
        });

        await Server.WaitPost(() =>
        {
            SEntMan.System<SharedVisualBodySystem>().ApplyMarkings(demon, new()
            {
                [FootLeft] = new()
                {
                    [HumanoidVisualLayers.LFootShape] = [new Marking("DemonLFootDefault", [Color.White])],
                },
            });
        });

        await Pair.RunUntilSynced();
        await Client.WaitAssertion(() =>
        {
            var clientDemon = CEntMan.GetEntity(demonNet);
            var sprites = Client.System<SpriteSystem>();
            var sprite = CComp<SpriteComponent>(clientDemon);
            var layer = sprites.LayerMapGet(clientDemon, "DemonLFootDefault-l_foot");
            Assert.That(((SpriteComponent.Layer) sprite[layer]).State.Name, Is.EqualTo("l_foot_digi_base"));
        });
    }
}
