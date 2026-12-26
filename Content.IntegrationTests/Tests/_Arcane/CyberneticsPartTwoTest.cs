// SPDX-License-Identifier: AGPL-3.0-or-later

using System.IO;
using System.Linq;
using Content.Arcane.Server.Augments;
using Content.Arcane.Server.Body.Organs;
using Content.Arcane.Server.Implants;
using Content.Arcane.Server.Medical.Respiration;
using Content.Arcane.Shared.Medical.Heart;
using Content.Arcane.Shared.Medical.Respiration;
using Content.Arcane.Shared.Implants;
using Content.IntegrationTests.Tests.Interaction;
using Content.Goobstation.Shared.Autosurgeon;
using Content.Lavaland.Shared.Shuttles;
using Content.Medical.Common.Body;
using Content.Medical.Shared.Body;
using Content.Medical.Shared.Traumas;
using Content.Medical.Shared.Cybernetics;
using Content.Medical.Shared.Wounds;
using Content.Server.Station.Systems;
using Content.Shared.ActionBlocker;
using Content.Shared.Antag;
using Content.Shared.Antag.Components;
using Content.Shared.Bed.Sleep;
using Content.Shared.Body;
using Content.Shared.Body.Components;
using Content.Shared.Body.Systems;
using Content.Shared.Buckle;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.Chemistry.Reagent;
using Content.Shared.Damage;
using Content.Shared.Damage.Systems;
using Content.Shared.FixedPoint;
using Content.Shared.GameTicking.Rules.Components;
using Content.Shared.Ghost;
using Content.Shared.Hands.Components;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Implants;
using Content.Shared.Implants.Components;
using Content.Shared.Mind;
using Content.Shared.Mobs;
using Content.Shared.Mobs.Components;
using Content.Shared.Mobs.Events;
using Content.Shared.Mobs.Systems;
using Content.Shared.Movement.Pulling.Components;
using Content.Shared.Movement.Pulling.Systems;
using Content.Shared.NukeOps;
using Content.Shared.Salvage.Expeditions;
using Content.Shared.Standing;
using Content.Shared.StatusEffectNew;
using Content.Shared.Teleportation.Systems;
using Content.Shared.Toggleable;
using Content.Shared.Trigger.Components;
using Content.Shared.Trigger.Components.Effects;
using Content.Shared.Trigger.Systems;
using Content.Shared.Weapons.Ranged.Components;
using Content.Shared.Weapons.Ranged.Events;
using Content.Shared.Wieldable.Components;
using Content.Trauma.Common.Wizard;
using Content.Trauma.Shared.Gateway;
using Robust.Client.GameObjects;
using Robust.Shared.EntitySerialization.Systems;
using Robust.Shared.Map.Components;
using Robust.Shared.Prototypes;
using Robust.Shared.Localization;
using Robust.Shared.Utility;
using Content.Shared.DoAfter;
using Content.Shared.Examine;
using Content.Shared.Emp;

namespace Content.IntegrationTests.Tests._Arcane;

public sealed class CyberneticsPartTwoTest : InteractionTest
{
    private static readonly ProtoId<OrganCategoryPrototype> Torso = "Torso";
    private static readonly ProtoId<OrganCategoryPrototype> Liver = "Liver";
    private static readonly ProtoId<ReagentPrototype> Toxin = "Toxin";
    private static readonly EntProtoId AdvancedLiver = "AdvancedCyberneticLiver";
    private static readonly ProtoId<OrganCategoryPrototype> ArmLeft = "ArmLeft";
    private static readonly ProtoId<OrganCategoryPrototype> ArmRight = "ArmRight";
    private static readonly ProtoId<OrganCategoryPrototype> ArmAugment = "ArmAugment";
    private static readonly ProtoId<OrganCategoryPrototype> ReviverSlot = "ArcaneReviver";
    private static readonly EntProtoId Human = "MobHuman";
    private static readonly EntProtoId LeftLaserAutosurgeon = "AutosurgeonLeftLaserArm";
    private static readonly EntProtoId TacticalDeniability = "TacticalDeniabilityImplant";
    private static readonly EntProtoId MacroBomb = "MacroBombImplant";
    private static readonly EntProtoId Reinforcement = "ReinforcementRadioSyndicateNukeops";
    private static readonly ProtoId<AntagSpecifierPrototype> Commander = "NukeopsCommander";

    [TestCase(5)]
    [TestCase(6)]
    public async Task CyberneticLiverFiltersToxinVariantsByCombinedDose(int dose)
    {
        await Server.WaitAssertion(() =>
        {
            var area = SEntMan.GetCoordinates(PlayerCoords);
            var patient = SEntMan.SpawnAttachedTo(Human, area);
            var bodies = SEntMan.System<BodySystem>();
            var liver = SEntMan.SpawnAttachedTo(AdvancedLiver, area);
            Assert.That(bodies.RemoveOrgan(patient, bodies.GetOrgan(patient, Liver)!.Value), Is.True);
            Assert.That(bodies.InsertOrgan(patient, liver), Is.True);
            var tolerance = SEntMan.GetComponent<CyberneticLiverComponent>(liver).Tolerance;
            var blood = SEntMan.GetComponent<BloodstreamComponent>(patient);
            var solutions = SEntMan.System<SharedSolutionContainerSystem>();
            Assert.That(solutions.TryGetSolution(patient, blood.BloodSolutionName, out var solution, out var chemicals), Is.True);
            var tagged = new ReagentId(Toxin.Id, [new DnaData { DNA = "donor" }]);
            var plain = new ReagentId(Toxin.Id, null);
            Assert.That(solutions.TryAddReagent(solution!.Value, tagged, dose, out _), Is.True);
            Assert.That(solutions.TryAddReagent(solution.Value, plain, dose, out _), Is.True);
            Assert.That(chemicals!.GetReagentQuantity(tagged), Is.EqualTo((FixedPoint2) dose));
            Assert.That(chemicals.GetReagentQuantity(plain), Is.EqualTo((FixedPoint2) dose));

            SEntMan.System<CyberneticLiverSystem>().Update(0f);

            var expected = dose * 2 > tolerance ? (FixedPoint2) dose : FixedPoint2.Zero;
            Assert.That(chemicals.GetReagentQuantity(tagged), Is.EqualTo(expected));
            Assert.That(chemicals.GetReagentQuantity(plain), Is.EqualTo(expected));
        });
    }

    private (EntityUid Patient, EntityUid Torso, EntityUid Implant, ReviverImplantComponent Reviver) InstallReviver(
        string prototype = "ReviverAugment")
    {
        var area = SEntMan.GetCoordinates(TargetCoords);
        var patient = SEntMan.SpawnAttachedTo(Human, area);
        var implant = SEntMan.SpawnAttachedTo(new EntProtoId(prototype), area);
        var torso = SEntMan.System<BodySystem>().GetOrgan(patient, Torso)!.Value;
        var anatomy = SEntMan.System<BodyPartSystem>();
        Assert.That(anatomy.TryAddSlot(torso, ReviverSlot), Is.True);
        Assert.That(anatomy.InsertOrgan(torso, implant), Is.True);
        return (patient, torso, implant, SEntMan.GetComponent<ReviverImplantComponent>(implant));
    }

    [TestCase("ReviverAugment", "Asphyxiation", 75, MobState.Alive, 16)]
    [TestCase("ReviverAugment", "Asphyxiation", 120, MobState.SoftCrit, 42)]
    [TestCase("ReviverAugment", "Asphyxiation", 205, MobState.Dead, 86)]
    [TestCase("ReviverAugment", "Heat", 205, MobState.Dead, 125)]
    [TestCase("ReviverAugment", "Blunt", 150, MobState.Critical, 65)]
    [TestCase("BasicReviverAugment", "Blunt", 110, MobState.SoftCrit, 55)]
    public async Task ReviverRestoresConsciousness(string prototype, string type, int amount, MobState initial, int seconds)
    {
        await AddAtmosphere();
        await RunSeconds(3);
        EntityUid patient = default;
        ReviverImplantComponent reviver = null!;
        var states = SEntMan.System<MobStateSystem>();
        var hearts = SEntMan.System<HeartRateSystem>();
        await Server.WaitAssertion(() =>
        {
            var installed = InstallReviver(prototype);
            patient = installed.Patient;
            reviver = installed.Reviver;
            Assert.That(SEntMan.System<DamageableSystem>().TryChangeDamage(installed.Torso,
                new DamageSpecifier { DamageDict = { [type] = amount } },
                ignoreResistances: true, canMiss: false), Is.True);
            Assert.That(SEntMan.GetComponent<MobStateComponent>(patient).CurrentState, Is.EqualTo(initial));
            if (initial == MobState.Alive)
                Assert.That(SEntMan.HasComponent<SleepingComponent>(patient), Is.True);
            if (initial == MobState.Dead)
            {
                var heart = hearts.GetHeart(patient)!.Value;
                hearts.SetRate(heart.Owner, heart.Comp!, 0, false);
            }
        });

        if (initial == MobState.Dead)
        {
            if (type == "Heat")
            {
                await RunSeconds(20);
                seconds -= 20;
                await Server.WaitAssertion(() =>
                {
                    Assert.That(states.IsDead(patient), Is.True);
                    Assert.That(reviver.Cost, Is.LessThan(reviver.ReviveCost));
                });
            }

            await RunSeconds(14);
            seconds -= 14;
            await Server.WaitAssertion(() =>
            {
                Assert.That(states.IsDead(patient), Is.False);
                Assert.That(hearts.GetHeart(patient)!.Value.Comp!.CurrentRate, Is.Positive);
                Assert.That(reviver.Cost, Is.GreaterThanOrEqualTo(reviver.ReviveCost));
            });
        }

        await RunSeconds(seconds);
        await Server.WaitAssertion(() =>
        {
            AssertRecovered(patient);
            Assert.That(reviver.ReviveAt, Is.Null);
            Assert.That(reviver.Cost, Is.GreaterThan(TimeSpan.Zero));
            Assert.That(reviver.Cost, Is.LessThan(initial == MobState.Dead ? reviver.ReviveCost * 2 : reviver.ReviveCost));
        });
        await RunSeconds(12);
        await Server.WaitAssertion(() => AssertRecovered(patient));
    }

    [Test]
    public async Task BasicReviverDoesNotDropBackIntoCritAfterBlunt110()
    {
        await AddAtmosphere();
        await RunSeconds(3);
        EntityUid patient = default;
        EntityUid torso = default;
        ReviverImplantComponent reviver = null!;
        var states = SEntMan.System<MobStateSystem>();
        var damage = SEntMan.System<DamageableSystem>();
        var thresholds = SEntMan.System<MobThresholdSystem>();
        var breathing = SEntMan.System<BloodstreamSystem>();
        await Server.WaitAssertion(() =>
        {
            var installed = InstallReviver("BasicReviverAugment");
            patient = installed.Patient;
            torso = installed.Torso;
            reviver = installed.Reviver;
            Assert.That(damage.TryChangeDamage(torso,
                new DamageSpecifier { DamageDict = { ["Blunt"] = 110 } },
                ignoreResistances: true, canMiss: false), Is.True);
        });

        var woke = false;
        var relapses = 0;
        var transitions = new List<string>();
        var lastState = MobState.SoftCrit;
        for (var s = 1; s <= 70; s++)
        {
            await RunSeconds(1);
            await Server.WaitAssertion(() =>
            {
                var st = SEntMan.GetComponent<MobStateComponent>(patient).CurrentState;
                var vital = thresholds.CheckVitalDamage(patient);
                var all = damage.GetAllDamage(patient).DamageDict;
                var air = all.GetValueOrDefault("Airloss");
                var brute = all.GetValueOrDefault("Brute");
                var ox = all.GetValueOrDefault("Asphyxiation");
                var bl = all.GetValueOrDefault("Blunt");
                if (st != lastState || s % 4 == 0 || (woke && st != MobState.Alive))
                {
                    var blood = breathing.GetBloodLevel(patient);
                    transitions.Add($"t={s}s state={st} vital={vital} brute={brute} blunt={bl} ox={ox} air={air} blood={blood:F3} reviveAt={reviver.ReviveAt != null} supportUntil={reviver.SupportUntil != null}");
                }
                if (woke && st != MobState.Alive)
                    relapses++;
                if (st == MobState.Alive)
                    woke = true;
                lastState = st;
            });
        }

        Assert.That(woke, Is.True, "Patient never woke up.\n" + string.Join("\n", transitions));
        Assert.That(relapses, Is.Zero, "Patient dropped back into crit after waking.\n" + string.Join("\n", transitions));
    }

    [Test]
    public async Task ReviverSupportsRecoveryFromBloodLoss()
    {
        await AddAtmosphere();
        await RunSeconds(3);
        EntityUid patient = default;
        ReviverImplantComponent reviver = null!;
        var blood = SEntMan.System<BloodstreamSystem>();
        var states = SEntMan.System<MobStateSystem>();
        var damage = SEntMan.System<DamageableSystem>();
        await Server.WaitAssertion(() =>
        {
            var installed = InstallReviver();
            patient = installed.Patient;
            reviver = installed.Reviver;
            var volume = SEntMan.GetComponent<BloodstreamComponent>(patient).BloodReferenceSolution.Volume;
            Assert.That(blood.TryModifyBloodLevel(patient, -volume * 45 / 100));
            Assert.That(damage.TryChangeDamage(installed.Torso,
                new DamageSpecifier { DamageDict = { ["Heat"] = 205 } },
                ignoreResistances: true, canMiss: false));
            Assert.That(states.IsDead(patient), Is.True);
        });

        await RunSeconds(230);
        var remaining = FixedPoint2.Zero;
        await Server.WaitAssertion(() =>
        {
            AssertRecovered(patient);
            Assert.That(blood.GetBloodLevel(patient), Is.LessThan(0.9f));
            Assert.That(reviver.SupportUntil, Is.Not.Null);
            remaining = damage.GetAllDamage(patient).DamageDict["Heat"];
            Assert.That(remaining, Is.GreaterThan(FixedPoint2.Zero));
        });

        // Allow natural blood regeneration, then observe the patient during recharge.
        await RunSeconds(120);
        await Server.WaitAssertion(() =>
        {
            AssertRecovered(patient);
            Assert.That(blood.GetBloodLevel(patient), Is.GreaterThanOrEqualTo(0.9f));
            Assert.That(reviver.ReviveAt, Is.Null);
            Assert.That(reviver.SupportUntil, Is.Null);
            Assert.That(damage.GetAllDamage(patient).DamageDict["Heat"], Is.EqualTo(remaining));
            Assert.That(reviver.Cost, Is.LessThan(reviver.ReviveCost * 2));
        });
    }

    [TestCase(0)]
    [TestCase(30)]
    [TestCase(45)]
    public async Task ReviverRespondsToOxygenWakeBetweenDoses(int bloodLoss)
    {
        await Server.WaitAssertion(() =>
        {
            var (patient, torso, _, reviver) = InstallReviver("BasicReviverAugment");
            var damage = SEntMan.System<DamageableSystem>();
            var status = SEntMan.System<StatusEffectsSystem>();
            var system = SEntMan.System<ReviverImplantSystem>();
            var blood = SEntMan.GetComponent<BloodstreamComponent>(patient);
            if (bloodLoss != 0)
                Assert.That(SEntMan.System<BloodstreamSystem>().TryModifyBloodLevel(patient,
                    -blood.BloodReferenceSolution.Volume * bloodLoss / 100));
            SEntMan.GetComponent<CPRRespirationComponent>(patient).HasBreathReserve = true;
            var threshold = FixedPoint2.New(SEntMan.System<OxygenThresholdSystem>().GetThreshold(patient)!.Value);
            void ChangeOxygen(FixedPoint2 delta) => Assert.That(damage.TryChangeDamage(torso,
                new DamageSpecifier { DamageDict = { ["Asphyxiation"] = delta } },
                ignoreResistances: true, canMiss: false));
            ChangeOxygen(threshold);
            Assert.That(status.TryGetStatusEffect(patient, OxygenKnockoutSystem.OxygenSleep, out _));

            var now = Server.Timing.CurTime;
            reviver.NextHeal = now;
            system.Update(0f); // Start while knocked out; wake before its next dose.
            Assert.That(reviver.ReviveAt, Is.Not.Null);
            var paid = reviver.Cost = TimeSpan.FromSeconds(4);
            ChangeOxygen(8 - threshold);
            Assert.That(status.TryGetStatusEffect(patient, OxygenKnockoutSystem.OxygenSleep, out _), Is.False);
            Assert.That(SEntMan.System<MobStateSystem>().IsAlive(patient));

            if (bloodLoss == 0)
            {
                Assert.That(reviver.ReviveAt, Is.Null);
                Assert.That(reviver.SupportUntil, Is.Null);
                Assert.That(reviver.CooldownUntil, Is.EqualTo(now + paid));
                reviver.NextHeal = now;
                system.Update(0f);
                Assert.That(damage.GetAllDamage(patient).DamageDict["Asphyxiation"], Is.EqualTo((FixedPoint2) 8));
                Assert.That(reviver.Cost, Is.EqualTo(paid));
                Assert.That(reviver.CooldownUntil, Is.EqualTo(now + paid));
                return;
            }

            // A real blood deficit must keep the window open through the predicted regeneration interval.
            var deficit = blood.BloodlossThreshold - SEntMan.System<BloodstreamSystem>().GetBloodLevel(patient);
            var updates = Math.Ceiling(deficit * blood.BloodReferenceSolution.Volume.Float() / blood.BloodRefreshAmount.Float());
            Assert.That(reviver.SupportUntil, Is.EqualTo(now + blood.AdjustedUpdateInterval * updates));
            Assert.That(reviver.ReviveAt, Is.Not.Null);
            reviver.NextHeal = now;
            system.Update(0f);
            Assert.That(damage.GetAllDamage(patient).DamageDict["Asphyxiation"], Is.EqualTo((FixedPoint2) 3));
            Assert.That(reviver.Cost, Is.GreaterThan(paid));
        });
    }

    [TestCase(0, false)]
    [TestCase(30, false)]
    [TestCase(30, true)]
    public async Task ReviverPreservesSupportOnExternalWake(int bloodLoss, bool withOxygenKnockout)
    {
        Action verifyRelapse = null;
        await Server.WaitAssertion(() =>
        {
            var (patient, torso, _, reviver) = InstallReviver("BasicReviverAugment");
            var damage = SEntMan.System<DamageableSystem>();
            var mobState = SEntMan.System<MobStateSystem>();
            var status = SEntMan.System<StatusEffectsSystem>();
            var system = SEntMan.System<ReviverImplantSystem>();
            var blood = SEntMan.GetComponent<BloodstreamComponent>(patient);
            if (bloodLoss != 0)
                Assert.That(SEntMan.System<BloodstreamSystem>().TryModifyBloodLevel(patient,
                    -blood.BloodReferenceSolution.Volume * bloodLoss / 100));
            SEntMan.GetComponent<CPRRespirationComponent>(patient).HasBreathReserve = true;

            void ChangeDamage(string type, FixedPoint2 delta) => Assert.That(damage.TryChangeDamage(torso,
                new DamageSpecifier { DamageDict = { [type] = delta } },
                ignoreResistances: true, canMiss: false));

            var initialOxy = FixedPoint2.Zero;
            var initialBlunt = FixedPoint2.New(110);
            if (withOxygenKnockout)
            {
                initialOxy = FixedPoint2.New(SEntMan.System<OxygenThresholdSystem>().GetThreshold(patient)!.Value);
                initialBlunt -= initialOxy;
                ChangeDamage("Asphyxiation", initialOxy);
            }
            ChangeDamage("Blunt", initialBlunt);
            Assert.That(SEntMan.GetComponent<MobStateComponent>(patient).CurrentState, Is.EqualTo(MobState.SoftCrit));
            Assert.That(status.TryGetStatusEffect(patient, OxygenKnockoutSystem.OxygenSleep, out _), Is.EqualTo(withOxygenKnockout));

            var now = Server.Timing.CurTime;
            reviver.NextHeal = now;
            system.Update(0f);
            Assert.That(reviver.ReviveAt, Is.Not.Null);
            var paid = reviver.Cost = TimeSpan.FromSeconds(4);

            // External treatment wakes the patient from SoftCrit (and oxygen sleep, when present) between implant ticks.
            ChangeDamage("Blunt", 10 - initialBlunt);
            ChangeDamage("Asphyxiation", 8 - initialOxy);
            Assert.That(mobState.IsAlive(patient), Is.True);
            Assert.That(status.TryGetStatusEffect(patient, OxygenKnockoutSystem.OxygenSleep, out _), Is.False);

            if (bloodLoss == 0)
            {
                Assert.That(reviver.ReviveAt, Is.Null);
                Assert.That(reviver.SupportUntil, Is.Null);
                Assert.That(reviver.CooldownUntil, Is.EqualTo(now + paid));
                reviver.NextHeal = now;
                system.Update(0f);
                var afterNoDeficit = damage.GetAllDamage(patient).DamageDict;
                Assert.That(afterNoDeficit["Asphyxiation"], Is.EqualTo((FixedPoint2) 8));
                Assert.That(afterNoDeficit["Blunt"], Is.EqualTo((FixedPoint2) 10));
                Assert.That(reviver.Cost, Is.EqualTo(paid));
                return;
            }

            var deficit = blood.BloodlossThreshold - SEntMan.System<BloodstreamSystem>().GetBloodLevel(patient);
            var updates = Math.Ceiling(deficit * blood.BloodReferenceSolution.Volume.Float() / blood.BloodRefreshAmount.Float());
            var expectedUntil = now + blood.AdjustedUpdateInterval * updates;
            Assert.That(reviver.SupportUntil, Is.EqualTo(expectedUntil));
            Assert.That(reviver.ReviveAt, Is.Not.Null);

            reviver.NextHeal = now;
            system.Update(0f);
            var afterSupport = damage.GetAllDamage(patient).DamageDict;
            Assert.That(afterSupport["Asphyxiation"], Is.EqualTo((FixedPoint2) 3));
            Assert.That(afterSupport["Blunt"], Is.EqualTo((FixedPoint2) 10));
            Assert.That(reviver.Cost, Is.GreaterThan(paid));

            var bloodSystem = SEntMan.System<BloodstreamSystem>();
            var bloodLevel = bloodSystem.GetBloodLevel(patient);
            var nextBloodUpdate = blood.NextUpdate;
            var nextDose = reviver.NextHeal;
            var cycle = reviver.ReviveAt;
            var supportCost = reviver.Cost;
            verifyRelapse = () =>
            {
                // A new wake at a later time would extend the deadline if it called CompleteWake again.
                Assert.That(Server.Timing.CurTime, Is.GreaterThan(now).And.LessThan(nextDose));
                Assert.That(Server.Timing.CurTime, Is.LessThan(nextBloodUpdate));
                Assert.That(bloodSystem.GetBloodLevel(patient), Is.EqualTo(bloodLevel));
                Assert.That(reviver.NextHeal, Is.EqualTo(nextDose));

                ChangeDamage("Blunt", 100);
                Assert.That(SEntMan.GetComponent<MobStateComponent>(patient).CurrentState, Is.EqualTo(MobState.SoftCrit));
                ChangeDamage("Blunt", -100);
                Assert.That(mobState.IsAlive(patient), Is.True);
                Assert.That(reviver.SupportUntil, Is.EqualTo(expectedUntil));
                Assert.That(reviver.ReviveAt, Is.EqualTo(cycle));
                Assert.That(reviver.Cost, Is.EqualTo(supportCost));
            };
        });

        if (verifyRelapse == null)
            return;

        await RunTicksSync(1);
        await Server.WaitAssertion(verifyRelapse);
    }

    [TestCase(80)]
    [TestCase(100)]
    public async Task ReviverShocksWithoutReplacingLostBlood(int loss)
    {
        var blood = SEntMan.System<BloodstreamSystem>();
        await Server.WaitAssertion(() =>
        {
            var (patient, _, _, reviver) = InstallReviver();
            var volume = SEntMan.GetComponent<BloodstreamComponent>(patient).BloodReferenceSolution.Volume;
            Assert.That(blood.TryModifyBloodLevel(patient, -volume * loss / 100));
            var remaining = blood.GetBloodLevel(patient);
            var states = SEntMan.System<MobStateSystem>();
            states.ChangeMobState(patient, MobState.Dead);
            reviver.ReviveAt = TimeSpan.Zero;

            // Observe the shock before natural regeneration or blood loss damage ticks.
            SEntMan.System<ReviverImplantSystem>().Update(0f);
            Assert.That(states.IsDead(patient), Is.False);
            Assert.That(reviver.Cost, Is.GreaterThanOrEqualTo(reviver.ReviveCost));
            Assert.That(blood.GetBloodLevel(patient), Is.EqualTo(remaining));
        });
    }

    [TestCase(8)]
    [TestCase(13)]
    public async Task ReviverHealsDamageWithoutClosingGunshotWounds(int amount)
    {
        await Server.WaitAssertion(() =>
        {
            var (patient, torso, _, reviver) = InstallReviver();
            var damage = SEntMan.System<DamageableSystem>();
            var wounds = SEntMan.System<WoundSystem>();
            Assert.That(damage.TryChangeDamage(torso,
                new DamageSpecifier { DamageDict = { ["Ballistic"] = amount } },
                ignoreResistances: true, canMiss: false));
            Assert.That(wounds.TryGetBodyWounds(patient, out var before), Is.True);
            var severity = before.Single(w => w.Comp.DamageType == "Ballistic").Comp.WoundSeverityPoint;
            var initial = damage.GetAllDamage(patient).DamageDict["Ballistic"];
            SEntMan.System<MobStateSystem>().ChangeMobState(patient, MobState.Dead);
            reviver.ReviveAt = Server.Timing.CurTime + reviver.ReviveDelay;
            SEntMan.System<ReviverImplantSystem>().Update(0f);
            Assert.That(damage.GetAllDamage(patient).DamageDict["Ballistic"], Is.LessThan(initial));
            Assert.That(wounds.TryGetBodyWounds(patient, out var after), Is.True);
            Assert.That(after.Single(w => w.Comp.DamageType == "Ballistic").Comp.WoundSeverityPoint,
                Is.EqualTo(severity));
        });
    }

    [TestCase("ReviverAugment", 3f)]
    [TestCase("BasicReviverAugment", 0.25f)]
    public async Task ReviverReducesMixedBleedingOncePerTick(string prototype, float torsoBleeding)
    {
        await Server.WaitAssertion(() =>
        {
            var (patient, torso, _, reviver) = InstallReviver(prototype);
            var blood = SEntMan.System<BloodstreamSystem>();
            var wounds = SEntMan.System<WoundSystem>();
            var stream = SEntMan.GetComponent<BloodstreamComponent>(patient);
            var system = SEntMan.System<ReviverImplantSystem>();
            var head = SEntMan.System<BodySystem>().GetOrgan(patient, "Head")!.Value;
            foreach (var part in new[] { torso, head })
            {
                Assert.That(SEntMan.System<DamageableSystem>().TryChangeDamage(part,
                    new DamageSpecifier { DamageDict = { ["Ballistic"] = 13 } },
                    ignoreResistances: true, canMiss: false));
                var wound = wounds.GetWoundableWounds(part).Single(w => w.Comp.DamageType == "Ballistic");
                var bleed = SEntMan.GetComponent<BleedInflicterComponent>(wound);
                bleed.IsBleeding = true;
                bleed.Scaling = 1;
                bleed.BleedingAmountRaw = part == torso ? torsoBleeding : 6f - torsoBleeding;
            }

            // Wound creation may also seed the independent (non-wound) source.
            stream.BleedAmountNotFromWounds = 2f;
            var update = new BloodstreamUpdateEvent();
            SEntMan.EventBus.RaiseLocalEvent(patient, ref update);
            Assert.That(stream.BleedAmount, Is.EqualTo(8f));
            SEntMan.System<MobStateSystem>().ChangeMobState(patient, MobState.Dead);
            reviver.ReviveAt = Server.Timing.CurTime + reviver.ReviveDelay;
            var volume = blood.GetBloodLevel(patient);
            for (var expected = 7; expected >= 0; expected--)
            {
                reviver.NextHeal = TimeSpan.Zero;
                system.Update(0f);
                Assert.That(stream.BleedAmount, Is.EqualTo(expected), "cached total");
                SEntMan.EventBus.RaiseLocalEvent(patient, ref update);
                Assert.That(stream.BleedAmount, Is.EqualTo(expected), "actual total after recomputation");
                Assert.That(reviver.NextHeal, Is.EqualTo(Server.Timing.CurTime + reviver.HealInterval));
                system.Update(0f);
                Assert.That(stream.BleedAmount, Is.EqualTo(expected));
            }
            Assert.That(blood.GetBloodLevel(patient), Is.EqualTo(volume));
        });
    }

    [Test]
    public async Task ReviverPreservesBloodWhileTreatingFatalGunshots()
    {
        await AddAtmosphere();
        await RunSeconds(3);
        EntityUid patient = default;
        var blood = SEntMan.System<BloodstreamSystem>();
        var states = SEntMan.System<MobStateSystem>();
        var damage = SEntMan.System<DamageableSystem>();
        var remaining = 0f;
        await Server.WaitAssertion(() =>
        {
            var installed = InstallReviver();
            patient = installed.Patient;
            for (var i = 0; i < 25; i++)
                Assert.That(damage.TryChangeDamage(installed.Torso,
                    new DamageSpecifier { DamageDict = { ["Ballistic"] = 13 } },
                    ignoreResistances: true, canMiss: false));
            Assert.That(states.IsDead(patient), Is.True);
            remaining = blood.GetBloodLevel(patient);
            Assert.That(remaining, Is.Positive);
        });

        await RunSeconds(30);
        await Server.WaitAssertion(() =>
        {
            Assert.That(states.IsDead(patient), Is.True);
            Assert.That(SEntMan.GetComponent<BloodstreamComponent>(patient).BleedAmountFromWounds, Is.Positive);
            Assert.That(blood.GetBloodLevel(patient), Is.EqualTo(remaining));
            Assert.That(damage.GetAllDamage(patient).DamageDict["Ballistic"], Is.LessThan((FixedPoint2) 325));
        });

        await WaitForTreatment(patient, () => SEntMan.GetComponent<BloodstreamComponent>(patient).BleedAmountFromWounds == 0);
        await WaitForTreatment(patient, () => states.IsAlive(patient));
        await Server.WaitAssertion(() => AssertRecovered(patient));
    }

    // Stop at the first qualifying treatment tick; the cap is only a failure deadline.
    private async Task WaitForTreatment(EntityUid patient, Func<bool> reached)
    {
        var step = 0f;
        await Server.WaitAssertion(() =>
            step = (float) SEntMan.System<BodySystem>().GetOrgans<ReviverImplantComponent>(patient).Single().Comp.HealInterval.TotalSeconds);
        for (var elapsed = 0f; elapsed < 300; elapsed += step)
        {
            var done = false;
            await Server.WaitAssertion(() => done = reached());
            if (done)
                return;
            await RunSeconds(step);
        }

        await Server.WaitAssertion(() => Assert.That(reached(), Is.True));
    }

    [Test]
    public async Task ReviverLecterMagazine()
    {
        const int distance = 2;
        await AddAtmosphere();
        for (var x = 2; x <= distance + 1; x++)
        {
            var tile = SEntMan.GetNetCoordinates(SEntMan.GetCoordinates(PlayerCoords).Offset(new Vector2(x, 0f)));
            await SetTile(Plating, tile, MapData.Grid);
            if (x == distance)
                TargetCoords = tile;
        }

        EntityUid patient = default;
        await Server.WaitAssertion(() =>
        {
            // InteractionTestMob normally only has one hand.
            SEntMan.System<SharedHandsSystem>().AddHand(SPlayer, "hand_left", HandLocation.Left);
            patient = InstallReviver().Patient;
        });

        var gun = await PlaceInHands("WeaponRifleLecter");
        await UseInHand();
        Assert.That(Comp<WieldableComponent>(gun).Wielded, Is.True);
        await Server.WaitPost(() =>
        {
            var uid = ToServer(gun);
            var chamber = SEntMan.GetComponent<ChamberMagazineAmmoProviderComponent>(uid);
            if (chamber.BoltClosed == false)
                SGun.UseChambered(uid, chamber, SPlayer);
        });
        await RunSeconds(2);
        await SetCombatMode(true);
        await RunTicks(5);
        var target = SEntMan.GetNetEntity(patient);
        var rifle = ToServer(gun);
        Assert.That(SGun.GetAmmoCount(rifle), Is.EqualTo(25));

        // Holding the trigger sends a new request whenever the gun is ready.
        var deadline = Server.Timing.CurTime + TimeSpan.FromSeconds(10);
        while (Server.Timing.CurTime < deadline && SGun.GetAmmoCount(rifle) > 0)
        {
            await Client.WaitPost(() =>
            {
                if (CEntMan.GetComponent<GunComponent>(ToClient(gun)).NextFire > Client.Timing.CurTime)
                    return;
                CEntMan.RaisePredictiveEvent(new RequestShootEvent
                {
                    Gun = gun,
                    Coordinates = TargetCoords,
                    Target = target,
                    Continuous = true,
                });
            });
            await RunTicks(1);
        }
        await Client.WaitPost(() => CEntMan.RaisePredictiveEvent(new RequestStopShootEvent { Gun = gun }));
        await RunSeconds(1);
        await Server.WaitAssertion(() =>
        {
            Assert.That(SGun.GetAmmoCount(rifle), Is.Zero);
            Assert.That(SEntMan.System<MobStateSystem>().IsDead(patient), Is.True);
        });

        await WaitForTreatment(patient, () => SEntMan.System<MobStateSystem>().IsAlive(patient) &&
            SEntMan.GetComponent<BloodstreamComponent>(patient).BleedAmount == 0);
        await Server.WaitAssertion(() =>
        {
            AssertRecovered(patient);
            Assert.That(SEntMan.GetComponent<BloodstreamComponent>(patient).BleedAmount, Is.Zero);
        });
    }

    [Test]
    public async Task ReviverRetriesAfterBloodlessRelapse()
    {
        await AddAtmosphere();
        await RunSeconds(3);
        EntityUid patient = default;
        ReviverImplantComponent reviver = null!;
        var blood = SEntMan.System<BloodstreamSystem>();
        var states = SEntMan.System<MobStateSystem>();
        await Server.WaitAssertion(() =>
        {
            var installed = InstallReviver();
            patient = installed.Patient;
            reviver = installed.Reviver;
            var volume = SEntMan.GetComponent<BloodstreamComponent>(patient).BloodReferenceSolution.Volume;
            Assert.That(blood.TryModifyBloodLevel(patient, -volume));
            Assert.That(SEntMan.System<DamageableSystem>().TryChangeDamage(installed.Torso,
                new DamageSpecifier { DamageDict = { ["Heat"] = 160 } },
                ignoreResistances: true, canMiss: false));
            states.ChangeMobState(patient, MobState.Dead);
        });

        await RunSeconds(60);
        await Server.WaitAssertion(() =>
        {
            Assert.That(reviver.ReviveAt, Is.Not.Null);
            Assert.That(reviver.Cost, Is.GreaterThanOrEqualTo(reviver.ReviveCost * 2));
            var volume = SEntMan.GetComponent<BloodstreamComponent>(patient).BloodReferenceSolution.Volume;
            Assert.That(blood.TryModifyBloodLevel(patient, volume));
        });

        await RunSeconds(150);
        await Server.WaitAssertion(() =>
        {
            AssertRecovered(patient);
            Assert.That(reviver.Cost, Is.GreaterThanOrEqualTo(reviver.ReviveCost * 2));
        });
    }

    [TestCase(8, false)]
    [TestCase(120, true)]
    public async Task ReviverDoesNotRestartTreatmentForNewInjuriesDuringRecovery(int injury, bool fatal)
    {
        await AddAtmosphere();
        EntityUid patient = default;
        EntityUid torso = default;
        ReviverImplantComponent reviver = null!;
        var damage = SEntMan.System<DamageableSystem>();
        var afterInjury = FixedPoint2.Zero;
        await Server.WaitAssertion(() =>
        {
            (patient, torso, _, reviver) = InstallReviver();
            var volume = SEntMan.GetComponent<BloodstreamComponent>(patient).BloodReferenceSolution.Volume;
            Assert.That(SEntMan.System<BloodstreamSystem>().TryModifyBloodLevel(patient, -volume * 0.3f));
            Assert.That(damage.TryChangeDamage(torso, new DamageSpecifier { DamageDict = { ["Heat"] = 110 } },
                ignoreResistances: true, canMiss: false));
        });
        // Observe the first conscious tick, before the next treatment dose.
        for (var i = 0; i < 30 * 45; i++)
        {
            await RunTicks(1);
            var awake = false;
            await Server.WaitAssertion(() => awake = SEntMan.System<MobStateSystem>().IsAlive(patient));
            if (awake)
                break;
        }
        await Server.WaitAssertion(() =>
        {
            AssertRecovered(patient);
            Assert.That(reviver.SupportUntil, Is.Not.Null);
            Assert.That(damage.TryChangeDamage(torso, new DamageSpecifier { DamageDict = { ["Heat"] = injury } },
                ignoreResistances: true, canMiss: false));
            Assert.That(SEntMan.System<MobStateSystem>().IsDead(patient), Is.EqualTo(fatal));
            afterInjury = damage.GetAllDamage(patient).DamageDict["Heat"];
        });
        await RunSeconds((float) reviver.HealInterval.TotalSeconds + 1);
        await Server.WaitAssertion(() =>
        {
            Assert.That(damage.GetAllDamage(patient).DamageDict["Heat"], Is.EqualTo(afterInjury));
            if (fatal)
            {
                Assert.That(SEntMan.System<MobStateSystem>().IsDead(patient));
                Assert.That(reviver.ReviveAt, Is.Null);
                Assert.That(reviver.SupportUntil, Is.Null);
            }
            Assert.That(reviver.Cost, Is.LessThan(reviver.ReviveCost));
        });
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task ReviverEndsSupportOnItsLastScheduledOxygenDose(bool missedWholeInterval)
    {
        await Server.WaitAssertion(() =>
        {
            var (patient, torso, _, reviver) = InstallReviver("BasicReviverAugment");
            var damage = SEntMan.System<DamageableSystem>();
            Assert.That(damage.TryChangeDamage(torso,
                new DamageSpecifier { DamageDict = { ["Asphyxiation"] = 8, ["Blunt"] = 3 } },
                ignoreResistances: true, canMiss: false));
            var now = Server.Timing.CurTime;
            reviver.ReviveAt = now;
            reviver.SupportUntil = now - (missedWholeInterval ? reviver.HealInterval : TimeSpan.FromMilliseconds(1));
            reviver.NextHeal = now;

            SEntMan.System<ReviverImplantSystem>().Update(0f);

            var after = damage.GetAllDamage(patient).DamageDict;
            Assert.That(after["Asphyxiation"], Is.EqualTo((FixedPoint2) (missedWholeInterval ? 8 : 3)));
            Assert.That(after["Blunt"], Is.EqualTo((FixedPoint2) 3));
            Assert.That(reviver.ReviveAt, Is.Null);
            Assert.That(reviver.SupportUntil, Is.Null);
        });
    }

    [Test]
    public async Task ReviverFinishesWhenNoFurtherRecoveryIsPossible()
    {
        await Server.WaitAssertion(() =>
        {
            var (patient, torso, _, reviver) = InstallReviver();
            var damage = SEntMan.System<DamageableSystem>();
            Assert.That(damage.TryChangeDamage(torso,
                new DamageSpecifier { DamageDict = { ["Cellular"] = 98 } },
                ignoreResistances: true, canMiss: false));
            Assert.That(SEntMan.System<MobStateSystem>().IsAlive(patient), Is.True);
            SEntMan.GetComponent<CPRRespirationComponent>(patient).HasBreathReserve = true;
            reviver.ReviveAt = Server.Timing.CurTime;
            reviver.NextHeal = TimeSpan.Zero;
            SEntMan.System<ReviverImplantSystem>().Update(0f);
            Assert.That(reviver.ReviveAt, Is.Null);
            Assert.That(damage.GetAllDamage(patient).DamageDict["Cellular"], Is.EqualTo((FixedPoint2) 98));
        });
    }

    private void AssertRecovered(EntityUid patient)
    {
        Assert.That(SEntMan.System<MobStateSystem>().IsAlive(patient), Is.True);
        Assert.That(SEntMan.HasComponent<SleepingComponent>(patient), Is.False);
        Assert.That(SEntMan.System<StandingStateSystem>().IsDown(patient), Is.False);
        Assert.That(SEntMan.System<ActionBlockerSystem>().CanMove(patient), Is.True);
    }

    [Test]
    public async Task ReviverCannotReplaceMissingHeart()
    {
        await AddAtmosphere();
        EntityUid patient = default;
        ReviverImplantComponent reviver = null!;
        await Server.WaitAssertion(() =>
        {
            (patient, _, _, reviver) = InstallReviver();
            var heart = SEntMan.System<HeartRateSystem>().GetHeart(patient)!.Value;
            Assert.That(SEntMan.System<BodySystem>().RemoveOrgan(patient, heart.Owner), Is.True);
            SEntMan.System<MobStateSystem>().ChangeMobState(patient, MobState.Dead);
        });
        await RunSeconds(14);
        await Server.WaitAssertion(() =>
        {
            Assert.That(SEntMan.System<MobStateSystem>().IsDead(patient), Is.True);
            Assert.That(reviver.ReviveAt, Is.Null);
            Assert.That(reviver.Cost, Is.EqualTo(TimeSpan.Zero));
        });
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task ReviverKeepsRechargeAcrossDisableAndRelapse(bool disableBeforeRecovery)
    {
        await Server.WaitAssertion(() =>
        {
            var (patient, _, implant, reviver) = InstallReviver();
            var bodies = SEntMan.System<BodySystem>();
            var states = SEntMan.System<MobStateSystem>();
            states.ChangeMobState(patient, MobState.Critical);
            reviver.ReviveAt = TimeSpan.Zero;
            reviver.Cost = reviver.ReviveCost;

            if (disableBeforeRecovery)
                Assert.That(bodies.DisableOrgan(implant), Is.True);
            states.ChangeMobState(patient, MobState.Alive);
            if (!disableBeforeRecovery)
                Assert.That(bodies.DisableOrgan(implant), Is.True);
            states.ChangeMobState(patient, MobState.Critical);
            Assert.That(bodies.EnableOrgan(implant), Is.True);

            Assert.That(reviver.ReviveAt, Is.Null);
            Assert.That(reviver.CooldownUntil, Is.EqualTo(Server.Timing.CurTime + reviver.ReviveCost));
            SEntMan.System<ReviverImplantSystem>().Update(0f);
            Assert.That(reviver.ReviveAt, Is.Null);
        });
    }

    [Test]
    public async Task ReviverChargesForTheTickThatRestoresConsciousness()
    {
        await Server.WaitAssertion(() =>
        {
            var (patient, torso, _, reviver) = InstallReviver();
            Assert.That(SEntMan.System<DamageableSystem>().TryChangeDamage(torso,
                new DamageSpecifier { DamageDict = { ["Blunt"] = 1 } },
                ignoreResistances: true, canMiss: false), Is.True);
            var states = SEntMan.System<MobStateSystem>();
            states.ChangeMobState(patient, MobState.Critical);
            reviver.ReviveAt = TimeSpan.Zero;
            reviver.Cost = reviver.ReviveCost;

            SEntMan.System<ReviverImplantSystem>().Update(0f);

            Assert.That(states.IsAlive(patient), Is.True);
            Assert.That(reviver.ReviveAt, Is.Null);
            Assert.That(reviver.CooldownUntil,
                Is.EqualTo(Server.Timing.CurTime + reviver.ReviveCost + reviver.HealCost["Brute"]));
        });
    }

    [Test]
    public async Task MapSaveOmitsTemporaryHeartStabilization()
    {
        await Server.WaitAssertion(() =>
        {
            // MobHuman is not map-savable. Use a savable entity with a persistent marker as a control.
            var subject = SEntMan.SpawnAttachedTo(null, SEntMan.GetCoordinates(PlayerCoords));
            SEntMan.EnsureComponent<ExileImplantedComponent>(subject);
            SEntMan.EnsureComponent<SoftCritSlowdownSuppressedComponent>(subject);
            using var saved = new StringWriter();
            Assert.That(SEntMan.System<MapLoaderSystem>().TrySaveEntity(subject, saved), Is.True);
            Assert.That(saved.ToString(), Does.Contain("ExileImplanted").And.Not.Contain("SoftCritSlowdownSuppressed"));
        });
    }

    private (EntityUid Patient, EntityUid Implant, Entity<ImplanterComponent> Tool) PrepareImplantExtraction(EntProtoId id)
    {
        var area = SEntMan.GetCoordinates(PlayerCoords);
        var patient = SEntMan.SpawnAttachedTo(Human, area);
        var tool = SEntMan.SpawnAttachedTo(new EntProtoId("Implanter"), area);
        var implant = SEntMan.System<SharedSubdermalImplantSystem>().AddImplant(patient, id);
        Assert.That(implant, Is.Not.Null);
        Assert.That(SEntMan.GetComponent<ImplantedComponent>(patient).ImplantContainer.ContainedEntities,
            Does.Contain(implant!.Value));
        return (patient, implant.Value, (tool, SEntMan.GetComponent<ImplanterComponent>(tool)));
    }

    [Test]
    public async Task OrdinaryImplanterRejectsExileImplant()
    {
        await Server.WaitAssertion(() =>
        {
            EntProtoId exile = "ExileImplant";
            var (patient, implant, tool) = PrepareImplantExtraction(exile);
            var previous = tool.Comp.DeimplantChosen;
            Assert.That(previous, Is.Not.EqualTo(exile));

            SEntMan.EventBus.RaiseLocalEvent(tool.Owner, new DeimplantChangeVerbMessage(exile.Id));
            var selected = tool.Comp.DeimplantChosen;

            // Completion must reject a stale choice even if it bypassed selection.
            tool.Comp.DeimplantChosen = exile;
            SEntMan.System<SharedImplanterSystem>().Draw(tool, SPlayer, patient);

            Assert.Multiple(() =>
            {
                Assert.That(selected, Is.EqualTo(previous));
                Assert.That(tool.Comp.ImplanterSlot.HasItem, Is.False);
                Assert.That(SEntMan.GetComponent<ImplantedComponent>(patient).ImplantContainer.ContainedEntities,
                    Does.Contain(implant));
            });
        });
    }

    [Test]
    public async Task OrdinaryImplanterExtractsTrackingImplant()
    {
        await Server.WaitAssertion(() =>
        {
            EntProtoId tracking = "TrackingImplant";
            var (patient, implant, tool) = PrepareImplantExtraction(tracking);
            var container = SEntMan.GetComponent<ImplantedComponent>(patient).ImplantContainer;

            SEntMan.EventBus.RaiseLocalEvent(tool.Owner, new DeimplantChangeVerbMessage(tracking.Id));
            Assert.That(tool.Comp.DeimplantChosen, Is.EqualTo(tracking));
            SEntMan.System<SharedImplanterSystem>().Draw(tool, SPlayer, patient);

            Assert.That(container.ContainedEntities, Does.Not.Contain(implant));
            Assert.That(tool.Comp.ImplanterSlot.Item, Is.EqualTo(implant));
        });
    }

    [Test]
    public async Task ExileRejectsCommandsFromPreviouslyOpenedConsoles()
    {
        await Server.WaitAssertion(() =>
        {
            var area = SEntMan.GetCoordinates(PlayerCoords);
            var patient = SEntMan.SpawnAttachedTo(Human, area);
            var dock = SEntMan.SpawnAttachedTo(new EntProtoId("ComputerShuttleMiningLavaland"), area);
            var salvage = SEntMan.SpawnAttachedTo(new EntProtoId("ComputerSalvageExpedition"), area);

            void CheckCommands(bool blocked)
            {
                var ftl = new BoundUserInterfaceMessageAttempt(patient, dock, DockingConsoleUiKey.Key,
                    new DockingConsoleFTLMessage(0));
                var claim = new BoundUserInterfaceMessageAttempt(patient, salvage, SalvageConsoleUiKey.Expedition,
                    new ClaimSalvageMessage());
                SEntMan.EventBus.RaiseLocalEvent(dock, ref ftl);
                SEntMan.EventBus.RaiseLocalEvent(salvage, ref claim);
                Assert.That(ftl.Cancelled, Is.EqualTo(blocked));
                Assert.That(claim.Cancelled, Is.EqualTo(blocked));
            }

            CheckCommands(false);
            Assert.That(SEntMan.System<SharedSubdermalImplantSystem>().AddImplant(patient, "ExileImplant"), Is.Not.Null);
            CheckCommands(true);
        });
    }

    [TestCase(true, true)]
    [TestCase(false, true)]
    [TestCase(true, false)]
    [TestCase(false, false)]
    public async Task ExileGatewayCollisionPreservesPullOnlyWhenRejected(bool subjectIsPuller, bool hasExile)
    {
        EntityUid subject = default;
        EntityUid other = default;
        EntityUid sourcePortal = default;
        EntityUid destPortal = default;
        EntityUid puller = default;
        EntityUid pulled = default;

        await Server.WaitAssertion(() =>
        {
            var stations = SEntMan.System<ServerStationSystem>();
            var links = SEntMan.System<LinkedEntitySystem>();
            var pulling = SEntMan.System<PullingSystem>();
            var xforms = SEntMan.System<SharedTransformSystem>();
            var maps = SEntMan.System<SharedMapSystem>();

            var area = MapData.GridCoords;
            var station = SEntMan.SpawnAttachedTo("TestStation", area);
            stations.AddGridToStation(station, MapData.Grid);

            var gridComp = SEntMan.GetComponent<MapGridComponent>(MapData.Grid);
            var tile = maps.GetTileRef(MapData.Grid, gridComp, area).Tile;
            var startCoords = area.Offset(new Vector2(0.5f, 0.5f));
            var sourceCoords = area.Offset(new Vector2(2f, 0.5f));
            var destCoords = area.Offset(new Vector2(8f, 0.5f));
            maps.SetTile(MapData.Grid, gridComp, sourceCoords, tile);
            maps.SetTile(MapData.Grid, gridComp, destCoords, tile);

            sourcePortal = SEntMan.SpawnAttachedTo("PortalGatewayBlue", sourceCoords);
            destPortal = SEntMan.SpawnAttachedTo("PortalGatewayOrange", destCoords);
            SEntMan.EnsureComponent<GatewayComponent>(destPortal);
            Assert.That(links.TryLink(sourcePortal, destPortal), Is.True);

            subject = SEntMan.SpawnAttachedTo(Human, startCoords);
            other = SEntMan.SpawnAttachedTo(Human, startCoords);
            if (hasExile)
                Assert.That(SEntMan.System<SharedSubdermalImplantSystem>().AddImplant(subject, "ExileImplant"), Is.Not.Null);

            Assert.Multiple(() =>
            {
                Assert.That(SEntMan.HasComponent<ExileImplantedComponent>(subject), Is.EqualTo(hasExile), "ExileImplanted state");
                Assert.That(SEntMan.HasComponent<GatewayComponent>(destPortal), Is.True, "destPortal GatewayComponent");
                Assert.That(stations.GetOwningStation(destPortal), Is.EqualTo(station), "destPortal owning station");
            });

            puller = subjectIsPuller ? subject : other;
            pulled = subjectIsPuller ? other : subject;
            Assert.That(pulling.TryStartPull(puller, pulled), Is.True);
            Assert.That(pulling.IsPulling(puller), Is.True);

            xforms.SetCoordinates(subject, sourceCoords);
        });

        await Pair.RunTicksSync(5);

        await Server.WaitAssertion(() =>
        {
            var pulling = SEntMan.System<PullingSystem>();
            var xforms = SEntMan.System<SharedTransformSystem>();
            var subjectMap = xforms.GetMapCoordinates(subject);
            var sourceMap = xforms.GetMapCoordinates(sourcePortal);
            var destMap = xforms.GetMapCoordinates(destPortal);
            var pullerComp = SEntMan.GetComponent<PullerComponent>(puller);
            var pullableComp = SEntMan.GetComponent<PullableComponent>(pulled);

            if (hasExile)
            {
                Assert.Multiple(() =>
                {
                    Assert.That((subjectMap.Position - sourceMap.Position).Length(), Is.LessThan(1.5f));
                    Assert.That((subjectMap.Position - destMap.Position).Length(), Is.GreaterThan(2f));
                    Assert.That(pulling.IsPulling(puller), Is.True);
                    Assert.That(pullerComp.Pulling, Is.EqualTo(pulled));
                    Assert.That(pullableComp.Puller, Is.EqualTo(puller));
                });
            }
            else
            {
                Assert.Multiple(() =>
                {
                    Assert.That((subjectMap.Position - destMap.Position).Length(), Is.LessThan(1.5f));
                    Assert.That(pulling.IsPulling(puller), Is.False);
                    Assert.That(pullerComp.Pulling, Is.Null);
                    Assert.That(pullableComp.Puller, Is.Null);
                });
            }
        });
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task TacticalDeniabilityAbsorbsMacroBombInEitherOrder(bool macroFirst)
    {
        await Server.WaitAssertion(() =>
        {
            var patient = SEntMan.SpawnAttachedTo(Human, SEntMan.GetCoordinates(PlayerCoords));
            var implants = SEntMan.System<SharedSubdermalImplantSystem>();
            var trigger = SEntMan.System<TriggerSystem>();
            var first = implants.AddImplant(patient, macroFirst ? MacroBomb : TacticalDeniability);
            Assert.That(first, Is.Not.Null);
            if (macroFirst)
                Assert.That(trigger.ActivateTimerTrigger(first!.Value, patient), Is.True);
            var second = implants.AddImplant(patient, macroFirst ? TacticalDeniability : MacroBomb);
            Assert.That(second, Is.Not.Null);
            var deniability = (macroFirst ? second : first)!.Value;
            var macro = (macroFirst ? first : second)!.Value;

            var settings = SEntMan.GetComponent<ExplosionOnTriggerComponent>(deniability);
            Assert.That(settings.TotalIntensity, Is.EqualTo(4120));
            Assert.That(settings.MaxTileIntensity, Is.EqualTo(50));
            Assert.That(settings.CanCreateVacuum, Is.True);
            Assert.That(SEntMan.GetComponent<TimerTriggerComponent>(deniability).Delay,
                Is.EqualTo(TimeSpan.FromSeconds(17)));

            Assert.That(SEntMan.IsQueuedForDeletion(macro), Is.True);
            Assert.That(SEntMan.HasComponent<ActiveTimerTriggerComponent>(macro), Is.False);
            Assert.That(trigger.Trigger(macro, patient, "timer"), Is.False,
                "The queued macro-bomb must not detonate separately before deletion.");

            var softCrit = new MobThresholdStateEvent(MobState.SoftCrit);
            SEntMan.EventBus.RaiseLocalEvent(patient, ref softCrit);
            Assert.That(softCrit.State, Is.EqualTo(MobState.Alive));
            Assert.That(SEntMan.HasComponent<ActiveTimerTriggerComponent>(deniability), Is.True);

            var lethal = new MobThresholdStateEvent(MobState.Dead);
            SEntMan.EventBus.RaiseLocalEvent(patient, ref lethal);
            Assert.That(lethal.State, Is.EqualTo(MobState.Dead),
                "Lethal hits still transition to death normally.");
        });
    }

    [Test]
    public async Task ActualDamageCrossingCriticalThresholdStartsDeniabilityTimer()
    {
        await Server.WaitAssertion(() =>
        {
            var patient = SEntMan.SpawnAttachedTo(Human, SEntMan.GetCoordinates(PlayerCoords));
            var body = SEntMan.System<BodySystem>();
            var torso = body.GetOrgan(patient, Torso);
            Assert.That(torso, Is.Not.Null);
            var implants = SEntMan.System<SharedSubdermalImplantSystem>();
            var implant = implants.AddImplant(patient, TacticalDeniability);
            Assert.That(implant, Is.Not.Null);
            var thresholds = SEntMan.System<MobThresholdSystem>();
            thresholds.SetMobStateThreshold(patient, 2, MobState.SoftCrit);
            var damage = SEntMan.System<DamageableSystem>();
            Assert.That(damage.TryChangeDamage(torso!.Value,
                new DamageSpecifier { DamageDict = { ["Blunt"] = 10 } },
                ignoreResistances: true, canMiss: false), Is.True);

            thresholds.VerifyThresholds(patient);
            Assert.That(SEntMan.GetComponent<MobStateComponent>(patient).CurrentState, Is.EqualTo(MobState.Alive));
            Assert.That(SEntMan.HasComponent<ActiveTimerTriggerComponent>(implant!.Value), Is.True);
        });
    }

    [TestCase(true, TestName = "ArmAutosurgeonRejectsMissingArmBeforeStarting")]
    [TestCase(false, TestName = "ArmAutosurgeonDoesNotSpendWhenArmIsRemovedDuringProcedure")]
    public async Task ArmAutosurgeonRemainsUsableWhenTheSelectedArmIsMissing(bool missingAtStart)
    {
        EntityUid patient = default;
        EntityUid autosurgeon = default;
        EntityUid left = default;
        await Server.WaitAssertion(() =>
        {
            var area = SEntMan.GetCoordinates(PlayerCoords);
            patient = SEntMan.SpawnAttachedTo(Human, area);
            autosurgeon = SEntMan.SpawnAttachedTo(LeftLaserAutosurgeon, area);
            SEntMan.GetComponent<AutoSurgeonComponent>(autosurgeon).DoAfterTime = TimeSpan.FromMilliseconds(100);
            var bodies = SEntMan.System<BodySystem>();
            left = bodies.GetOrgan(patient, ArmLeft)!.Value;

            if (missingAtStart)
                Assert.That(bodies.RemoveOrgan(patient, left), Is.True);

            Assert.That(SEntMan.System<SharedBuckleSystem>().TryBuckle(patient, null, autosurgeon), Is.True);
            Assert.That(SEntMan.System<SharedDoAfterSystem>().GetStatus(autosurgeon, 0),
                Is.EqualTo(missingAtStart ? DoAfterStatus.Invalid : DoAfterStatus.Running));

            if (!missingAtStart)
                Assert.That(bodies.RemoveOrgan(patient, left), Is.True);
        });

        await RunTicks(10);

        await Server.WaitAssertion(() =>
        {
            if (!missingAtStart)
                Assert.That(SEntMan.System<SharedDoAfterSystem>().GetStatus(autosurgeon, 0), Is.EqualTo(DoAfterStatus.Finished));

            var bodies = SEntMan.System<BodySystem>();
            var parts = SEntMan.System<BodyPartSystem>();
            var right = bodies.GetOrgan(patient, ArmRight)!.Value;
            Assert.That(bodies.GetOrgan(patient, ArmLeft), Is.Null);
            Assert.That(parts.GetOrgan(right, ArmAugment), Is.Null);
            Assert.That(parts.GetOrgan(left, ArmAugment), Is.Null);
            Assert.That(SEntMan.GetComponent<AutoSurgeonComponent>(autosurgeon).Used, Is.False);

            var buckle = SEntMan.System<SharedBuckleSystem>();
            buckle.Unbuckle(patient, null);
            Assert.That(bodies.InsertOrgan(patient, left), Is.True);
            Assert.That(buckle.TryBuckle(patient, null, autosurgeon), Is.True);
        });

        await RunTicks(20);

        await Server.WaitAssertion(() =>
        {
            Assert.That(SEntMan.System<BodyPartSystem>().GetOrgan(left, ArmAugment), Is.Not.Null);
            Assert.That(SEntMan.GetComponent<AutoSurgeonComponent>(autosurgeon).Used, Is.True);
        });
    }

    [Test]
    public async Task ArmAutosurgeonMakesSpaceOnlyInTheSelectedArm()
    {
        EntityUid patient = default;
        EntityUid autosurgeon = default;
        EntityUid? implanted = null;
        await Server.WaitAssertion(() =>
        {
            var area = SEntMan.GetCoordinates(PlayerCoords);
            patient = SEntMan.SpawnAttachedTo(Human, area);
            autosurgeon = SEntMan.SpawnAttachedTo(LeftLaserAutosurgeon, area);
            var comp = SEntMan.GetComponent<AutoSurgeonComponent>(autosurgeon);
            comp.DoAfterTime = TimeSpan.FromMilliseconds(100);
            var systems = SEntMan.System<BodySystem>();
            var left = systems.GetOrgan(patient, ArmLeft)!.Value;
            var parts = SEntMan.System<BodyPartSystem>();
            Assert.That(parts.HasOrganSlot(left, ArmAugment), Is.False);
            Assert.That(SEntMan.System<ExamineSystemShared>().GetExamineText(autosurgeon, patient).ToString(),
                Does.Contain(FormattedMessage.RemoveMarkupOrThrow(
                    Server.ResolveDependency<ILocalizationManager>().GetString("gun-cartridge-unspent"))));
            Assert.That(SEntMan.System<SharedBuckleSystem>().TryBuckle(patient, null, autosurgeon), Is.True);
        });

        await RunTicks(20);

        await Server.WaitAssertion(() =>
        {
            var bodies = SEntMan.System<BodySystem>();
            var parts = SEntMan.System<BodyPartSystem>();
            var left = bodies.GetOrgan(patient, ArmLeft)!.Value;
            var right = bodies.GetOrgan(patient, ArmRight)!.Value;
            implanted = parts.GetOrgan(left, ArmAugment);
            Assert.That(implanted, Is.Not.Null);
            Assert.That(SEntMan.GetComponent<MetaDataComponent>(implanted!.Value).EntityPrototype?.ID,
                Is.EqualTo("LaserArmAugment"));
            Assert.That(parts.GetOrgan(right, ArmAugment), Is.Null);
            Assert.That(SEntMan.GetComponent<AutoSurgeonComponent>(autosurgeon).Used, Is.True);
            Assert.That(SEntMan.System<ExamineSystemShared>().GetExamineText(autosurgeon, patient).ToString(),
                Does.Contain(FormattedMessage.RemoveMarkupOrThrow(
                    Server.ResolveDependency<ILocalizationManager>().GetString("gun-cartridge-spent"))));

            var buckle = SEntMan.System<SharedBuckleSystem>();
            buckle.Unbuckle(patient, null);
            Assert.That(buckle.TryBuckle(patient, null, autosurgeon), Is.True);
            Assert.That(SEntMan.System<SharedDoAfterSystem>().GetStatus(autosurgeon, 1), Is.EqualTo(DoAfterStatus.Invalid));
        });

        await RunTicks(20);

        await Server.WaitAssertion(() =>
        {
            var left = SEntMan.System<BodySystem>().GetOrgan(patient, ArmLeft)!.Value;
            Assert.That(SEntMan.System<BodyPartSystem>().GetOrgan(left, ArmAugment), Is.EqualTo(implanted));
            Assert.That(SEntMan.GetComponent<AutoSurgeonComponent>(autosurgeon).Used, Is.True);
        });
    }

    [Test]
    public async Task ReinforcementUsesOnlyTheBuyersAssignedOperation()
    {
        await Server.WaitAssertion(() =>
        {
            var area = SEntMan.GetCoordinates(PlayerCoords);
            var rule = SEntMan.SpawnAttachedTo(null, area);
            SEntMan.EnsureComponent<NukeopsRuleComponent>(rule);
            var antagComp = SEntMan.EnsureComponent<AntagSelectionComponent>(rule);
            var commander = Server.ResolveDependency<IPrototypeManager>().Index(Commander);
            var minds = SEntMan.System<SharedMindSystem>();
            var buyer = SEntMan.SpawnAttachedTo(Human, area);
            SEntMan.EnsureComponent<NukeOperativeComponent>(buyer);
            var buyerMind = minds.CreateMind(null, "Tactical map buyer");
            minds.TransferTo(buyerMind, buyer);
            var selection = new AfterAntagEntitySelectedEvent(null, buyer, (rule, antagComp), commander);
            SEntMan.EventBus.RaiseEvent(EventSource.Local, ref selection);

            var buyerMap = SEntMan.GetComponent<TacticalMapOperationComponent>(buyer);
            Assert.That(buyerMap.Rule, Is.EqualTo(rule));
            Assert.That(buyerMap.Mind, Is.EqualTo(buyerMind.Owner));
            Assert.That(buyerMap.Implant, Is.Not.Null);
            Assert.That(SEntMan.GetComponent<SubdermalImplantComponent>(buyerMap.Implant!.Value)
                .ImplantedEntity, Is.EqualTo(buyer));

            var radio = SEntMan.SpawnAttachedTo(Reinforcement, area);
            SEntMan.EventBus.RaiseLocalEvent(radio, new ItemPurchasedEvent(buyer));
            Assert.That(SEntMan.GetComponent<TacticalMapReinforcementRadioComponent>(radio).Rule, Is.EqualTo(rule));

            var reinforcement = SEntMan.SpawnAttachedTo(Human, area);
            SEntMan.EnsureComponent<NukeOperativeComponent>(reinforcement);
            var spawn = new GhostRoleSpawnerUsedEvent(radio, reinforcement);
            SEntMan.EventBus.RaiseEvent(EventSource.Local, ref spawn);

            var reinforcementMap = SEntMan.GetComponent<TacticalMapOperationComponent>(reinforcement);
            Assert.That(reinforcementMap.Rule, Is.EqualTo(rule));
            Assert.That(reinforcementMap.Mind, Is.Null);
            Assert.That(reinforcementMap.Implant, Is.Not.Null);
            var reinforcementMind = minds.CreateMind(null, "Tactical map reinforcement");
            minds.TransferTo(reinforcementMind, reinforcement);
            Assert.That(reinforcementMap.Mind, Is.EqualTo(reinforcementMind.Owner));

            var outsider = SEntMan.SpawnAttachedTo(Human, area);
            var foreignRadio = SEntMan.SpawnAttachedTo(Reinforcement, area);
            SEntMan.EventBus.RaiseLocalEvent(foreignRadio, new ItemPurchasedEvent(outsider));
            Assert.That(SEntMan.GetComponent<TacticalMapReinforcementRadioComponent>(foreignRadio).Rule, Is.Null);

            minds.WipeMind(reinforcementMind);
            minds.WipeMind(buyerMind);
            SEntMan.DeleteEntity(rule);
        });
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task BrokenLaserArmDamagesOnlyTheImplantedArm(bool leftArm)
    {
        await Server.WaitAssertion(() =>
        {
            var area = SEntMan.GetCoordinates(PlayerCoords);
            var body = SEntMan.SpawnAttachedTo(Human, area);
            var implant = SEntMan.SpawnAttachedTo(new EntProtoId("LaserArmAugment"), area);
            var bodies = SEntMan.System<BodySystem>();
            var anatomy = SEntMan.System<BodyPartSystem>();
            var damage = SEntMan.System<DamageableSystem>();
            var arm = bodies.GetOrgan(body, leftArm ? ArmLeft : ArmRight);
            Assert.That(arm, Is.Not.Null);
            Assert.That(anatomy.TryAddSlot(arm!.Value, ArmAugment), Is.True);
            Assert.That(anatomy.InsertOrgan(arm.Value, implant), Is.True);

            // Isolate damage from the permanent break from the generic cybernetics disable effect.
            SEntMan.GetComponent<CyberneticsComponent>(implant).EmpDamage = new();
            var module = SEntMan.GetComponent<DeployableArmComponent>(implant);
            module.EmpBreakChance = 1;
            var armDamage = damage.GetTotalDamage(arm.Value);
            var vitalDamage = bodies.GetVitalParts(body)
                .Select(part => (Part: part, Damage: damage.GetTotalDamage(part))).ToArray();

            var pulse = new EmpPulseEvent(0, false, false, TimeSpan.Zero, null);
            SEntMan.EventBus.RaiseLocalEvent(implant, ref pulse);

            Assert.That(module.Broken, Is.True);
            Assert.That(damage.GetTotalDamage(arm.Value), Is.GreaterThan(armDamage));
            foreach (var (part, before) in vitalDamage)
                Assert.That(damage.GetTotalDamage(part), Is.EqualTo(before),
                    "An explosion inside an implanted arm must not damage the head or torso instead.");
        });
    }

    [TestCase("LaserArmAugment")]
    [TestCase("PhotonProjectorAugment")]
    [TestCase("ArmElectrificationAugment")]
    public async Task ArmDeploysAndRetractsItsOwnItem(string augmentId)
    {
        await Server.WaitAssertion(() =>
        {
            var area = SEntMan.GetCoordinates(PlayerCoords);
            var body = SEntMan.SpawnAttachedTo(Human, area);
            var implant = SEntMan.SpawnAttachedTo(new EntProtoId(augmentId), area);
            var bodies = SEntMan.System<BodySystem>();
            var anatomy = SEntMan.System<BodyPartSystem>();
            var hands = SEntMan.System<SharedHandsSystem>();
            var arm = bodies.GetOrgan(body, ArmLeft);
            Assert.That(arm, Is.Not.Null);
            Assert.That(anatomy.TryAddSlot(arm!.Value, ArmAugment), Is.True);
            Assert.That(anatomy.InsertOrgan(arm.Value, implant), Is.True);
            var component = SEntMan.GetComponent<DeployableArmComponent>(implant);

            var toggle = new ToggleActionEvent { Performer = body };
            SEntMan.EventBus.RaiseLocalEvent(implant, toggle);
            Assert.That(toggle.Handled, Is.True);
            Assert.That(component.Item, Is.Not.Null);
            Assert.That(hands.IsHolding(body, component.Item!.Value), Is.True);

            toggle = new ToggleActionEvent { Performer = body };
            SEntMan.EventBus.RaiseLocalEvent(implant, toggle);
            Assert.That(toggle.Handled, Is.True);
            Assert.That(hands.IsHolding(body, component.Item.Value), Is.False);
        });
    }
}
