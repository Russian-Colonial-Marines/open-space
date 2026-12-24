#nullable enable
using System.Collections.Generic;
using System.Linq;
using Content.Arcane.Client.EnvironmentThemes;
using Content.Client.IconSmoothing;
using Content.Client.IconSmoothing.Smoothings;
using Content.Client.RCD;
using Content.Client.Sprites;
using Content.Client.Wires.Visualizers;
using Content.Shared.Doors.Components;
using Robust.Client.GameObjects;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Maths;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests._Arcane.EnvironmentThemes;

public sealed partial class EnvironmentThemeTest
{
    [TestPrototypes]
    private const string SparseThemePrototypes = """
- type: environmentTheme
  id: EnvironmentThemeSparseTest
  name: environment-theme-new-arcane
  defaultAirlockTheme: AirlockThemeSparseTest
  rules:
  - sourceRsi: Structures/Walls/solid.rsi
    targetRsi: Structures/Walls/solid.rsi

- type: airlockTheme
  id: AirlockThemeSparseTest
  name: airlock-theme-new-arcane
  airlockRules:
  - sourceBodyRsi: _Arcane/Structures/Doors/Airlocks/double_glass_airlock.rsi
    targetBodyRsi: _Arcane/Structures/Doors/Airlocks/double_glass_airlock.rsi
    targetEffectsRsi: _Arcane/Structures/Doors/Airlocks/double_glass_airlock.rsi
""";

    [TestCase("AirlockAssembly")]
    [TestCase("AirlockAssemblyEngineering")]
    [TestCase("DoubleGlassAirlockAssembly")]
    [TestCase("TripleGlassAirlockAssembly")]
    [TestCase("Girder")]
    [TestCase("ReinforcedGirder")]
    [TestCase("GrilleDiagonal")]
    [TestCase("WallReinforcedChitin")]
    public async Task NullspacePreviewsAndConstructionStagesAreThemedDuringStartup(string prototype)
    {
        await Client.WaitAssertion(() =>
        {
            var definition = CProtoMan.Index<EntityPrototype>(prototype);
            var native = PrototypeSpriteHelpers.GetBaseRsiPath(CProtoMan, definition)!.Value;
            var preview = new ShouldUseEntityPreviewIconEvent(prototype);
            CEntMan.EventBus.RaiseEvent(EventSource.Local, ref preview);
            Assert.That(preview.UseEntityPreview, Is.True, "RCD must select a live preview before the first instance is spawned.");
            var target = AirlockRule(native)?.TargetBodyRsi ?? EnvironmentRule(native)?.TargetRsi;
            Assert.That(target, Is.Not.Null, prototype);
            _themes.ApplyTheme(OldEnvironment.Id);
            var uid = CSpawn(prototype);
            Assert.That(CComp<SpriteComponent>(uid).BaseRSI, Is.SameAs(Rsi(target!.Value)), "Must be themed before Spawn returns.");
            AssertValidLayers(uid);
            _themes.ApplyTheme(NativeEnvironment.Id);
            Assert.That(NativePath(CComp<SpriteComponent>(uid)), Is.EqualTo(native));
            AssertValidLayers(uid);
        });
    }

    [Test]
    public async Task WorldStartupAppliesFirst32ImmediatelyThenBoundsQueueAndCancelsStaleSelections()
    {
        await Pair.CreateTestMap();
        await Pair.SyncTicks();
        await Client.WaitAssertion(() =>
        {
            var native = CSpawn("Girder");
            var path = NativePath(CComp<SpriteComponent>(native));
            var target = Rsi(EnvironmentRule(path)!.TargetRsi);
            _themes.ApplyTheme(OldEnvironment.Id);
            _themes.FrameUpdate(0f);
            var spawned = new List<EntityUid>();
            for (var i = 0; i < 200; i++)
                spawned.Add(CSpawnAtPosition("Girder", new EntityCoordinates(TestMap!.CGridUid, 0.5f, 0.5f)));
            Assert.That(spawned.Count(uid => CComp<SpriteComponent>(uid).BaseRSI == target), Is.EqualTo(32));
            var nullspace = CSpawn("Girder");
            Assert.That(CComp<SpriteComponent>(nullspace).BaseRSI, Is.SameAs(target), "Nullspace previews bypass the world startup cap.");
            _themes.FrameUpdate(0f);
            Assert.That(spawned.Count(uid => CComp<SpriteComponent>(uid).BaseRSI == target), Is.LessThanOrEqualTo(32 + 128));

            _themes.ApplyTheme(NativeEnvironment.Id);
            _themes.ApplyTheme(OldEnvironment.Id);
            for (var i = 0; i < 50; i++)
                _themes.FrameUpdate(0f);
            Assert.That(spawned.All(uid => CComp<SpriteComponent>(uid).BaseRSI == target), Is.True);
            _themes.ApplyTheme(NativeEnvironment.Id);
            for (var i = 0; i < 50; i++)
                _themes.FrameUpdate(0f);
            Assert.That(spawned.All(uid => NativePath(CComp<SpriteComponent>(uid)) == path), Is.True);
        });
    }

    [Test]
    public async Task NonDefaultTransitionsRestoreOmittedSmoothingAndClosedPanelOverrides()
    {
        await Client.WaitAssertion(() =>
        {
            var wall = CSpawn("WallSolid");
            var door = CSpawn("DoubleGlassAirlock");
            var nativeWall = CComp<SpriteComponent>(wall).BaseRSI;
            var nativeDoor = CComp<SpriteComponent>(door).BaseRSI;
            var count = CComp<SpriteComponent>(wall).AllLayers.Count();
            _themes.ApplyTheme(OldEnvironment.Id);
            Assert.That(Layer(door, WiresVisualLayers.MaintenancePanel).State.Name, Is.EqualTo("panel_closed"));
            _themes.ApplyTheme("EnvironmentThemeSparseTest");
            Assert.That(CComp<SpriteComponent>(wall).BaseRSI, Is.SameAs(nativeWall));
            Assert.That(CComp<IconSmoothComponent>(wall).States.Single().GetType(), Is.EqualTo(typeof(CardinalCornerSpriteSmoothing)));
            Assert.That(CComp<SpriteComponent>(wall).AllLayers.Count(), Is.EqualTo(count));
            Assert.That(CComp<SpriteComponent>(door).BaseRSI, Is.SameAs(nativeDoor));
            Assert.That(Layer(door, WiresVisualLayers.MaintenancePanel).State.Name, Is.EqualTo("panel_open"));
            AssertValidLayers(wall);
            AssertValidLayers(door);
            for (var i = 0; i < 10; i++)
            {
                _themes.ApplyTheme(OldEnvironment.Id);
                _themes.ApplyTheme("EnvironmentThemeSparseTest");
            }
            Assert.That(CComp<SpriteComponent>(wall).AllLayers.Count(), Is.EqualTo(count));
        });
    }
}
