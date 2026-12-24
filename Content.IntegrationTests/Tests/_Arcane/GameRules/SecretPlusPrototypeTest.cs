using System.Linq;
using Content.Arcane.Server.GameRules.SecretPlus;
using Content.Goobstation.Server.StationEvents.Components;
using Content.Server.Antag.Components;
using Content.Server.GameTicking;
using Content.Server.GameTicking.Rules.Components;
using Content.Server.StationEvents.Components;
using Content.Shared.Antag.Components;
using Content.Shared.Antag.Selectors;
using Content.Shared.EntityTable;
using Content.Shared.GameTicking;
using Content.Shared.GameTicking.Components;
using Content.Shared.GameTicking.Prototypes;
using Content.Trauma.Shared.BloodCult.Gamerule;
using Robust.Shared.Timing;

namespace Content.IntegrationTests.Tests._Arcane.GameRules;

[TestFixture]
[Category("GameRuleTests")]
public sealed class SecretPlusPrototypeTest
{
    private static readonly EntProtoId CalmScheduler = "BasicStationEventSchedulerNoAntag";

    private static readonly (ProtoId<GamePresetPrototype> Preset, bool InVote)[] Variants =
    [
        (new("SecretPlusLow"), true),
        (new("SecretPlusMid"), true),
        (new("SecretPlusHigh"), false),
    ];

    [Test]
    public async Task LegacyPresetsResolveToCostedRules()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var prototypes = server.ResolveDependency<IPrototypeManager>();
        var factory = server.ResolveDependency<IComponentFactory>();
        var tables = server.System<EntityTableSystem>();

        await server.WaitAssertion(() =>
        {
            var calm = prototypes.Index(new ProtoId<GamePresetPrototype>("TheGhost"));
            Assert.That(calm.ShowInVote, Is.True);
            Assert.That(calm.Rules, Does.Contain(CalmScheduler));
            Assert.That(calm.Rules, Does.Contain(new EntProtoId("ArcaneCalmSecurityEventScheduler")));

            var calmAntags = prototypes.Index(new EntProtoId("SubGamemodesCalmRule"));
            Assert.That(calmAntags.TryComp<SubGamemodesComponent>(out var submodes, factory), Is.True);
            var entry = submodes!.Rules.Single(rule => rule.PrototypeId == new EntProtoId("SpyRule"));
            Assert.That(entry.SpawnProbability, Is.EqualTo(0.05f));
            var spy = prototypes.Index(new EntProtoId("SpyRule"));
            Assert.That(spy.TryComp<AntagSelectionComponent>(out var spySelection, factory), Is.True);
            Assert.That(spySelection!.LateJoinAdditional, Is.False);
            Assert.That(spySelection.Antags.Single(), Is.TypeOf<FixedAntagCount>());
            Assert.That(((FixedAntagCount) spySelection.Antags[0]).Count, Is.EqualTo(1));

            foreach (var id in new EntProtoId[] { "ArcaneCalmSecurityLostCase", "ArcaneCalmSecurityTourist" })
            {
                var activity = prototypes.Index(id);
                Assert.That(activity.TryComp<StationEventComponent>(out var stationEvent, factory), Is.True);
                Assert.That(stationEvent!.RequiredActiveJob?.Id, Is.EqualTo("SecurityOfficer"));
                Assert.That(stationEvent.MaxOccurrences, Is.EqualTo(1));
            }

            Assert.That(prototypes.HasIndex(new ProtoId<GamePresetPrototype>("SecretPlusLowpop")), Is.False);

            var thief = prototypes.Index(new EntProtoId("Thief"));
            Assert.That(thief.HasComp<AntagRandomObjectivesComponent>(factory), Is.True);
            var ninja = prototypes.Index(new EntProtoId("NinjaSpawn"));
            Assert.That(ninja.TryComp<StationEventComponent>(out var ninjaEvent, factory), Is.True);
            Assert.That(ninjaEvent!.Weight, Is.EqualTo(2f));

            var standaloneCult = prototypes.Index(new EntProtoId("BloodCult"));
            Assert.That(standaloneCult.TryComp<BloodCultRuleComponent>(out var standaloneCultRule, factory), Is.True);
            Assert.That(standaloneCultRule!.EndRoundOnCultDefeat, Is.True);

            var mixedCult = prototypes.Index(new EntProtoId("ArcaneSecretPlusBloodCult"));
            Assert.That(mixedCult.TryComp<BloodCultRuleComponent>(out var mixedCultRule, factory), Is.True);
            Assert.That(mixedCultRule!.EndRoundOnCultDefeat, Is.False);

            var verifiedCosts = new HashSet<(string Profile, EntProtoId Rule)>();
            foreach (var (id, inVote) in Variants)
            {
                var preset = prototypes.Index(id);
                Assert.That(preset.ShowInVote, Is.EqualTo(inVote), $"{id}: preset visibility");

                var schedulerId = new EntProtoId(preset.ID);
                Assert.That(preset.Rules, Does.Contain(schedulerId), $"{id}: preset scheduler");
                var entity = prototypes.Index(schedulerId);
                Assert.That(entity.TryComp<SecretPlusComponent>(out var scheduler, factory), Is.True, $"{id}: Secret+ component");
                Assert.That(entity.TryComp<SelectedGameRulesComponent>(out var table, factory), Is.True, $"{id}: station event table");
                Assert.That(scheduler!.EventIntervalMin, Is.GreaterThan(TimeSpan.Zero), $"{id}: positive interval");
                Assert.That(scheduler.EventIntervalMax, Is.GreaterThanOrEqualTo(scheduler.EventIntervalMin), $"{id}: bounded interval");

                var profile = prototypes.Index(scheduler.ChaosProfile);
                var midround = tables.ListSpawns(table!.ScheduledGameRules).Select(entry => entry.spawn).Distinct().ToArray();
                Assert.That(midround, Is.Not.Empty, $"{id}: at least one station event");
                foreach (var candidate in midround)
                {
                    Assert.That(prototypes.Index(candidate).HasComp<StationEventComponent>(factory), Is.True, $"{candidate}: station event component");
                    CheckCost(candidate, profile);
                }

                var primary = prototypes.Index(scheduler.PrimaryAntagsWeightTable).Weights;
                var additional = prototypes.Index(scheduler.RoundStartAntagsWeightTable).Weights;
                if (preset.ID == "SecretPlusLow")
                    Assert.That(primary.ContainsKey("Wizard"), Is.False);
                else
                    Assert.That(primary["Wizard"], Is.EqualTo(preset.ID == "SecretPlusMid" ? 0.001f : 0.005f));

                if (preset.ID == "SecretPlusHigh")
                    Assert.That(primary["Xenoborgs"], Is.EqualTo(0.005f));
                else
                    Assert.That(primary.ContainsKey("Xenoborgs"), Is.False);

                Assert.That(primary["ArcaneSecretPlusBloodCult"], Is.EqualTo(primary["CosmicCult"]));
                Assert.That(additional.ContainsKey("ArcaneSecretPlusBloodCult"), Is.False);
                Assert.That(additional.ContainsKey("Wizard"), Is.False);
                Assert.That(additional.ContainsKey("Xenoborgs"), Is.False);
                Assert.That(additional.ContainsKey("SpyRule"), Is.True);
                CheckWeights(primary, profile);
                CheckWeights(additional, profile);
            }

            void CheckWeights(Dictionary<string, float> weights, SecretPlusChaosPrototype profile)
            {
                Assert.That(weights, Is.Not.Empty);
                foreach (var (id, weight) in weights)
                {
                    Assert.That(weight > 0f && float.IsFinite(weight), Is.True, $"{id}: positive finite weight");
                    CheckCost(new EntProtoId(id), profile);
                }
            }

            void CheckCost(EntProtoId id, SecretPlusChaosPrototype profile)
            {
                if (!verifiedCosts.Add((profile.ID, id)))
                    return;

                var rule = prototypes.Index(id);
                Assert.That(rule.Abstract, Is.False, $"{id}: spawnable rule");
                Assert.That(rule.HasComp<GameRuleComponent>(factory), Is.True, $"{id}: game rule component");

                if (!profile.AntagScores.TryGetValue(id, out var scores))
                {
                    Assert.That(profile.RuleScores.TryGetValue(id, out var score) && float.IsFinite(score), Is.True, $"{id}: chaos cost");
                    return;
                }

                Assert.That(scores, Is.Not.Empty, $"{id}: role costs");
                Assert.That(rule.TryComp<AntagSelectionComponent>(out var selection, factory), Is.True, $"{id}: antag selection");
                foreach (var (role, score) in scores)
                {
                    Assert.That(float.IsFinite(score), Is.True, $"{id}/{role}: finite chaos cost");
                    Assert.That(selection!.Antags.Any(selector => selector.Proto == role), Is.True, $"{id}/{role}: costed role exists");
                }
            }
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task HiddenPresetsKeepTheSecretTitleAfterPreloadAndRoundStart()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { InLobby = true });
        var server = pair.Server;
        var prototypes = server.ResolveDependency<IPrototypeManager>();
        var ticker = server.System<ServerGameTicker>();
        var timing = server.ResolveDependency<IGameTiming>();

        await server.WaitAssertion(() =>
        {
            var hidden = prototypes.EnumeratePrototypes<GamePresetPrototype>()
                .Where(preset => preset.SecretTarget != null)
                .ToArray();
            Assert.That(hidden.Select(preset => preset.ID),
                Does.Contain("SecretGreenshift").And.Contain("SecretNuke").And.Contain("SecretBloodCult"));

            foreach (var preset in hidden)
            {
                Assert.That(preset.ShowInVote, Is.False);
                var target = prototypes.Index(preset.SecretTarget!.Value);
                Assert.That(target.Rules, Is.Not.Empty);
                ticker.SetGamePreset(preset, resetDelay: 1);
                Assert.That(ticker.Preset, Is.SameAs(target));
                Assert.That(ticker.PublicPreset, Is.SameAs(preset));
                Assert.That(ticker.PublicPreset!.ModeTitle, Is.EqualTo(new LocId("secret-title")));
            }

            ticker.SetGamePreset("sandbox");
            Assert.That(ticker.PublicPreset, Is.SameAs(ticker.Preset));

            ticker.RestartRound();
            ticker.SetGamePreset("SecretGreenshift", resetDelay: 1);
            Assert.That(ticker.DelayStart(timing.CurTime + TimeSpan.FromSeconds(15) - ticker.LobbyRoundStartTime!.Value), Is.True);
        });

        await server.WaitRunTicks(1);
        await server.WaitAssertion(() =>
        {
            Assert.That(ticker.RunLevel, Is.EqualTo(GameRunLevel.PreRoundLobby));
            Assert.That(ticker.CurrentPreset?.ID, Is.EqualTo("Greenshift"));
            Assert.That(ticker.PublicPreset?.ID, Is.EqualTo("SecretGreenshift"));

            ticker.StartRound(force: true);
            Assert.That(ticker.RunLevel, Is.EqualTo(GameRunLevel.InRound));
            Assert.That(ticker.CurrentPreset?.ID, Is.EqualTo("Greenshift"));
            ticker.SetGamePreset("sandbox", resetDelay: 1);
            Assert.That(ticker.PublicPreset?.ID, Is.EqualTo("SecretGreenshift"),
                "Selecting the next preset must not reveal the active one.");
            ticker.RestartRound();
        });

        await pair.CleanReturnAsync();
    }

}
