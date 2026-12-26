#nullable enable
using System.Linq;
using Content.Arcane.Client.EnvironmentThemes;
using Content.Client.Construction;
using Content.IntegrationTests.Fixtures;
using Content.IntegrationTests.Tests.Interaction;
using Content.Shared.Construction.Prototypes;
using Robust.Client.GameObjects;
using Robust.Client.Graphics;
using Robust.Client.Placement;
using Robust.Client.ResourceManagement;
using Robust.Shared.Enums;
using Robust.Shared.GameObjects;
using Robust.Shared.Maths;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests._Arcane.EnvironmentThemes;

public sealed class EnvironmentThemeConstructionTest : InteractionTest
{
    [SidedDependency(Side.Client)] private EnvironmentThemeSystem _themes = default!;
    [SidedDependency(Side.Client)] private IResourceCache _resources = default!;

    private static readonly ProtoId<ConstructionPrototype> ReinforcedRecipe = "ReinforcedWall";
    private static readonly EntProtoId ReinforcedWall = "WallReinforced";
    private static readonly EntProtoId AirlockAssembly = "AirlockAssembly";
    private static readonly EntProtoId SolidWall = "WallSolid";

    [Test]
    public async Task ReinforcedConstructionIconsAndTexturesUseRgeneric()
    {
        await Client.WaitAssertion(() =>
        {
            _themes.ApplyTheme("OldArcane");
            foreach (var prototype in new[] { ReinforcedWall.Id, "WallReinforcedRust", "WallReinforcedChitin" })
            {
                var icon = new ResolvePrototypeIconEvent(CProtoMan.Index<EntityPrototype>(prototype));
                CEntMan.EventBus.RaiseEvent(EventSource.Local, ref icon);
                Assert.That(icon.Icon, Is.Not.Null, prototype);
                Assert.That(icon.Icon!.RsiState, Is.EqualTo("rgeneric"), prototype);
                var expected = _resources.GetResource<RSIResource>(SpriteSystem.TextureRoot / icon.Icon.RsiPath).RSI[icon.Icon.RsiState];
                var textures = new ResolvePrototypeTexturesEvent(icon.Prototype);
                CEntMan.EventBus.RaiseEvent(EventSource.Local, ref textures);
                Assert.That(textures.Textures, Has.Count.EqualTo(1), prototype);
                Assert.That(textures.Textures![0], Is.SameAs(expected), "Directional RSI state must survive the neutral texture hook.");
            }
        });
    }

    [Test]
    public async Task RealConstructionGhostAndActiveCursorRefreshIdempotentlyOnThemeChanges()
    {
        await Client.WaitAssertion(() =>
        {
            var recipe = CProtoMan.Index(ReinforcedRecipe);
            var placement = CEntMan.System<PlacementSystem>();
            placement.BeginPlacing(new PlacementInformation { IsTile = false, PlacementOption = recipe.PlacementMode },
                new ConstructionPlacementHijack(recipe));
            placement.Direction = Direction.East;
            Assert.That(CConSys.TrySpawnGhost(recipe, CEntMan.GetCoordinates(TargetCoords), Direction.South, out var ghost), Is.True);
            Assert.That(ghost, Is.Not.Null);
            var uid = ghost!.Value;
            var sprite = CComp<SpriteComponent>(uid);
            var component = CComp<ConstructionGhostComponent>(uid);
            Assert.That(component.TargetPrototype?.Id, Is.EqualTo("WallReinforced"));
            var count = sprite.AllLayers.Count();
            Assert.That(count, Is.EqualTo(1));

            for (var i = 0; i < 3; i++)
            {
                _themes.ApplyTheme("OldArcane");
                Assert.That(sprite.AllLayers.Single().RsiState.Name, Is.EqualTo("rgeneric"));
                var icon = new ResolvePrototypeIconEvent(CProtoMan.Index(ReinforcedWall));
                CEntMan.EventBus.RaiseEvent(EventSource.Local, ref icon);
                var expected = _resources.GetResource<RSIResource>(SpriteSystem.TextureRoot / icon.Icon!.RsiPath).RSI[icon.Icon.RsiState];
                Assert.That(placement.CurrentPlacementOverlayEntity, Is.Not.Null);
                var cursor = CComp<SpriteComponent>(placement.CurrentPlacementOverlayEntity!.Value);
                Assert.That(cursor.AllLayers.Count(), Is.EqualTo(1));
                Assert.That(cursor.AllLayers.Single().Rsi, Is.SameAs(expected.RSI));
                Assert.That(cursor.AllLayers.Single().RsiState, Is.EqualTo(expected.StateId));
                if (i == 0)
                    AssertReloadRefreshesPreviews(placement, sprite);
                Assert.That(placement.Direction, Is.EqualTo(Direction.East));
                Assert.That(CEntMan.HasComponent<EnvironmentThemeBaselineComponent>(uid), Is.False);
                Assert.That(CConSys.ApplyGhostVisuals((uid, component, sprite)), Is.True);
                Assert.That(sprite.AllLayers.Count(), Is.EqualTo(count));
                _themes.ApplyTheme("NewArcane");
                Assert.That(sprite.AllLayers.Single().RsiState.Name, Is.EqualTo("full"));
                Assert.That(sprite.AllLayers.Count(), Is.EqualTo(count));
            }
        });
    }

    private void AssertReloadRefreshesPreviews(PlacementSystem placement, SpriteComponent ghost)
    {
        var prototype = CProtoMan.Index(ReinforcedWall);
        Assert.That(prototype.TryComp(out IconComponent? icon, CEntMan.ComponentFactory), Is.True);
        var solid = CProtoMan.Index(SolidWall);
        Assert.That(solid.TryComp(out IconComponent? replacement, CEntMan.ComponentFactory), Is.True);
        var expected = new ResolvePrototypeIconEvent(solid);
        CEntMan.EventBus.RaiseEvent(EventSource.Local, ref expected);
        var atlas = _resources.GetResource<RSIResource>(SpriteSystem.TextureRoot / expected.Icon!.RsiPath).RSI;
        var original = icon!.Icon;
        var reload = new PrototypesReloadedEventArgs(
            [typeof(EntityPrototype)],
            new Dictionary<Type, PrototypesReloadedEventArgs.PrototypeChangeSet>
            {
                [typeof(EntityPrototype)] = new(new Dictionary<string, IPrototype> { [prototype.ID] = prototype }),
            });

        // Exercise the reload notification without replacing shared YAML or rebuilding the entire prototype tree.
        try
        {
            icon.Icon = replacement!.Icon;
            CEntMan.EventBus.RaiseEvent(EventSource.Local, reload);
            var refreshed = CComp<SpriteComponent>(placement.CurrentPlacementOverlayEntity!.Value);
            foreach (var preview in new[] { ghost, refreshed })
            {
                var layer = preview.AllLayers.Single();
                Assert.That(layer.Rsi, Is.SameAs(atlas));
                Assert.That(layer.RsiState.Name, Is.EqualTo(expected.Icon.RsiState));
            }
        }
        finally
        {
            icon.Icon = original;
            CEntMan.EventBus.RaiseEvent(EventSource.Local, reload);
        }
        Assert.That(ghost.AllLayers.Single().RsiState.Name, Is.EqualTo("rgeneric"));
        var restored = CComp<SpriteComponent>(placement.CurrentPlacementOverlayEntity!.Value);
        Assert.That(restored.AllLayers.Single().RsiState.Name, Is.EqualTo("rgeneric"));
    }

    [Test]
    public async Task SpriteOnlyConstructionGhostCopiesThemedDummyWithoutCapturingItAsNative()
    {
        await Client.WaitAssertion(() =>
        {
            var target = CProtoMan.Index(AirlockAssembly);
            Assert.That(target.TryComp(out IconComponent? _, CEntMan.ComponentFactory), Is.False);
            var uid = CSpawn("constructionghost");
            var ghost = CComp<ConstructionGhostComponent>(uid);
            var sprite = CComp<SpriteComponent>(uid);
            ghost.TargetPrototype = target.ID;
            _themes.ApplyTheme("OldArcane");
            Assert.That(CConSys.ApplyGhostVisuals((uid, ghost, sprite)), Is.True);
            var ev = new ConstructionGhostVisualsAppliedEvent(uid);
            CEntMan.EventBus.RaiseLocalEvent(uid, ref ev);
            var themed = sprite.BaseRSI;
            Assert.That(themed, Is.Not.Null);
            Assert.That(themed!.Path.ToString(), Does.Contain("EnvironmentThemes/Old/"));
            var count = sprite.AllLayers.Count();
            _themes.ApplyTheme("NewArcane");
            Assert.That(sprite.BaseRSI, Is.Not.SameAs(themed));
            Assert.That(sprite.BaseRSI!.Path.ToString(), Does.Not.Contain("EnvironmentThemes/"));
            Assert.That(CEntMan.HasComponent<EnvironmentThemeBaselineComponent>(uid), Is.False);
            _themes.ApplyTheme("OldArcane");
            Assert.That(sprite.BaseRSI, Is.SameAs(themed));
            Assert.That(sprite.AllLayers.Count(), Is.EqualTo(count));
        });
    }

    [Test]
    public async Task SpriteOnlyConstructionCursorTexturesFollowActiveTheme()
    {
        await Client.WaitAssertion(() =>
        {
            foreach (var prototype in new[] { AirlockAssembly.Id, "Girder" })
            {
                var proto = CProtoMan.Index<EntityPrototype>(prototype);
                Assert.That(proto.TryComp(out IconComponent? _, CEntMan.ComponentFactory), Is.False, prototype);

                _themes.ApplyTheme("OldArcane");
                var oldTextures = new ResolvePrototypeTexturesEvent(proto);
                CEntMan.EventBus.RaiseEvent(EventSource.Local, ref oldTextures);
                Assert.That(oldTextures.Textures, Is.Not.Null.And.Not.Empty, prototype);
                Assert.That(
                    oldTextures.Textures!.OfType<RSI.State>().Any(state => state.RSI.Path.ToString().Contains("EnvironmentThemes/Old/")),
                    Is.True,
                    $"Expected themed cursor texture for sprite-only prototype {prototype}.");

                _themes.ApplyTheme("NewArcane");
                var nativeTextures = new ResolvePrototypeTexturesEvent(proto);
                CEntMan.EventBus.RaiseEvent(EventSource.Local, ref nativeTextures);
                Assert.That(nativeTextures.Textures, Is.Null, prototype);
            }
        });
    }

    protected override async Task TearDown()
    {
        await Client.WaitPost(() =>
        {
            CEntMan.System<PlacementSystem>().Clear();
            CConSys.ClearAllGhosts();
            _themes.ApplyTheme("NewArcane");
        });
        await base.TearDown();
    }
}
