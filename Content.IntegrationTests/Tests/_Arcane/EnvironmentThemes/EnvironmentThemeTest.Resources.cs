#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using Content.Arcane.Client.EnvironmentThemes;
using Content.Arcane.Shared.EnvironmentThemes;
using Content.Client.Construction;
using Content.Client.RCD;
using Content.Client.Sprites;
using Content.Shared.Doors.Components;
using Robust.Client.Animations;
using Robust.Client.GameObjects;
using Robust.Shared.GameObjects;
using Robust.Shared.Prototypes;
using Robust.Shared.Reflection;
using Robust.Shared.Utility;

namespace Content.IntegrationTests.Tests._Arcane.EnvironmentThemes;

public sealed partial class EnvironmentThemeTest
{
    [Test]
    public async Task PrototypeAndResourceIntegrity()
    {
        await Client.WaitAssertion(() =>
        {
            Assert.That(CProtoMan.EnumeratePrototypes<EnvironmentThemePrototype>().Count(theme => theme.IsDefault), Is.EqualTo(1));
            var sources = new HashSet<ResPath>();
            foreach (var theme in CProtoMan.EnumeratePrototypes<EnvironmentThemePrototype>())
            {
                Assert.That(CProtoMan.TryIndex(theme.DefaultAirlockTheme, out _), Is.True);
                foreach (var group in theme.Rules.GroupBy(rule => rule.SourceRsi))
                    AssertRuleFilters(group.Select(rule => rule.Prototypes));
                foreach (var rule in theme.Rules)
                {
                    sources.Add(rule.SourceRsi);
                    Rsi(rule.SourceRsi);
                    var target = Rsi(rule.TargetRsi);
                    if (rule.IconState is { } icon)
                        Assert.That(target.TryGetState(icon, out _), Is.True, $"{rule.TargetRsi}: {icon}");
                    if (rule.Smoothing is { } smoothing)
                    {
                        for (var i = 0; i < 8; i++)
                            Assert.That(target.TryGetState(smoothing.Base + i, out _), Is.True, rule.TargetRsi.ToString());
                    }
                    if (rule.SecretDoor is not { } secret)
                        continue;
                    var wall = Rsi(secret.WallRsi);
                    Assert.That(secret.Mask, Has.Count.EqualTo(19));
                    for (var i = 0; i < 8; i++)
                        Assert.That(wall.TryGetState(secret.Base + i, out _), Is.True, secret.WallRsi.ToString());
                }
            }

            foreach (var theme in CProtoMan.EnumeratePrototypes<AirlockThemePrototype>())
            {
                foreach (var group in theme.AirlockRules.GroupBy(rule => rule.SourceBodyRsi))
                    AssertRuleFilters(group.Select(rule => rule.Prototypes));
                foreach (var rule in theme.AirlockRules)
                {
                    sources.Add(rule.SourceBodyRsi);
                    Rsi(rule.SourceBodyRsi);
                    Rsi(rule.TargetBodyRsi);
                    var effects = Rsi(rule.TargetEffectsRsi);
                    if (rule.ClosedPanelSpriteState is { } closed)
                        Assert.That(effects.TryGetState(closed, out _), Is.True, rule.TargetEffectsRsi.ToString());
                }
            }

            var entities = new List<(EntityPrototype Prototype, EntityUid Uid, ResPath Native, int Layers)>();
            foreach (var prototype in CProtoMan.EnumeratePrototypes<EntityPrototype>())
            {
                if (prototype.Abstract || !prototype.TryComp(out SpriteComponent? _, CEntMan.ComponentFactory)
                    || PrototypeSpriteHelpers.GetBaseRsiPath(CProtoMan, prototype) is not { } source || !sources.Contains(source))
                    continue;

                var uid = CSpawn(prototype.ID);
                var sprite = CComp<SpriteComponent>(uid);
                entities.Add((prototype, uid, NativePath(sprite), sprite.AllLayers.Count()));
                AssertValidLayers(uid);
            }
            Assert.That(entities, Has.Count.GreaterThan(200), "The test must exercise the effective entity prototypes, not just theme YAML.");

            // Nullspace previews update synchronously. Switch the whole set once in each direction.
            _themes.ApplyTheme(OldEnvironment.Id);
            foreach (var (prototype, uid, _, _) in entities)
            {
                AssertValidLayers(uid);
                AssertConfiguredEffectStates(uid);

                if (prototype.TryComp(out IconComponent? icon, CEntMan.ComponentFactory))
                {
                    var ev = new ResolvePrototypeIconEvent(prototype);
                    CEntMan.EventBus.RaiseEvent(EventSource.Local, ref ev);
                    var rule = EnvironmentRule(icon.Icon.RsiPath);
                    var airlock = AirlockRule(icon.Icon.RsiPath);
                    if (rule != null || airlock != null)
                    {
                        Assert.That(ev.Icon, Is.Not.Null, prototype.ID);
                        Assert.That(Rsi(ev.Icon!.RsiPath).TryGetState(ev.Icon.RsiState, out _), Is.True, prototype.ID);
                    }
                }

                var preview = new ShouldUseEntityPreviewIconEvent(prototype.ID);
                CEntMan.EventBus.RaiseEvent(EventSource.Local, ref preview);
                Assert.That(preview.UseEntityPreview, Is.True, prototype.ID);
            }

            _themes.ApplyTheme(NativeEnvironment.Id);
            foreach (var (prototype, uid, native, count) in entities)
            {
                var sprite = CComp<SpriteComponent>(uid);
                Assert.That(NativePath(sprite), Is.EqualTo(native), prototype.ID);
                Assert.That(sprite.AllLayers.Count(), Is.EqualTo(count), prototype.ID);
                AssertValidLayers(uid);
                CEntMan.DeleteEntity(uid);
            }
        });
    }

    private void AssertConfiguredEffectStates(EntityUid uid)
    {
        var sprite = CComp<SpriteComponent>(uid);
        void Check(object key, string? state)
        {
            if (string.IsNullOrEmpty(state))
                return;
            var index = -1;
            var found = key switch
            {
                Enum enumKey => _sprite.LayerMapTryGet((uid, sprite), enumKey, out index, false),
                string stringKey => _sprite.LayerMapTryGet((uid, sprite), stringKey, out index, false),
                _ => throw new NotSupportedException(key.GetType().FullName),
            };
            if (!found || !_sprite.TryGetLayer((uid, sprite), index, out var layer, false))
                return;
            var rsi = layer.RSI ?? sprite.BaseRSI;
            var path = EnvironmentThemeSystem.NormalizeRsiPath(rsi)?.ToString();
            if (path?.StartsWith("_Arcane/EnvironmentThemes/Old/Doors/Airlocks/Effects/", StringComparison.Ordinal) == true)
                Assert.That(rsi!.TryGetState(state, out _), Is.True, $"{uid}: {path}, layer {key}, state {state}");
        }

        // Check states selected by configuration, including appearance combinations not active at spawn.
        if (CEntMan.TryGetComponent<DoorComponent>(uid, out var door))
        {
            foreach (var (key, state) in door.OpenSpriteStates.Concat(door.ClosedSpriteStates))
                Check(key, state);
            foreach (var candidate in new[] { door.OpeningAnimation, door.ClosingAnimation, door.DenyingAnimation, door.EmaggingAnimation })
            {
                if (candidate is not Animation animation)
                    continue;
                foreach (var track in animation.AnimationTracks.OfType<AnimationTrackSpriteFlick>())
                {
                    if (track.LayerKey == null)
                        continue;
                    foreach (var frame in track.KeyFrames)
                        Check(track.LayerKey, frame.State.ToString());
                }
            }
        }
        if (!CEntMan.TryGetComponent<GenericVisualizerComponent>(uid, out var visualizer))
            return;
        var reflection = Client.ResolveDependency<IReflectionManager>();
        foreach (var layerMap in visualizer.Visuals.Values)
        foreach (var (rawKey, values) in layerMap)
        foreach (var data in values.Values)
        {
            object key = reflection.TryParseEnumReference(rawKey, out var parsed) ? parsed : rawKey;
            Check(key, data.State);
        }
    }

    private void AssertRuleFilters(IEnumerable<HashSet<EntProtoId>> filters)
    {
        var seen = new HashSet<EntProtoId>();
        var defaults = 0;
        foreach (var filter in filters)
        {
            if (filter.Count == 0)
                defaults++;
            foreach (var prototype in filter)
            {
                Assert.That(CProtoMan.HasIndex(prototype), Is.True, prototype.Id);
                Assert.That(seen.Add(prototype), Is.True, $"Ambiguous theme rule for {prototype}");
            }
        }
        Assert.That(defaults, Is.LessThanOrEqualTo(1), "At most one fallback rule may own a source atlas.");
    }

    [TestCase("NewArcane", "OldArcaneAirlocks", "NewArcane", "NewArcaneAirlocks")]
    [TestCase("OldArcane", "OldArcaneAirlocks", "OldArcane", "OldArcaneAirlocks")]
    [TestCase("OldArcane", "missing-airlock", "OldArcane", "OldArcaneAirlocks")]
    [TestCase("missing-environment", "OldArcaneAirlocks", "NewArcane", "NewArcaneAirlocks")]
    [TestCase(null, null, "NewArcane", "NewArcaneAirlocks")]
    public async Task ResolverEnforcesEnvironmentPolicy(string? environment, string? airlock, string expectedEnvironment, string expectedAirlock)
    {
        await Client.WaitAssertion(() =>
        {
            var pair = EnvironmentThemeResolver.ResolveEffectivePair(CProtoMan, environment, airlock);
            Assert.That(pair.Environment.Id, Is.EqualTo(expectedEnvironment));
            Assert.That(pair.Airlock.Id, Is.EqualTo(expectedAirlock));
        });
    }
}
