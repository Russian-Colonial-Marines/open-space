using System.Linq;
using Content.Arcane.Common.CCVar;
using Content.Goobstation.Server.StationEvents.Components;
using Content.Goobstation.Shared.StationEvents;
using Content.Server._Arcane.GameTicking;
using Content.Server.Administration.Logs;
using Content.Server.GameTicking;
using Content.Server.GameTicking.Rules.Components;
using Content.Server.StationEvents;
using Content.Shared.Antag;
using Content.Shared.Antag.Components;
using Content.Shared.Antag.Selectors;
using Content.Shared.Database;
using Content.Shared.GameTicking;
using Content.Shared.GameTicking.Components;
using Content.Shared.GameTicking.Rules;
using Content.Shared.Ghost.Components;
using Content.Shared.Humanoid;
using Content.Shared.Mobs.Systems;
using Content.Shared.Random.Helpers;
using Robust.Server.Player;
using Robust.Shared.Configuration;
using Robust.Shared.Map;
using Robust.Shared.Random;

namespace Content.Arcane.Server.GameRules.SecretPlus;

/// <summary>
/// Uses the Secret+ chaos budget to pick round-start antagonists and schedule mid-round station events.
/// </summary>
public sealed partial class SecretPlusSystem : GameRuleSystem<SecretPlusComponent>
{
    private const int RoundstartPickAttempts = 50;

    [Dependency] private AntagSelectionSystem _antags = default!;
    [Dependency] private SharedMapSystem _maps = default!;
    [Dependency] private EventManagerSystem _events = default!;
    [Dependency] private IAdminLogManager _adminLogs = default!;
    [Dependency] private IConfigurationManager _cfg = default!;
    [Dependency] private MobStateSystem _mobState = default!;
    [Dependency] private IPlayerManager _players = default!;
    [Dependency] private ServerGameTicker _ticker = default!;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<PlayerSpawnCompleteEvent>(OnPlayerSpawnComplete);
        SubscribeLocalEvent<GameRunLevelChangedEvent>(OnRunLevelChanged);
        SubscribeLocalEvent<SecretPlusRulePopulationComponent, GameRuleStartedEvent>(OnSelectedRuleStarted);
        SubscribeLocalEvent<SecretPlusRulePopulationComponent, GameRuleEndedEvent>(OnSelectedRuleEnded);
    }

    protected override void Added(Entity<SecretPlusComponent, GameRuleComponent> ent, ref GameRuleAddedEvent args)
    {
        base.Added(ent, ref args);
        var scheduler = ent.Comp1;
        scheduler.SecurityBudgetApplied = GameTicker.RunLevel == GameRunLevel.InRound;
        var players = ConnectedPlayerCount();
        scheduler.ChaosScore = -RobustRandom.NextFloat(scheduler.MinStartingChaos * players, scheduler.MaxStartingChaos * players) *
            _cfg.GetCVar(ArcaneCVars.SecretPlusRoundstartChaosMultiplier);

        var variation = MathF.Pow(RobustRandom.NextFloat(), scheduler.ChaosChangeVariationExponent);
        scheduler.ChaosChangeVariation = MathHelper.Lerp(1f, RobustRandom.Prob(0.5f)
            ? scheduler.ChaosChangeVariationMin
            : scheduler.ChaosChangeVariationMax, variation);

        if (scheduler.ChaosScore >= 0 || !ProtoMan.Resolve(scheduler.ChaosProfile, out var profile))
            return;

        var eligiblePlayers = GameTicker.RunLevel == GameRunLevel.PreRoundLobby
            ? _ticker.GetSecretPlusEffectiveReadyPlayerCount()
            : _ticker.GetSecretPlusAdmittedPlayerCount();
        SelectRoundstartAntags(scheduler, profile, players, eligiblePlayers);
    }

    protected override void Started(Entity<SecretPlusComponent, GameRuleComponent> ent, ref GameRuleStartedEvent args)
    {
        base.Started(ent, ref args);
        foreach (var child in ent.Comp1.PreparedRules)
            GameTicker.StartGameRule(child);

        ent.Comp1.PreparedRules.Clear();
    }

    protected override void Ended(Entity<SecretPlusComponent> ent, ref GameRuleEndedEvent args)
    {
        base.Ended(ent, ref args);
        foreach (var child in ent.Comp.PreparedRules)
            GameTicker.EndGameRule(child);

        ent.Comp.PreparedRules.Clear();
    }

    private void OnPlayerSpawnComplete(PlayerSpawnCompleteEvent ev)
    {
        if (ev.JobId is not { } job)
            return;

        foreach (var rule in GameTicker.GetAddedGameRules<SecretPlusComponent>())
        {
            var scheduler = rule.Comp;
            if (ev.LateJoin != scheduler.SecurityBudgetApplied || !scheduler.SecurityBudgetJobs.Contains(job) ||
                !scheduler.CreditedSecurityOfficers.Add(ev.Player.UserId))
                continue;

            if (ev.LateJoin)
                scheduler.ChaosScore -= scheduler.ChaosPerSecurityOfficer;
        }
    }

    private void OnRunLevelChanged(GameRunLevelChangedEvent ev)
    {
        if (ev.New != GameRunLevel.InRound)
            return;

        foreach (var rule in GameTicker.GetAddedGameRules<SecretPlusComponent>())
        {
            var scheduler = rule.Comp;
            if (scheduler.SecurityBudgetApplied)
                continue;

            scheduler.ChaosScore = -scheduler.CreditedSecurityOfficers.Count * scheduler.ChaosPerSecurityOfficer;
            scheduler.SecurityBudgetApplied = true;
        }
    }

    protected override void ActiveTick(EntityUid uid, SecretPlusComponent scheduler, GameRuleComponent rule, float frameTime)
    {
        if (GameTicker.RunLevel != GameRunLevel.InRound || !float.IsFinite(_events.EventSpeedup) || _events.EventSpeedup <= 0f)
            return;

        var (living, dead) = CountActivePlayers();
        var elapsed = GameTicker.RoundDuration();
        var speed = _events.EventSpeedup;

        scheduler.ChaosScore += (living * scheduler.LivingChaosChange + dead * scheduler.DeadChaosChange) *
            frameTime * speed * scheduler.ChaosChangeVariation;

        if (!_events.EventsEnabled || Timing.CurTime < scheduler.TimeNextEvent)
            return;

        if (scheduler.TimeNextEvent == TimeSpan.Zero)
        {
            var delay = Math.Max(0f, _cfg.GetCVar(ArcaneCVars.SecretPlusFirstEventDelay));
            scheduler.TimeNextEvent = Timing.CurTime + TimeSpan.FromSeconds(delay / speed);
            return;
        }

        var interval = RobustRandom.NextDouble(scheduler.EventIntervalMin.TotalSeconds, scheduler.EventIntervalMax.TotalSeconds);
        scheduler.TimeNextEvent = Timing.CurTime + TimeSpan.FromSeconds(interval / speed);

        if (!ProtoMan.Resolve(scheduler.ChaosProfile, out var profile) ||
            !TryComp<SelectedGameRulesComponent>(uid, out var selectedRules))
            return;

        var admittedPlayers = _ticker.GetSecretPlusAdmittedPlayerCount();
        if (!_events.TryBuildLimitedEvents(selectedRules.ScheduledGameRules, out var available, elapsed, admittedPlayers))
            return;

        var weights = new Dictionary<EntProtoId, float>();
        var players = ConnectedPlayerCount();

        foreach (var (proto, stationEvent) in available)
        {
            EntProtoId id = proto.ID;
            if (!MeetsRulePopulation(id, proto, admittedPlayers))
                continue;

            var chaos = RuleChaosScore(profile, proto, players);
            if (chaos is not { } cost)
                continue;

            var weight = EventWeight(scheduler, cost, stationEvent.Weight);
            if (weight > 0f && float.IsFinite(weight))
                weights.Add(id, weight);
        }

        if (weights.Count == 0)
            return;

        var chosen = RobustRandom.Pick(weights);
        if (!ProtoMan.Resolve(chosen, out var chosenProto) ||
            !available.TryGetValue(chosenProto, out var chosenEvent) ||
            !chosenProto.TryComp<GameRuleComponent>(out var chosenRule, EntityManager.ComponentFactory) ||
            RuleChaosScore(profile, chosenProto, players) is not { } spent ||
            GameTicker.AddGameRule(chosen) is not { } added)
            return;

        added.Comp.CancelPresetOnTooFewPlayers = false;
        var requirement = EnsureComp<SecretPlusRulePopulationComponent>(added);
        requirement.MinimumPlayers = Math.Max(chosenRule.MinPlayers, chosenEvent.MinimumPlayers);
        requirement.Scheduler = uid;
        requirement.ChaosCost = spent;
    }

    private void OnSelectedRuleStarted(Entity<SecretPlusRulePopulationComponent> ent, ref GameRuleStartedEvent args)
    {
        ent.Comp.PendingRoundstart = false;
        if (!TryComp<SecretPlusComponent>(ent.Comp.Scheduler, out var scheduler))
            return;

        scheduler.ChaosScore += ent.Comp.ChaosCost;
        _adminLogs.Add(LogType.SecretPlusObsolete,
            $"Secret+ midround rule: {args.RuleId}, cost {ent.Comp.ChaosCost}, balance {scheduler.ChaosScore}.");
    }

    private void OnSelectedRuleEnded(Entity<SecretPlusRulePopulationComponent> ent, ref GameRuleEndedEvent args)
    {
        if (!ent.Comp.PendingRoundstart)
            return;

        // A discarded preload must not leave an unused outpost or an antag rule in the round summary.
        if (TryComp<LoadMapRuleComponent>(ent, out var loadMap) && _maps.TryGetMap(loadMap.LoadedMap, out var mapUid))
            QueueDel(mapUid.Value);
        QueueDel(ent.Owner);
    }

    private bool MeetsRulePopulation(EntProtoId id, EntityPrototype prototype, int players)
    {
        return !GameTicker.IsIgnored(id) &&
            prototype.TryComp<GameRuleComponent>(out var rule, EntityManager.ComponentFactory) &&
            players >= rule.MinPlayers;
    }

    private void SelectRoundstartAntags(SecretPlusComponent scheduler, SecretPlusChaosPrototype profile, int players, int eligiblePlayers)
    {
        var primary = ProtoMan.Index(scheduler.PrimaryAntagsWeightTable).Weights;
        var additional = ProtoMan.Index(scheduler.RoundStartAntagsWeightTable).Weights.ToDictionary();
        var originalChaos = scheduler.ChaosScore;

        for (var attempt = 0; attempt < RoundstartPickAttempts && scheduler.ChaosScore < 0; attempt++)
        {
            var pool = attempt == 0 ? primary : additional;
            if (pool.Count == 0)
                continue;

            EntProtoId id = RobustRandom.Pick(pool);
            if (!ProtoMan.Resolve(id, out var proto) || !MeetsRulePopulation(id, proto, eligiblePlayers))
                continue;

            var cost = RuleChaosScore(profile, proto, players);
            if (cost is not > 0f)
                continue;

            var odds = -scheduler.ChaosScore / cost.Value;
            if (attempt == 0)
                odds *= scheduler.PrimaryAntagChaosBias;

            if (!RobustRandom.Prob(Math.Clamp(odds, 0f, 1f)))
                continue;

            var effectivePlayers = (int) MathF.Round(players * scheduler.ChaosScore / originalChaos);
            var fixedSlots = BuildAntagSlots(proto, effectivePlayers);
            var spent = RuleChaosScore(profile, proto, effectivePlayers, fixedSlots);
            if (spent is not > 0f || GameTicker.AddGameRule(id) is not { } added)
                continue;

            added.Comp.CancelPresetOnTooFewPlayers = false;
            if (fixedSlots != null && TryComp<AntagSelectionComponent>(added, out var selection))
                selection.Antags = fixedSlots;

            var requirement = EnsureComp<SecretPlusRulePopulationComponent>(added);
            requirement.PendingRoundstart = true;
            requirement.MinimumPlayers = added.Comp.MinPlayers;
            requirement.UseEffectiveReadiness = GameTicker.RunLevel == GameRunLevel.PreRoundLobby;
            scheduler.PreparedRules.Add(added);

            scheduler.ChaosScore += spent.Value;
            _adminLogs.Add(LogType.SecretPlusObsolete, $"Secret+ roundstart rule: {id}, cost {spent}, balance {scheduler.ChaosScore}.");

            additional.Remove(id.Id);
            if (ProtoMan.TryIndex(id.Id, out IncompatibleGameModesPrototype? incompatible))
            {
                foreach (var other in incompatible.Modes)
                    additional.Remove(other);
            }

            if (additional.Count == 0)
                break;
        }
    }

    private FixedAntagCount[]? BuildAntagSlots(EntityPrototype prototype, int players)
    {
        if (!prototype.TryComp<AntagSelectionComponent>(out var selection, EntityManager.ComponentFactory))
            return null;

        var running = 0;
        var slots = new List<FixedAntagCount>(selection.Antags.Length);
        foreach (var selector in selection.Antags)
        {
            var count = _antags.GetTargetAntagCount(selector, players, ref running);
            if (count > 0)
                slots.Add(new FixedAntagCount { Proto = selector.Proto, PlayerRatio = selector.PlayerRatio, Count = count });
        }

        return slots.ToArray();
    }

    private float? RuleChaosScore(SecretPlusChaosPrototype profile, EntityPrototype prototype, int players, FixedAntagCount[]? slots = null)
    {
        EntProtoId id = prototype.ID;
        if (profile.AntagScores.TryGetValue(id, out var roleScores) && (slots ?? BuildAntagSlots(prototype, players)) is { } counts)
        {
            var score = 0f;
            foreach (var slot in counts)
            {
                if (roleScores.TryGetValue(slot.Proto, out var perAntag))
                    score += perAntag * slot.Count;
            }

            return score;
        }

        return profile.RuleScores.TryGetValue(id, out var cost) ? cost : null;
    }

    private int ConnectedPlayerCount()
    {
        return Math.Max(0, _players.Sessions.Count(session => !_antags.IsDisconnected(session)) + _events.PlayerCountBias);
    }

    private (int Living, int Dead) CountActivePlayers()
    {
        var living = 0;
        var dead = 0;

        foreach (var player in _players.Sessions)
        {
            if (player.AttachedEntity is not { } entity)
                continue;

            if (TryComp<GhostComponent>(entity, out var ghost))
            {
                if (ghost.CanReturnToBody)
                    dead++;
            }
            else if (HasComp<HumanoidProfileComponent>(entity))
            {
                if (_mobState.IsDead(entity))
                    dead++;
                else
                    living++;
            }
        }

        return (Math.Max(0, living + _events.PlayerCountBias), dead);
    }

    private static float EventWeight(SecretPlusComponent scheduler, float cost, float weight)
    {
        var score = MathF.CopySign(MathF.Pow(MathF.Abs(cost), scheduler.ChaosExponent), cost) + scheduler.ChaosOffset;
        score += score < 0f ? -scheduler.ChaosThreshold : scheduler.ChaosThreshold;

        // Preserve the near-zero weighting without dividing by zero on a quiet round.
        var budget = -scheduler.ChaosScore;
        if (MathF.Abs(budget) < 0.001f)
            budget = MathF.CopySign(0.001f, budget);

        var ratio = score / budget;
        if (ratio < 0f)
            ratio = MathF.Abs(score * budget / (scheduler.ChaosThreshold * scheduler.ChaosThreshold));

        var delta = MathF.Abs(MathF.Log(ratio, scheduler.ChaosMatching));
        return weight / (delta + 1f);
    }
}
