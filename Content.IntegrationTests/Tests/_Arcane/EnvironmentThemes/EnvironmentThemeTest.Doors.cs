#nullable enable
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Content.Arcane.Client.EnvironmentThemes;
using Content.Client.Sprites;
using Content.Client.Wires.Visualizers;
using Content.Shared.Doors.Components;
using Content.Shared.SprayPainter.Prototypes;
using Content.Shared.Tools.Components;
using Robust.Client.GameObjects;
using Robust.Client.Graphics;
using Robust.Shared.GameObjects;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests._Arcane.EnvironmentThemes;

public sealed partial class EnvironmentThemeTest
{
    [Test]
    public async Task PaintedAirlocksKeepTheirCurrentNativeBaselineAndRestoreUntrackedPaint()
    {
        await Client.WaitAssertion(() =>
        {
            var uid = CSpawn("Airlock");
            var sprite = CComp<SpriteComponent>(uid);
            _themes.ApplyTheme(OldEnvironment.Id);
            var originals = new Dictionary<object, RSI?>(CComp<EnvironmentThemeBaselineComponent>(uid).OriginalKeyedLayerRsis);

            foreach (var paint in new[] { "AirlockEngineering", "AirlockMining", "AirlockJanitor", "Airlock" })
            {
                var prototype = CProtoMan.Index<EntityPrototype>(paint);
                Assert.That(prototype.TryComp(out SpriteComponent? nativeSprite, CEntMan.ComponentFactory), Is.True);
                var nativePath = PrototypeSpriteHelpers.GetBaseRsiPath(CProtoMan, prototype)!.Value;
                var native = Rsi(nativePath);
                _appearance.SetData(uid, PaintableVisuals.Prototype, paint);
                _appearance.OnChangeData(uid, sprite);
                var rule = AirlockRule(nativePath);
                Assert.That(sprite.BaseRSI, Is.SameAs(rule == null ? native : Rsi(rule.TargetBodyRsi)), paint);
                var baseline = CComp<EnvironmentThemeBaselineComponent>(uid);
                Assert.That(baseline.NativeBaseRsi, Is.SameAs(native), paint);
                Assert.That(baseline.OriginalKeyedLayerRsis, Is.EquivalentTo(originals), paint);

                SetDoorState(uid, DoorState.Opening);
                var effect = Layer(uid, DoorVisualLayers.BaseUnlit);
                _sprite.LayerSetAnimationTime(effect, 0.15f);
                var frame = effect.AnimationFrame;
                var time = effect.AnimationTime;
                for (var i = 0; i < 3; i++)
                    _appearance.OnChangeData(uid, sprite);
                Assert.That(effect.RSI, Is.SameAs(rule == null ? originals[DoorVisualLayers.BaseUnlit] : Rsi(rule.TargetEffectsRsi)), paint);
                Assert.That(effect.AnimationFrame, Is.EqualTo(frame), paint);
                Assert.That(effect.AnimationTime, Is.EqualTo(time), paint);
                _animations.Stop(uid, null, DoorComponent.OpenKey);
                SetDoorState(uid, DoorState.Closed);

                _themes.ApplyTheme(NativeEnvironment.Id);
                Assert.That(sprite.BaseRSI, Is.SameAs(native), paint);
                foreach (var (key, rsi) in originals)
                    Assert.That(Layer(uid, key).RSI, Is.SameAs(rsi), $"{paint}: {key}");
                AssertValidLayers(uid);
                _themes.ApplyTheme(OldEnvironment.Id);
                AssertValidLayers(uid);
            }
        });
    }

    [TestCase("Airlock")]
    [TestCase("AirlockGlass")]
    [TestCase("AirlockMining")]
    [TestCase("AirlockShuttle")]
    [TestCase("AirlockGlassShuttle")]
    [TestCase("AirlockXenoborg")]
    [TestCase("AirlockShuttleXenoborg")]
    [TestCase("AirlockHatch")]
    [TestCase("AirlockHatchMaintenance")]
    [TestCase("AirlockHatchSyndicate")]
    [TestCase("AirlockCentralCommand")]
    [TestCase("AirlockSyndicate")]
    [TestCase("AirlockJanitor")]
    [TestCase("HighSecDoor")]
    [TestCase("DoubleGlassAirlock")]
    [TestCase("TripleGlassAirlock")]
    public async Task ClosedPanelsWaitForAirlockStartupAndPreserveRunningFlicks(string prototype)
    {
        await Client.WaitAssertion(() =>
        {
            _themes.ApplyTheme(OldEnvironment.Id);
            var uid = CSpawn(prototype);
            var door = CComp<DoorComponent>(uid);
            var panel = Layer(uid, WiresVisualLayers.MaintenancePanel);
            var nativePanelRsi = CComp<EnvironmentThemeBaselineComponent>(uid).OriginalKeyedLayerRsis[WiresVisualLayers.MaintenancePanel];
            var closedPanelState = prototype is "DoubleGlassAirlock" or "TripleGlassAirlock" ? "panel_closed" : "panel_door_closed";
            Assert.That(door.ClosedSpriteStates.Single(entry => Equals(entry.Item1, WiresVisualLayers.MaintenancePanel)).Item2, Is.EqualTo(closedPanelState));
            Assert.That(panel.State.Name, Is.EqualTo(closedPanelState));
            SetDoorState(uid, DoorState.Open);
            Assert.That(panel.State.Name, Is.EqualTo("panel_open"));
            SetDoorState(uid, DoorState.Opening);
            Assert.That(panel.State.Name, Is.EqualTo("panel_opening"));
            _sprite.LayerSetAnimationTime(panel, 0.15f);
            var frame = panel.AnimationFrame;
            var time = panel.AnimationTime;
            var body = Layer(uid, DoorVisualLayers.Base);
            _sprite.LayerSetAnimationTime(body, 0.15f);
            _themes.ApplyTheme(NativeEnvironment.Id);
            Assert.That(panel.AnimationTime, Is.EqualTo(time), "Changing atlases must retain elapsed flick time.");
            Assert.That(body.AnimationTime, Is.EqualTo(0.15f));
            _themes.ApplyTheme(OldEnvironment.Id);
            Assert.That(panel.AnimationTime, Is.EqualTo(time));
            Assert.That(body.AnimationTime, Is.EqualTo(0.15f));
            frame = panel.AnimationFrame;
            for (var i = 0; i < 3; i++)
                _themes.ApplyToEntity(uid);
            Assert.That(panel.State.Name, Is.EqualTo("panel_opening"));
            Assert.That(panel.AnimationFrame, Is.EqualTo(frame));
            Assert.That(panel.AnimationTime, Is.EqualTo(time));
            Assert.That(_animations.HasRunningAnimation(uid, DoorComponent.OpenKey), Is.True);
            _animations.Stop(uid, null, DoorComponent.OpenKey);
            SetDoorState(uid, DoorState.Closed);
            Assert.That(panel.State.Name, Is.EqualTo(closedPanelState));
            _themes.ApplyTheme(NativeEnvironment.Id);
            Assert.That(panel.State.Name, Is.EqualTo("panel_open"));
            Assert.That(panel.RSI, Is.SameAs(nativePanelRsi));
            AssertValidLayers(uid);
        });
    }

    [TestCase("AirlockShuttle")]
    [TestCase("AirlockShuttleXenoborg")]
    public async Task ShuttleClampsAndExplicitWeldedOverridesRestoreExactly(string prototype)
    {
        await Client.WaitAssertion(() =>
        {
            var uid = CSpawn(prototype);
            var sprite = CComp<SpriteComponent>(uid);
            var native = sprite.BaseRSI;
            SpriteComponent.Layer? clamp = null;
            for (var i = 0; i < sprite.AllLayers.Count(); i++)
            {
                Assert.That(_sprite.TryGetLayer((uid, sprite), i, out var layer, false), Is.True);
                if (layer!.State.Name == "docking-clamp" && layer.Offset == new Vector2(0, -1))
                    clamp = layer;
            }
            Assert.That(clamp, Is.Not.Null);
            Assert.That(clamp!.RSI, Is.Null);
            var body = Layer(uid, DoorVisualLayers.Base);
            var light = Layer(uid, DoorVisualLayers.BaseUnlit);
            var nativeBodyStrategy = body.RenderingStrategy;
            var nativeLightStrategy = light.RenderingStrategy;
            var nativeClampStrategy = clamp.RenderingStrategy;
            var welded = Layer(uid, WeldableLayers.BaseWelded);
            var originalWelded = welded.RSI;
            Assert.That(originalWelded, Is.Not.Null, "The shuttle's welded overlay uses its own native atlas.");
            var count = sprite.AllLayers.Count();
            for (var i = 0; i < 3; i++)
            {
                _themes.ApplyTheme(OldEnvironment.Id);
                Assert.That(clamp.RSI, Is.SameAs(native));
                Assert.That(body.RenderingStrategy, Is.EqualTo(LayerRenderingStrategy.Default));
                Assert.That(light.RenderingStrategy, Is.EqualTo(LayerRenderingStrategy.Default));
                Assert.That(clamp.RenderingStrategy, Is.EqualTo(nativeClampStrategy));
                Assert.That(welded.RSI, Is.SameAs(originalWelded));
                _themes.ApplyTheme(NativeEnvironment.Id);
                Assert.That(clamp.RSI, Is.Null);
                Assert.That(body.RenderingStrategy, Is.EqualTo(nativeBodyStrategy));
                Assert.That(light.RenderingStrategy, Is.EqualTo(nativeLightStrategy));
                Assert.That(welded.RSI, Is.SameAs(originalWelded));
                Assert.That(sprite.AllLayers.Count(), Is.EqualTo(count));
                AssertValidLayers(uid);
            }
        });
    }

    [TestCase("SolidSecretDoor")]
    [TestCase("ReinforcedSecretDoor")]
    public async Task SecretDoorsConcealClosedAndWeldedAndRefreshWithoutAppearance(string prototype)
    {
        await Client.WaitAssertion(() =>
        {
            var uid = CSpawn(prototype);
            var sprite = CComp<SpriteComponent>(uid);
            var count = sprite.AllLayers.Count();
            var body = Layer(uid, DoorVisualLayers.Base);
            foreach (var state in new[] { DoorState.Closed, DoorState.Welded, DoorState.Opening, DoorState.Open })
            {
                SetDoorState(uid, state);
                _themes.ApplyTheme(OldEnvironment.Id);
                var concealed = state is DoorState.Closed or DoorState.Welded;
                Assert.That(body.Visible, Is.EqualTo(!concealed), state.ToString());
                Assert.That(sprite.AllLayers.Count(), Is.EqualTo(count + 4));
                var corners = CComp<Content.Client.IconSmoothing.IconSmoothComponent>(uid).States.Single();
                foreach (var key in corners.EnumerateLayerKeys())
                {
                    var corner = Layer(uid, key);
                    Assert.That(corner.Visible, Is.EqualTo(concealed));
                    Assert.That(sprite.AllLayers.ToList().IndexOf(corner), Is.InRange(1, 4));
                    Assert.That(corner.RSI, Is.SameAs(Rsi(EnvironmentRule(CComp<EnvironmentThemeBaselineComponent>(uid).NativeBaseRsiPath!.Value)!.SecretDoor!.WallRsi)));
                }
                AssertValidLayers(uid);
                _themes.ApplyTheme(NativeEnvironment.Id);
                Assert.That(body.Visible, Is.True);
                Assert.That(sprite.AllLayers.Count(), Is.EqualTo(count));
                AssertValidLayers(uid);
                _animations.Stop(uid, null, DoorComponent.OpenKey);
            }

            // Appearance DoorVisuals.State must take precedence over stale DoorComponent.State.
            SetDoorState(uid, DoorState.Closed);
            _themes.ApplyTheme(OldEnvironment.Id);
            _appearance.SetData(uid, DoorVisuals.State, DoorState.Open);
            _appearance.OnChangeData(uid, sprite);
            Assert.That(body.Visible, Is.True);
            foreach (var key in CComp<Content.Client.IconSmoothing.IconSmoothComponent>(uid).States.Single().EnumerateLayerKeys())
                Assert.That(Layer(uid, key).Visible, Is.False);
            _themes.ApplyTheme(NativeEnvironment.Id);
        });
    }
}
