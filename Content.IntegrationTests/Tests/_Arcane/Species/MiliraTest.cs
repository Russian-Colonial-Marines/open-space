using System.Linq;
using Robust.Client.UserInterface;
using Content.Arcane.Client.Flight;
using Content.Arcane.Client.Humanoid;
using Content.Arcane.Shared.Flight;
using Content.Client.Actions;
using Content.Client.Humanoid;
using Content.IntegrationTests.Tests.Interaction;
using Content.Shared.Body;
using Content.Shared.Body.Systems;
using Content.Shared.Chemistry.Components;
using Content.Shared.Chemistry.Reagent;
using Content.Shared.Damage.Components;
using Content.Shared.Humanoid;
using Content.Shared.Humanoid.Markings;
using Content.Shared.Humanoid.Prototypes;
using Content.Shared.Inventory;
using Content.Shared.Item.ItemToggle;
using Content.Shared.Movement.Components;
using Content.Shared.Preferences;
using Content.Shared.Traits;
using Robust.Client.GameObjects;
using Robust.Client.UserInterface.Controls;
using Robust.Shared.Prototypes;
using Robust.Shared.Utility;

namespace Content.IntegrationTests.Tests._Arcane.Species;

public sealed class MiliraTest : InteractionTest
{
    protected override string PlayerPrototype => "MobMilira";
    private static readonly ProtoId<SpeciesPrototype> Milira = "Milira";
    private static readonly ProtoId<ReagentPrototype> StimulantsReagent = "Stimulants";
    private static readonly ProtoId<ReagentPrototype> AranespReagent = "Aranesp";

    [Test]
    public async Task EyeMarkingsAreAvailableInTheProfileEditor()
    {
        await Client.WaitAssertion(() =>
        {
            var manager = Client.ResolveDependency<MarkingManager>();
            const HumanoidVisualLayers eyes = HumanoidVisualLayers.Eyes;
            foreach (var sex in new[] { Sex.Male, Sex.Female })
            {
                var model = new MarkingsViewModel
                {
                    OrganData = manager.GetMarkingData(Milira),
                    OrganProfileData = manager.GetProfileData(Milira, sex, Color.White, Color.Blue),
                };
                model.ValidateMarkings();
                model.GetMarkingCounts("Eyes", eyes, out var required, out var limit, out _);
                Assert.That(required, Is.False);
                Assert.That(limit, Is.EqualTo(4));
                var options = manager.MarkingsByLayerAndGroupAndSex(eyes, model.OrganData["Eyes"].Group, sex);
                Assert.That(options.Keys, Is.SupersetOf(new[]
                {
                    "TattooEyeLeft", "TattooEyeRight", "TattooEyeLeftGlowy", "TattooEyeRightGlowy",
                    "GauzeLefteyePatch", "GauzeRighteyePatch", "GauzeLefteyePad", "GauzeRighteyePad", "GauzeBlindfold",
                }));
                Assert.That(model.TrySelectMarking("Eyes", eyes, "TattooEyeLeft"), Is.True);
                Assert.That(model.TrySelectMarking("Eyes", eyes, "TattooEyeRightGlowy"), Is.True);
                Assert.That(model.TrySelectMarking("Eyes", eyes, "GauzeLefteyePatch"), Is.True);
                model.ValidateMarkings();
                Assert.That(model.SelectedMarkings("Eyes", eyes), Has.Count.EqualTo(3));
            }
        });
    }

    [Test]
    public async Task WingGradientFollowsThePaletteWhenMarkingsAreRebuilt()
    {
        BoxContainer gradient = null!;
        LayerMarkingItem item = null!;
        await Client.WaitPost(() => gradient = new BoxContainer());

        foreach (var sex in new[] { Sex.Female, Sex.Male })
        {
            await Client.WaitAssertion(() =>
            {
                var manager = Client.ResolveDependency<MarkingManager>();
                var model = new MarkingsViewModel
                {
                    OrganData = manager.GetMarkingData(Milira),
                    OrganProfileData = manager.GetProfileData(Milira, sex, Color.White, Color.Blue),
                    WingGradientControls = gradient,
                };
                model.ValidateMarkings();
                var layer = HumanoidVisualLayers.Wings;
                var wings = manager.MarkingsByLayer(layer)["MiliraWings"];
                if (!model.IsMarkingSelected("Wings", layer, wings.ID))
                    Assert.That(model.TrySelectMarking("Wings", layer, wings.ID), Is.True);
                item = new LayerMarkingItem(model, "Wings", layer, wings, true);
                UiMan.WindowRoot.AddChild(item);
            });
            // The input helper clicks the center of the control. Let the new row finish layout first.
            await RunTicks(1);
            var button = item.FindControl<Button>("ColorsButton");
            await Client.WaitAssertion(() =>
            {
                Assert.That(button.VisibleInTree, Is.True);
                Assert.That(button.PixelSize.X, Is.Positive);
            });
            await ClickControl(button);
            await Client.WaitAssertion(() =>
            {
                var palette = item.FindControl<BoxContainer>("ColorsContainer");
                Assert.That(palette.VisibleInTree, Is.True);
                Assert.That(gradient.Parent, Is.SameAs(palette));
                Assert.That(gradient.VisibleInTree, Is.True);
                item.Orphan();
            });
        }
    }

    [Test]
    public async Task LanguageBudgetFollowsSpecies()
    {
        await Server.WaitAssertion(() =>
        {
            ProtoId<TraitPrototype>[] languages = ["SolCommon", "Tradeband", "Freespeak", "Elyran"];
            var profile = HumanoidCharacterProfile.DefaultWithSpecies(Milira);
            foreach (var language in languages)
                profile = profile.WithTraitPreference(language, SProtoMan);

            Assert.That(profile.TraitPreferences, Is.EquivalentTo(languages.Take(3)));
            Assert.That(profile.GetValidTraits(languages, SProtoMan), Is.EqualTo(languages.Take(3)));
            var human = profile.WithSpecies("Human");
            Assert.That(human.TraitPreferences, Has.Count.EqualTo(1));
            Assert.That(human.GetValidTraits(languages, SProtoMan), Is.EqualTo(languages.Take(1)));

            var credited = profile.WithTraitPreference("Foreigner", SProtoMan);
            ProtoId<TraitPrototype>[] affordable = ["SolCommon", "Tradeband", "Freespeak", "Foreigner"];
            Assert.That(credited.WithSpecies("Human").TraitPreferences, Is.EquivalentTo(affordable));
            Assert.That(human.GetValidTraits(languages.Append<ProtoId<TraitPrototype>>("Foreigner"), SProtoMan),
                Is.EquivalentTo(affordable));
        });
    }

    [Test]
    public async Task BodyPatternFollowsMissingAndRestoredOrgans()
    {
        const string torso = "MiliraStarglazer-full_body_starglazer";
        const string leftHand = "MiliraStarglazerLeftHand-full_body_starglazer_l_hand";
        const string rightHand = "MiliraStarglazerRightHand-full_body_starglazer_r_hand";
        const string leftLeg = "MiliraStarglazerLeftLeg-full_body_starglazer_l_leg";
        const string rightLeg = "MiliraStarglazerRightLeg-full_body_starglazer_r_leg";
        await Server.WaitPost(() =>
        {
            SEntMan.System<SharedVisualBodySystem>().ApplyMarkings(SPlayer, new()
            {
                ["Torso"] = new()
                {
                    [HumanoidVisualLayers.Special] = [new Marking("MiliraStarglazer", [Color.Blue])],
                },
            });
        });
        await RunUntilSynced();
        await Client.WaitAssertion(() =>
        {
            AssertLayer(torso, HumanoidVisualLayers.LLeg, "socks");
            AssertLayer(leftHand, HumanoidVisualLayers.LHand, "gloves");
            AssertLayer(rightHand, HumanoidVisualLayers.RHand, "gloves");
            AssertLayer(leftLeg, HumanoidVisualLayers.LLeg, "socks");
            AssertLayer(rightLeg, HumanoidVisualLayers.RLeg, "socks");
        });

        EntityUid hand = default;
        EntityUid leg = default;
        await Server.WaitAssertion(() =>
        {
            var body = SEntMan.System<BodySystem>();
            hand = body.GetOrgan(SPlayer, "HandLeft")!.Value;
            leg = body.GetOrgan(SPlayer, "LegLeft")!.Value;
            Assert.That(body.RemoveOrgan(SPlayer, hand), Is.True);
            Assert.That(body.RemoveOrgan(SPlayer, leg), Is.True);
        });
        await RunUntilSynced();
        await Client.WaitAssertion(() =>
        {
            var sprites = CEntMan.System<SpriteSystem>();
            Assert.That(sprites.LayerMapTryGet(CPlayer, leftHand, out _, false), Is.False);
            Assert.That(sprites.LayerMapTryGet(CPlayer, leftLeg, out _, false), Is.False);
            // The body and the opposite limbs retain the selected pattern and tint.
            AssertLayer(torso, HumanoidVisualLayers.LLeg, "socks");
            AssertLayer(rightHand, HumanoidVisualLayers.RHand, "gloves");
            AssertLayer(rightLeg, HumanoidVisualLayers.RLeg, "socks");
        });

        await Server.WaitAssertion(() =>
        {
            var body = SEntMan.System<BodySystem>();
            Assert.That(body.InsertOrgan(SPlayer, hand), Is.True);
            Assert.That(body.InsertOrgan(SPlayer, leg), Is.True);
        });
        await RunUntilSynced();
        await Client.WaitAssertion(() =>
        {
            AssertLayer(leftHand, HumanoidVisualLayers.LHand, "gloves");
            AssertLayer(leftLeg, HumanoidVisualLayers.LLeg, "socks");
        });

        void AssertLayer(string key, HumanoidVisualLayers organLayer, string clothingLayer)
        {
            var sprites = CEntMan.System<SpriteSystem>();
            var layer = sprites.LayerMapGet(CPlayer, key);
            Assert.That(layer, Is.GreaterThan(sprites.LayerMapGet(CPlayer, organLayer)));
            Assert.That(layer, Is.LessThan(sprites.LayerMapGet(CPlayer, clothingLayer)));
            Assert.That(((SpriteComponent.Layer) CComp<SpriteComponent>(CPlayer)[layer]).Color, Is.EqualTo(Color.Blue));
        }
    }

    [Test]
    public async Task WingTipsFollowWingPoseIndependentlyOfHair()
    {
        await RunUntilSynced();
        await Client.WaitAssertion(() =>
        {
            var profile = CComp<HumanoidProfileComponent>(CPlayer);
            profile.Customization = new() { HairGradientEnabled = true };
            CEntMan.System<MarkingGradientSystem>().FrameUpdate(0f);
            Assert.That(ClientWingLayers().Any(l => l.ShaderPrototype?.Id == "ArcaneMiliraWingTips"), Is.False);
        });
        await Server.WaitPost(() =>
        {
            var profile = SComp<HumanoidProfileComponent>(SPlayer);
            profile.Customization = new() { WingTipsEnabled = true, WingTipColor = Color.Blue };
            SEntMan.Dirty(SPlayer, profile);
        });
        await RunUntilSynced();
        await Client.WaitAssertion(() =>
        {
            Assert.That(CComp<HumanoidProfileComponent>(CPlayer).Customization.WingTipColor, Is.EqualTo(Color.Blue));
            var folded = ClientWingLayers().Single(l => l.State.Name == "milira_wings");
            Assert.That(folded.ShaderPrototype?.Id, Is.EqualTo("ArcaneMiliraWingTips"));
            Assert.That(folded.ActualRsi?.Path, Is.EqualTo(new ResPath("/Textures/_Arcane/Mobs/Species/Milira/wings_tips.rsi")));
        });
        await TriggerGroundWings();
        await AwaitDoAfters();
        await AssertClientGroundWings();
        await Client.WaitAssertion(() =>
        {
            var main = ClientWingLayers().Single(l => l.State.Name == "milira_wings_idle");
            Assert.That(main.ShaderPrototype?.Id, Is.EqualTo("ArcaneMiliraWingTips"));
            Assert.That(main.ActualRsi?.Path, Is.EqualTo(new ResPath("/Textures/_Arcane/Mobs/Species/Milira/wings_open_tips.rsi")));
            var profile = CComp<HumanoidProfileComponent>(CPlayer);
            profile.Customization = new() { HairGradientEnabled = true, WingTipsEnabled = true };
            CEntMan.System<MarkingGradientSystem>().FrameUpdate(0f);
            Assert.That(main.ShaderPrototype?.Id, Is.EqualTo("ArcaneMiliraWingTips"));
            profile.Customization = new() { HairGradientEnabled = true };
            CEntMan.System<MarkingGradientSystem>().FrameUpdate(0f);
            Assert.That(main.ShaderPrototype?.Id, Is.Not.EqualTo("ArcaneMiliraWingTips"));
            Assert.That(main.ActualRsi?.Path, Is.EqualTo(new ResPath("/Textures/_Arcane/Mobs/Species/Milira/wings_open.rsi")));
        });
    }

    [Test]
    public async Task FlightActionOpensBothWingLayersAndLandingRestoresThem()
    {
        await RunUntilSynced();
        foreach (var drainRate in new[] { 3.25f, 12.5f })
        {
            await Server.WaitPost(() =>
            {
                var flight = SComp<FlightComponent>(SPlayer);
                flight.StaminaDrainRate = drainRate;
                SEntMan.Dirty(SPlayer, flight);
            });
            await TriggerFlight();
            await AssertClientWingTransition("unfold");
            await AwaitDoAfters();
            await RunUntilSynced();
            await Server.WaitAssertion(() =>
            {
                Assert.That(SComp<FlightComponent>(SPlayer).On, Is.True);
                var flight = SComp<FlightComponent>(SPlayer);
                Assert.That(SComp<StaminaComponent>(SPlayer).ActiveDrains[flight.StaminaDrainKey].DrainRate,
                    Is.EqualTo(drainRate));
                AssertWingMarkings("MiliraWingsOpen");
                Assert.That(HandSys.EnumerateHeld(SPlayer), Is.Empty);
            });
            await AssertClientWingAnimation(true);
            await TriggerFlight();
            await RunUntilSynced();
            await AwaitClientWingPose(MiliraWingPose.Folded);
            await Client.WaitAssertion(() =>
            {
                Assert.That(CComp<FlightComponent>(CPlayer).MiliraLanding, Is.EqualTo(MiliraLanding.Voluntary));
                AssertTransition("land");
                var animation = CEntMan.System<MiliraWingAnimationSystem>();
                // Landing starts at the current wingbeat, so its remaining duration varies.
                for (var frame = 0; frame < 15 && ClientWingLayers()[0].State.Name.Contains("_land"); frame++)
                    animation.FrameUpdate(0.05f);
                AssertTransition("fold");
            });
            await AssertLanded();
        }
    }

    [Test]
    public async Task TakeoffQueuedDuringWingOpeningReusesTheOpeningDelay()
    {
        await TriggerGroundWings();
        var opening = ActiveDoAfters.Single();
        await AssertClientWingTransition("unfold");
        await Server.WaitAssertion(() =>
        {
            Assert.That(SComp<FlightComponent>(SPlayer).On, Is.False);
            Assert.That(SComp<StaminaComponent>(SPlayer).ActiveDrains.ContainsKey("flight"), Is.False);
        });

        await TriggerFlight();
        Assert.That(ActiveDoAfters.Single().Id, Is.EqualTo(opening.Id));
        Assert.That(ActiveDoAfters.Single().StartTime, Is.EqualTo(opening.StartTime));

        await AwaitDoAfters();
        await RunUntilSynced();
        await Server.WaitAssertion(() => Assert.That(SComp<FlightComponent>(SPlayer).On, Is.True));
        await AssertClientWingAnimation(true);
        await TriggerFlight();
        await AssertClientGroundWings();
        await TriggerGroundWings();
        await AssertLanded();
    }

    [Test]
    public async Task FlightKeepsMovementPenaltiesFromHeavyClothing()
    {
        await TriggerFlight();
        await AwaitDoAfters();
        await Server.WaitAssertion(() =>
        {
            var movement = SComp<MovementSpeedModifierComponent>(SPlayer);
            Assert.That(movement.ApplyGroundSpeedPenaltiesInWeightlessness, Is.True);
            var unarmoredSpeed = movement.WeightlessSprintSpeed;
            var suit = SSpawnAtPosition("ClothingOuterSuitBomb", MapData.GridCoords);
            var inventory = SEntMan.System<InventorySystem>();
            Assert.That(inventory.TryEquip(SPlayer, suit, "outerClothing", force: false), Is.True);
            Assert.That(movement.SprintSpeedModifier, Is.LessThan(1f));
            Assert.That(movement.WeightlessSprintSpeed, Is.EqualTo(unarmoredSpeed * movement.SprintSpeedModifier).Within(0.001f));
            Assert.That(inventory.TryUnequip(SPlayer, "outerClothing", out _), Is.True);
            Assert.That(movement.WeightlessSprintSpeed, Is.EqualTo(unarmoredSpeed).Within(0.001f));
        });
    }

    [Test]
    public async Task CancellingGroundOpeningClearsQueuedTakeoff()
    {
        await TriggerGroundWings();
        await TriggerFlight();
        await CancelDoAfters();
        await RunSeconds(1.25f);
        await RunUntilSynced();
        await AssertLanded();

        await TriggerFlight();
        Assert.That(ActiveDoAfters.Count(), Is.EqualTo(1));
        await AwaitDoAfters();
        await RunUntilSynced();
        await Server.WaitAssertion(() => Assert.That(SComp<FlightComponent>(SPlayer).On, Is.True));
        await TriggerFlight();
        await AssertLanded();
    }

    [Test]
    public async Task ActiveMagbootsPreventFlightAndEndItWhenSwitchedOn()
    {
        await AddGravity();
        EntityUid boots = default;
        await Server.WaitAssertion(() =>
        {
            boots = SSpawnAtPosition("ClothingShoesBootsMag", MapData.GridCoords);
            Assert.That(SEntMan.System<InventorySystem>().TryEquip(SPlayer, boots, "shoes"), Is.True);
            Assert.That(SEntMan.System<ItemToggleSystem>().TrySetActive(boots, true, SPlayer), Is.True);
        });
        await TriggerFlight();
        Assert.That(ActiveDoAfters, Is.Empty);
        await AssertLanded();

        await Server.WaitAssertion(() =>
            Assert.That(SEntMan.System<ItemToggleSystem>().TrySetActive(boots, false, SPlayer), Is.True));
        await TriggerFlight();
        await AwaitDoAfters();
        await Server.WaitAssertion(() =>
        {
            Assert.That(SComp<FlightComponent>(SPlayer).On, Is.True);
            Assert.That(SEntMan.System<ItemToggleSystem>().TrySetActive(boots, true, SPlayer), Is.True);
        });
        await RunTicks(2);
        await RunUntilSynced();
        await AssertLanded();
    }

    [Test]
    public async Task RemovingAndReinsertingWingsStopsFlightAndRestoresAction()
    {
        await TriggerFlight();
        await AwaitDoAfters();
        EntityUid wings = default;
        await Server.WaitAssertion(() =>
        {
            var body = SEntMan.System<BodySystem>();
            wings = body.GetOrgan(SPlayer, "Wings")!.Value;
            Assert.That(body.RemoveOrgan(SPlayer, wings), Is.True);
            Assert.That(SEntMan.HasComponent<FlightComponent>(SPlayer), Is.False);
            Assert.That(SComp<StaminaComponent>(SPlayer).ActiveDrains.ContainsKey("flight"), Is.False);
        });
        await RunUntilSynced();
        await Client.WaitAssertion(() => Assert.That(ClientWingLayers(), Is.Empty));
        await Server.WaitAssertion(() =>
        {
            Assert.That(HandSys.EnumerateHeld(SPlayer), Is.Empty);
            var markings = SComp<VisualOrganMarkingsComponent>(wings).Markings.Values.SelectMany(list => list);
            Assert.That(markings.Single(marking => !marking.IsChildMarking).MarkingId.Id, Is.EqualTo("MiliraWings"));
            Assert.That(SEntMan.System<BodySystem>().InsertOrgan(SPlayer, wings), Is.True);
            Assert.That(SComp<FlightComponent>(SPlayer).ToggleActionEntity, Is.Not.Null);
            AssertWingMarkings("MiliraWings");
        });
        await RunUntilSynced();
        await TriggerFlight();
        await AwaitDoAfters();
        await RunUntilSynced();
        await Server.WaitAssertion(() => Assert.That(SComp<FlightComponent>(SPlayer).On, Is.True));
        await AssertClientWingAnimation(true);
    }

    [Test]
    public async Task StimulantsCannotSustainInfiniteFlight()
    {
        await Server.WaitAssertion(() =>
        {
            var bloodstream = SEntMan.System<BloodstreamSystem>();
            var solution = new Solution();
            solution.AddReagent(StimulantsReagent, 15);
            solution.AddReagent(AranespReagent, 15);
            Assert.That(bloodstream.TryAddToBloodstream(SPlayer, solution), Is.True);
        });

        await TriggerFlight();
        await AwaitDoAfters();
        await RunSeconds(4f);

        var midFlightStamina = 0f;
        await Server.WaitAssertion(() =>
        {
            var stamina = SComp<StaminaComponent>(SPlayer);
            midFlightStamina = stamina.StaminaDamage;
            Assert.That(SComp<FlightComponent>(SPlayer).On, Is.True);
            Assert.That(midFlightStamina, Is.GreaterThan(20f));
        });

        await RunSeconds(24f);
        await RunUntilSynced();

        await Server.WaitAssertion(() =>
        {
            var flight = SComp<FlightComponent>(SPlayer);
            Assert.That(flight.On, Is.False);
            Assert.That(SComp<StaminaComponent>(SPlayer).ActiveDrains.ContainsKey("flight"), Is.False);
        });
    }

    private async Task TriggerGroundWings()
    {
        await RunUntilSynced();
        await Client.WaitAssertion(() =>
        {
            var actions = CEntMan.System<ActionsSystem>();
            var matches = actions.GetActions(CPlayer)
                .Where(action => CComp<MetaDataComponent>(action.Owner).EntityPrototype?.ID == "ActionToggleMiliraWings")
                .ToArray();
            Assert.That(matches, Has.Length.EqualTo(1), "Expected one ground wing action");
            actions.TriggerAction(matches[0]);
        });
        await RunUntilSynced();
    }

    private async Task AssertClientGroundWings()
    {
        await Server.WaitAssertion(() =>
        {
            Assert.That(SComp<FlightComponent>(SPlayer).On, Is.False);
            Assert.That(SComp<StaminaComponent>(SPlayer).ActiveDrains.ContainsKey("flight"), Is.False);
            AssertWingMarkings("MiliraWingsOpen");
        });
        await AwaitClientWingPose(MiliraWingPose.Open);
        await Client.WaitAssertion(() =>
        {
            CEntMan.System<MiliraWingAnimationSystem>().FrameUpdate(0.75f);
            var wings = ClientWingLayers();
            Assert.That(wings.Select(layer => layer.State.Name),
                Is.EquivalentTo(new[] { "milira_wings_idle", "milira_wings_idle_behind" }));
            Assert.That(wings.Select(layer => layer.AutoAnimated), Is.All.True);

            var sprites = CEntMan.System<SpriteSystem>();
            foreach (var layer in wings)
            {
                Assert.That(layer.ActualState?.IsAnimated, Is.True, $"{layer.State.Name} is static");
                var frame = layer.AnimationFrame;
                // The headless client has no renderer to queue the sprite. Cross just one frame boundary.
                sprites.ForceUpdate(CPlayer);
                sprites.FrameUpdate(layer.AnimationTimeLeft + layer.ActualState!.GetDelays().Min() / 2f);
                Assert.That(layer.AnimationFrame, Is.Not.EqualTo(frame), $"{layer.State.Name} did not advance");
            }
        });
    }

    private async Task TriggerFlight()
    {
        await RunUntilSynced();
        await Client.WaitAssertion(() =>
        {
            var flight = CComp<FlightComponent>(CPlayer);
            Assert.That(flight.ToggleActionEntity, Is.Not.Null);
            var actions = CEntMan.System<ActionsSystem>();
            actions.TriggerAction(actions.GetAction(flight.ToggleActionEntity!.Value)!.Value);
        });
        await RunUntilSynced();
    }

    private async Task AssertLanded()
    {
        await Server.WaitAssertion(() =>
        {
            Assert.That(SComp<FlightComponent>(SPlayer).On, Is.False);
            Assert.That(SComp<StaminaComponent>(SPlayer).ActiveDrains.ContainsKey("flight"), Is.False);
            Assert.That(HandSys.EnumerateHeld(SPlayer), Is.Empty);
            AssertWingMarkings("MiliraWings");
        });
        await AwaitClientWingPose(MiliraWingPose.Folded);
        await AssertClientWingAnimation(false);
    }

    private void AssertWingMarkings(string expected)
    {
        var wings = SEntMan.System<BodySystem>().GetOrgan(SPlayer, "Wings")!.Value;
        var markings = SComp<VisualOrganMarkingsComponent>(wings).Markings.Values.SelectMany(list => list).ToArray();
        Assert.That(markings.Single(marking => !marking.IsChildMarking).MarkingId.Id, Is.EqualTo(expected));
        Assert.That(markings.Single(marking => marking.IsChildMarking).MarkingId.Id, Is.EqualTo(expected + "Behind"));
    }

    private SpriteComponent.Layer[] ClientWingLayers() =>
        CComp<SpriteComponent>(CPlayer).LayerData
            .Where(layer => layer.State.Name?.StartsWith("milira_wings", System.StringComparison.Ordinal) == true)
            .ToArray();

    private async Task AwaitClientWingPose(MiliraWingPose expectedPose)
    {
        // Action processing and the next PVS snapshot need not share a tick.
        for (var i = 0; i < 12; i++)
        {
            var pose = MiliraWingPose.Folded;
            await Client.WaitPost(() => pose = CComp<FlightComponent>(CPlayer).MiliraWingPose);
            if (pose == expectedPose)
                break;
            await RunTicks(1);
        }

        await RunUntilSynced();
        await Client.WaitAssertion(() =>
            Assert.That(CComp<FlightComponent>(CPlayer).MiliraWingPose, Is.EqualTo(expectedPose)));
    }

    private async Task AssertClientWingTransition(string transition)
    {
        await AwaitClientWingPose(MiliraWingPose.Opening);
        await Client.WaitAssertion(() => AssertTransition(transition));
    }

    private void AssertTransition(string transition)
    {
        var wings = ClientWingLayers();
        Assert.Multiple(() =>
        {
            Assert.That(wings.Select(layer => layer.AutoAnimated), Is.All.False);
            Assert.That(wings.Select(layer => layer.ActualState?.DelayCount), Is.All.GreaterThan(1));
            Assert.That(wings.Select(layer => layer.State.Name), Is.EquivalentTo(new[]
            {
                $"milira_wings_{transition}",
                $"milira_wings_{transition}_behind",
            }));
        });
    }

    private async Task AssertClientWingAnimation(bool flying)
    {
        await AwaitClientWingPose(flying ? MiliraWingPose.Flying : MiliraWingPose.Folded);
        await Client.WaitAssertion(() =>
        {
            CEntMan.System<MiliraWingAnimationSystem>().FrameUpdate(1.3f);
            var wings = ClientWingLayers();
            Assert.That(wings.Select(layer => layer.State.Name),
                Is.EquivalentTo(new[] { "milira_wings", "milira_wings_behind" }));
            var sheet = new ResPath(flying
                ? "/Textures/_Arcane/Mobs/Species/Milira/wings_open.rsi"
                : "/Textures/_Arcane/Mobs/Species/Milira/wings.rsi");
            Assert.That(wings.Select(layer => layer.ActualRsi?.Path), Is.All.EqualTo(sheet));
            Assert.That(wings.Select(layer => layer.Shader), Is.All.Null);
        });
    }
}
