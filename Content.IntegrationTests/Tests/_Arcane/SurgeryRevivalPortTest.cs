// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.Arcane.Client.Surgery;
using Content.Arcane.Shared.Medical.Heart;
using Content.Arcane.Shared.Surgery;
using Content.Client._Arcane.Medical;
using Content.IntegrationTests.Tests.Interaction;
using Content.Medical.Shared.Surgery;
using Content.Medical.Shared.Surgery.Steps.Parts;
using Content.Shared.Atmos.Rotting;
using Content.Shared.Body;
using Content.Shared.Item.ItemToggle;
using Content.Shared.Medical;
using Content.Shared.Mobs;
using Content.Shared.Mobs.Components;
using Content.Shared.Mobs.Systems;
using Content.Shared.Standing;
using Robust.Client.Graphics;
using Robust.Client.UserInterface.Controls;
using Robust.Shared.Localization;

namespace Content.IntegrationTests.Tests._Arcane;

public sealed class SurgeryRevivalPortTest : InteractionTest
{
    protected override string PlayerPrototype => "MobHuman";

    [Test]
    public async Task GroinChartSelectsReviverPreparationFromImplants()
    {
        await SpawnTarget("MobHuman");
        await Server.WaitPost(() =>
        {
            Server.System<StandingStateSystem>().Down(STarget!.Value);
            SUiSys.OpenUi(STarget.Value, SurgeryUIKey.Key, SPlayer);
        });
        await Pair.RunUntilSynced();

        MedicalChartButton implants = null!;
        SurgeryChartRow reviver = null!;
        await Client.WaitAssertion(() =>
        {
            var chart = GetControlFromChildren<SurgeryChartWindow>(_ => true, UiMan.WindowRoot);
            chart.SelectDollPart(Content.Medical.Common.Targeting.TargetBodyPart.Groin);
            implants = GetControlFromChildren<MedicalChartButton>(
                b => b.Text?.Contains(Loc.GetString("arcane-surgery-chart-group-implants")) == true, chart.Operations);
            reviver = GetControlFromChildren<SurgeryChartRow>(
                row => row.OperationName.Text == Loc.GetString("arcane-surgery-chart-device-reviver"), chart.Operations);
            Assert.That(reviver.Visible, Is.False);
        });
        await ClickControl(implants);
        await Client.WaitAssertion(() => Assert.That(reviver.Visible, Is.True));
        await ClickControl(reviver.Header);
        await Pair.RunUntilSynced();
        await Client.WaitAssertion(() =>
        {
            var row = GetControlFromChildren<SurgeryChartRow>(r => r.Chain.Visible, UiMan.WindowRoot);
            Assert.That(row.Chain.ChildCount, Is.GreaterThan(1));
            var first = GetControlFromChildren<ContainerButton>(row.Chain, recursive: true);
            var current = (StyleBoxTexture) first.StyleBoxOverride!;
            foreach (var child in row.Chain.Children)
            {
                var button = child as ContainerButton ?? GetControlFromChildren<ContainerButton>(child, recursive: true);
                var box = (StyleBoxTexture) button.StyleBoxOverride!;
                Assert.That(box.Texture, Is.SameAs(current.Texture));
                if (button != first)
                    Assert.That(box.Modulate, Is.Not.EqualTo(current.Modulate));
            }
        });
        await Server.WaitAssertion(() =>
        {
            var plan = SComp<ArcaneSurgeryPlanComponent>(SPlayer);
            Assert.That(plan.Part, Is.EqualTo(Server.System<BodySystem>().GetOrgan(STarget!.Value, "Torso")));
            Assert.That(plan.Surgery?.Id, Is.EqualTo("SurgeryOpenReviverCavity"));
        });
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task OnlySurgicalBrainDefibrillationBypassesRot(bool surgery)
    {
        await SpawnTarget("MobHuman");
        var defib = await PlaceInHands("DefibrillatorCompact", enableToggleable: true);
        EntityUid brain = default;
        float integrity = 0;
        await Server.WaitAssertion(() =>
        {
            var patient = STarget!.Value;
            var bodies = Server.System<BodySystem>();
            var head = bodies.GetOrgan(patient, "Head")!.Value;
            brain = bodies.GetOrgan(patient, "Brain")!.Value;
            integrity = SComp<InternalChildOrganComponent>(brain).OrganIntegrity.Float();
            var hearts = Server.System<HeartRateSystem>();
            var heart = hearts.GetHeart(patient)!.Value;
            hearts.SetRate(heart.Owner, heart.Comp!, 0f, true);
            Server.System<MobStateSystem>().ChangeMobState(patient, MobState.Dead);
            SEntMan.EnsureComponent<RottingComponent>(patient);
            Server.System<StandingStateSystem>().Down(patient);
            SEntMan.EnsureComponent<IncisionOpenComponent>(head);
            SEntMan.EnsureComponent<SkinRetractedComponent>(head);
            SEntMan.EnsureComponent<BonesSawedComponent>(head);
            SEntMan.EnsureComponent<SurgerySpeedModifierComponent>(SPlayer).SpeedModifier = 100;
            if (surgery)
                Assert.That(Server.System<SurgerySystem>().TryDoSurgeryStep(patient, head, SPlayer, "SurgeryBrainRevival", "SurgeryStepShockBrain", out var error), Is.True, error.ToString());
            else
                Server.System<SharedDefibrillatorSystem>().Zap(SEntMan.GetEntity(defib), patient, SPlayer);
        });
        await Pair.RunTicksSync(60);
        await Server.WaitAssertion(() =>
        {
            var patient = STarget!.Value;
            Assert.That(SComp<MobStateComponent>(patient).CurrentState == MobState.Dead, Is.EqualTo(!surgery));
            var remaining = SComp<InternalChildOrganComponent>(brain).OrganIntegrity.Float();
            if (surgery)
                Assert.That(remaining, Is.EqualTo(Math.Max(20, integrity - 15)).Within(0.01));
            else
                Assert.That(remaining, Is.EqualTo(integrity).Within(0.01));
        });
    }
}
