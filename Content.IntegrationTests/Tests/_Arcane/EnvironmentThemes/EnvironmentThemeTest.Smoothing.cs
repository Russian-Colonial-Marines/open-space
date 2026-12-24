#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using Content.Arcane.Client.EnvironmentThemes;
using Content.Client.IconSmoothing;
using Content.Client.IconSmoothing.Smoothings;
using Content.Shared.Doors.Components;
using Content.Shared.Maps;
using Content.Trauma.Shared.Heretic.Components.PathSpecific.Rust;
using Robust.Client.GameObjects;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Maths;
using Robust.Shared.Prototypes;
using Robust.Shared.Utility;

namespace Content.IntegrationTests.Tests._Arcane.EnvironmentThemes;

public sealed partial class EnvironmentThemeTest
{
    [Test]
    public async Task SmoothingReplacementClonesMasksAndPreservesForeignOverlayLayers()
    {
        await Client.WaitAssertion(() =>
        {
            var uid = CSpawn("WallSolid");
            var sprite = CComp<SpriteComponent>(uid);
            var smooth = CComp<IconSmoothComponent>(uid);
            var native = (CardinalCornerSpriteSmoothing) smooth.States.Single();
            var id = "WallSolid";
            Assert.That(CProtoMan.Index<EntityPrototype>(id).TryComp(out IconSmoothComponent? prototype, CEntMan.ComponentFactory), Is.True);
            var prototypeStates = IconSmoothSystem.CloneSmoothingStates(prototype!.States);
            var nativeMask = new HashSet<string>(native.Mask);
            var nativeAltMask = new HashSet<string>(native.AltMask);
            var expectedMask = new HashSet<string>(native.Mask);
            expectedMask.UnionWith(native.AltMask);
            var nativeCornerRsi = Layer(uid, "cornerSouthEast").RSI;
            var count = sprite.AllLayers.Count();

            CEntMan.EnsureComponent<RustOverlayComponent>(uid);
            var rust = Layer(uid, RustOverlayKey.Key);
            var rustRsi = rust.RSI;
            _themes.ApplyTheme(OldEnvironment.Id);
            var old = smooth.States.Single();
            Assert.That(old.GetType(), Is.EqualTo(typeof(CornerSpriteSmoothing)));
            Assert.That(old.Mask, Is.EquivalentTo(expectedMask));
            Assert.That(old.Mask, Is.Not.SameAs(native.Mask));
            Assert.That(Layer(uid, RustOverlayKey.Key), Is.SameAs(rust), "Reusing corners must not reinitialize foreign overlays.");
            Assert.That(rust.RSI, Is.SameAs(rustRsi));
            Assert.That(sprite.AllLayers.Count(), Is.EqualTo(count + 1));

            CEntMan.RemoveComponent<RustOverlayComponent>(uid);
            _themes.ApplyTheme(NativeEnvironment.Id);
            Assert.That(sprite.AllLayers.Count(), Is.EqualTo(count));
            Assert.That(smooth.States.Single(), Is.TypeOf<CardinalCornerSpriteSmoothing>());
            Assert.That(((CardinalCornerSpriteSmoothing) smooth.States.Single()).RsiPath, Is.EqualTo(native.RsiPath));
            Assert.That(Layer(uid, "cornerSouthEast").RSI, Is.SameAs(nativeCornerRsi));
            Assert.That(native.Mask, Is.EquivalentTo(nativeMask));
            Assert.That(native.AltMask, Is.EquivalentTo(nativeAltMask));
            Assert.That(prototype.States.Single().Base, Is.EqualTo(prototypeStates.Single().Base));
            Assert.That(prototype.States.Single().Mask, Is.EquivalentTo(prototypeStates.Single().Mask));
            Assert.That(((CardinalCornerSpriteSmoothing) prototype.States.Single()).AltMask,
                Is.EquivalentTo(((CardinalCornerSpriteSmoothing) prototypeStates.Single()).AltMask));
            AssertValidLayers(uid);

            _themes.ApplyTheme(OldEnvironment.Id);
            CEntMan.EnsureComponent<RustOverlayComponent>(uid);
            rust = Layer(uid, RustOverlayKey.Key);
            _themes.ApplyTheme(NativeEnvironment.Id);
            Assert.That(Layer(uid, RustOverlayKey.Key), Is.SameAs(rust));
            CEntMan.RemoveComponent<RustOverlayComponent>(uid);
            Assert.That(sprite.AllLayers.Count(), Is.EqualTo(count));
        });
    }

    [Test]
    public async Task LegacyCornersJoinWindowsFromTheNativeAlternateMask()
    {
        await Pair.CreateTestMap();
        await Pair.SyncTicks();
        EntityUid wall = default;
        await Server.WaitPost(() =>
        {
            var map = Server.System<SharedMapSystem>();
            var tiles = Server.ResolveDependency<ITileDefinitionManager>();
            var tileId = "Plating";
            var plating = new Tile(tiles[tileId].TileId);
            foreach (var pos in new[] { new Vector2i(0, 0), new Vector2i(0, -1), new Vector2i(1, -1), new Vector2i(1, 0) })
                map.SetTile(TestMap!.Grid, TestMap.Grid, pos, plating);
            wall = SSpawnAtPosition("WallSolid", new EntityCoordinates(TestMap!.Grid, 0.5f, 0.5f));
            SSpawnAtPosition("Window", new EntityCoordinates(TestMap.Grid, 0.5f, -0.5f));
            SSpawnAtPosition("Window", new EntityCoordinates(TestMap.Grid, 1.5f, -0.5f));
            SSpawnAtPosition("Window", new EntityCoordinates(TestMap.Grid, 1.5f, 0.5f));
        });
        await Pair.RunUntilSynced();
        await Client.WaitAssertion(() =>
        {
            var uid = ToClientUid(wall);
            _themes.ApplyTheme(OldEnvironment.Id);
            for (var i = 0; i < 10; i++)
                _themes.FrameUpdate(0f);
            _smoothing.FrameUpdate(0f);
            Assert.That(Layer(uid, "cornerSouthEast").State.Name, Is.EqualTo("solid7"));
            _themes.ApplyTheme(NativeEnvironment.Id);
            for (var i = 0; i < 10; i++)
                _themes.FrameUpdate(0f);
            Assert.That(CComp<IconSmoothComponent>(uid).States.Single(), Is.TypeOf<CardinalCornerSpriteSmoothing>());
            AssertValidLayers(uid);
        });
    }

    [Test]
    public async Task NewSecretDoorCornersResortRustWithoutRestoringRemovedOverlays()
    {
        await Client.WaitAssertion(() =>
        {
            var uid = CSpawn("SolidSecretDoor");
            var sprite = CComp<SpriteComponent>(uid);
            // A keyed native effect inserted before theming must survive corner insertion and rust removal.
            var index = _sprite.AddRsiLayer((uid, sprite), "closed", sprite.BaseRSI);
            _sprite.LayerMapSet((uid, sprite), DoorVisualLayers.BaseUnlit, index);
            var count = sprite.AllLayers.Count();
            var original = Layer(uid, DoorVisualLayers.BaseUnlit);
            var originalRsi = original.RSI;
            CEntMan.EnsureComponent<RustOverlayComponent>(uid);
            _themes.ApplyTheme(OldEnvironment.Id);
            var rust = Layer(uid, RustOverlayKey.Key);
            var layers = sprite.AllLayers.ToList();
            foreach (var key in CComp<IconSmoothComponent>(uid).States.Single().EnumerateLayerKeys())
                Assert.That(layers.IndexOf(rust), Is.GreaterThan(layers.IndexOf(Layer(uid, key))));
            CEntMan.RemoveComponent<RustOverlayComponent>(uid);
            _themes.ApplyTheme(NativeEnvironment.Id);
            Assert.That(sprite.AllLayers.Count(), Is.EqualTo(count));
            Assert.That(Layer(uid, DoorVisualLayers.BaseUnlit), Is.SameAs(original));
            Assert.That(original.RSI, Is.SameAs(originalRsi));
            Assert.That(_sprite.LayerMapTryGet((uid, sprite), RustOverlayKey.Key, out _, false), Is.False);
            AssertValidLayers(uid);
        });
    }

    [Test]
    public async Task ThemeChangeRejectsPartialSmoothingOverlapWithoutChangingAppearance()
    {
        await Client.WaitAssertion(() =>
        {
            var uid = CSpawn("WallSolid");
            var sprite = CComp<SpriteComponent>(uid);
            var smooth = CComp<IconSmoothComponent>(uid);

            _themes.ApplyTheme(OldEnvironment.Id);
            var baseline = CComp<EnvironmentThemeBaselineComponent>(uid);
            var generation = baseline.AppliedGeneration;
            var atlas = sprite.BaseRSI;
            Assert.That(atlas, Is.Not.SameAs(baseline.NativeBaseRsi));

            // Keep only one of the wall's corner keys so the four native corners cannot be installed atomically.
            var corner = smooth.States.Single();
            var key = corner.EnumerateLayerKeys().First();
            ISpriteSmoothState[] partialStates =
            [
                new DirectionSpriteSmoothing { Base = corner.Base, Mask = new(corner.Mask), LayerKey = key },
            ];
            Assert.That(_smoothing.TryReplaceSmoothingStates((uid, smooth, sprite), partialStates), Is.True);
            var layer = Layer(uid, key);
            var state = layer.State;
            var count = sprite.AllLayers.Count();

            _themes.ApplyTheme(NativeEnvironment.Id);
            _themes.FrameUpdate(0f);
            _smoothing.FrameUpdate(0f);
            Assert.That(sprite.BaseRSI, Is.SameAs(atlas));
            Assert.That(baseline.AppliedGeneration, Is.EqualTo(generation));
            Assert.That(smooth.States, Is.SameAs(partialStates));
            Assert.That(Layer(uid, key), Is.SameAs(layer));
            Assert.That(layer.State, Is.EqualTo(state));
            Assert.That(sprite.AllLayers.Count(), Is.EqualTo(count));
            AssertValidLayers(uid);
        });
    }

    [Test]
    public void CloningPreservesEverySupportedSmoothingSubtypeAndRejectsUnknownOnes()
    {
        ISpriteSmoothState[] definitions =
        [
            new CardinalCornerSpriteSmoothing { Base = "a", Mask = ["a"], AltMask = ["b"], LayerKey = "a", Index = 1, LegacyFrameOrder = true, RsiPath = new ResPath("a.rsi"), Shader = "unshaded" },
            new AltDiagonalSpriteSmoothing { Base = "b", Mask = ["a"], AltMask = ["b"], LayerKey = "b", Index = 2, LegacyFrameOrder = true, RsiPath = new ResPath("b.rsi"), Shader = "unshaded" },
            new DiagonalSpriteSmoothing { Base = "c", Mask = ["a"], LayerKey = "c", Index = 3, LegacyFrameOrder = true, RsiPath = new ResPath("c.rsi"), Shader = "unshaded" },
            new CornerSpriteSmoothing { Base = "d", Mask = ["a"], LayerKey = "d", Index = 4, LegacyFrameOrder = true, RsiPath = new ResPath("d.rsi"), Shader = "unshaded" },
            new DirectionSpriteSmoothing { Base = "e", Mask = ["a"], LayerKey = "e", Index = 5, LegacyFrameOrder = true, Shader = "unshaded" },
            new EdgeSpriteSmoothing { Base = "f", Mask = ["a"], LayerKey = "f", Index = 6, Shader = "unshaded" },
        ];
        var clones = IconSmoothSystem.CloneSmoothingStates(definitions);
        for (var i = 0; i < definitions.Length; i++)
        {
            var original = definitions[i];
            var clone = clones[i];
            Assert.That(clone.GetType(), Is.EqualTo(original.GetType()));
            Assert.That(clone, Is.Not.SameAs(original));
            Assert.That(clone.Mask, Is.EqualTo(original.Mask));
            Assert.That(clone.Mask, Is.Not.SameAs(original.Mask));
            Assert.That(clone.Base, Is.EqualTo(original.Base));
            Assert.That(clone.LayerKey, Is.EqualTo(original.LayerKey));
            Assert.That(clone.Index, Is.EqualTo(original.Index));
            Assert.That(clone.Shader, Is.EqualTo(original.Shader));
            if (clone is CornerSpriteSmoothing corner && original is CornerSpriteSmoothing native)
            {
                Assert.That(corner.RsiPath, Is.EqualTo(native.RsiPath));
                Assert.That(corner.LegacyFrameOrder, Is.EqualTo(native.LegacyFrameOrder));
            }
            if (clone is DirectionSpriteSmoothing direction)
                Assert.That(direction.LegacyFrameOrder, Is.True);
            if (clone is CardinalCornerSpriteSmoothing cardinal)
            {
                Assert.That(cardinal.AltMask, Is.EqualTo(((CardinalCornerSpriteSmoothing) original).AltMask));
                Assert.That(cardinal.AltMask, Is.Not.SameAs(((CardinalCornerSpriteSmoothing) original).AltMask));
            }
            if (clone is AltDiagonalSpriteSmoothing diagonal)
            {
                Assert.That(diagonal.AltMask, Is.EqualTo(((AltDiagonalSpriteSmoothing) original).AltMask));
                Assert.That(diagonal.AltMask, Is.Not.SameAs(((AltDiagonalSpriteSmoothing) original).AltMask));
            }
        }
        Assert.Throws<NotSupportedException>(() => IconSmoothSystem.CloneSmoothingStates([new UnhandledCornerSmoothing()]));
    }

    private sealed partial class UnhandledCornerSmoothing : CornerSpriteSmoothing;
}
