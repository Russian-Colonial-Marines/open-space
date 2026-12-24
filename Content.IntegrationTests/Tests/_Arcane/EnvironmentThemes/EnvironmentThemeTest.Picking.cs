#nullable enable
using System;
using System.Linq;
using System.Numerics;
using Content.Client.Clickable;
using Content.Shared.Doors.Components;
using Robust.Client.GameObjects;
using Robust.Client.Graphics;
using Robust.Shared.GameObjects;
using Robust.Shared.Maths;

namespace Content.IntegrationTests.Tests._Arcane.EnvironmentThemes;

public sealed partial class EnvironmentThemeTest
{
    [TestCase(LayerRenderingStrategy.Default)]
    [TestCase(LayerRenderingStrategy.NoRotation)]
    [TestCase(LayerRenderingStrategy.SnapToCardinals)]
    [TestCase(LayerRenderingStrategy.UseSpriteStrategy)]
    public async Task GranularPickingRespectsLayerStrategyAndSpriteTransform(LayerRenderingStrategy strategy)
    {
        await Client.WaitAssertion(() =>
        {
            _themes.ApplyTheme(OldEnvironment.Id);
            var uid = CSpawn("AirlockGlass");
            var sprite = CComp<SpriteComponent>(uid);
            SetDoorState(uid, DoorState.Open);
            var body = Layer(uid, DoorVisualLayers.Base);
            foreach (var layer in sprite.AllLayers.Cast<SpriteComponent.Layer>())
                _sprite.LayerSetVisible(layer, ReferenceEquals(layer, body));
            _sprite.LayerSetRenderingStrategy(body, strategy);
            _sprite.SetSnapCardinals((uid, sprite), true);
            _sprite.SetScale((uid, sprite), new Vector2(1.5f, 0.75f));
            _sprite.SetOffset((uid, sprite), new Vector2(0.125f, -0.25f));
            _sprite.SetRotation((uid, sprite), new Angle(0.2));
            var transforms = CEntMan.System<SharedTransformSystem>();
            var clicks = CEntMan.System<ClickableSystem>();
            var eye = new FixedEye();
            var frame = Vector2.Transform(new Vector2(-15.5f / 32f, 0.5f / 32f), sprite.LocalMatrix);
            var opening = Vector2.Transform(new Vector2(0.5f / 32f, 0.5f / 32f), sprite.LocalMatrix);
            foreach (var camera in new[] { Angle.Zero, new Angle(Math.PI / 2), new Angle(Math.PI / 6) })
            {
                eye.Rotation = camera;
                for (var cardinal = 0; cardinal < 4; cardinal++)
                {
                    var rotation = new Angle(cardinal * Math.PI / 2);
                    transforms.SetWorldRotation(uid, rotation);
                    var origin = transforms.GetWorldPosition(uid);
                    var snapped = camera == new Angle(Math.PI / 6) ? Angle.Zero : -camera;
                    var renderedRotation = strategy switch
                    {
                        LayerRenderingStrategy.Default => rotation,
                        LayerRenderingStrategy.NoRotation => -camera,
                        _ => snapped,
                    };
                    Assert.That(clicks.CheckClick((uid, null, sprite, null), origin + renderedRotation.RotateVec(frame),
                        eye, false, out _, out _, out _), Is.True, $"{strategy}: frame, rotation {cardinal}, camera {camera}");
                    Assert.That(clicks.CheckClick((uid, null, sprite, null), origin + renderedRotation.RotateVec(opening),
                        eye, false, out _, out _, out _), Is.False, $"{strategy}: opening, rotation {cardinal}, camera {camera}");
                }
            }
        });
    }

    [TestCase("Airlock")]
    [TestCase("AirlockGlass")]
    [TestCase("AirlockStandardGlass")]
    [TestCase("DoubleGlassAirlock")]
    [TestCase("TripleGlassAirlock")]
    public async Task AirlockPickingFollowsVisibleFacadePixelsAcrossRotationsAndThemeChanges(string prototype)
    {
        await Client.WaitAssertion(() =>
        {
            var uid = CSpawn(prototype);
            var sprite = CComp<SpriteComponent>(uid);
            var body = Layer(uid, DoorVisualLayers.Base);
            var transforms = CEntMan.System<SharedTransformSystem>();
            var clicks = CEntMan.System<ClickableSystem>();
            var eye = new FixedEye();
            var nativeStrategies = sprite.AllLayers.Cast<SpriteComponent.Layer>()
                .ToDictionary(layer => layer, layer => layer.RenderingStrategy);
            var nativeGranular = sprite.GranularLayersRendering;
            Assert.That(CComp<ClickableComponent>(uid).Bounds, Is.Null);

            foreach (var theme in new[] { OldEnvironment, NativeEnvironment, OldEnvironment })
            {
                _themes.ApplyTheme(theme.Id);
                SetDoorState(uid, DoorState.Open);
                // Isolate the body: unrelated native overlays must not mask an incorrect body click map.
                foreach (var layer in sprite.AllLayers.Cast<SpriteComponent.Layer>())
                    _sprite.LayerSetVisible(layer, ReferenceEquals(layer, body));

                if (theme == NativeEnvironment)
                {
                    Assert.That(sprite.GranularLayersRendering, Is.EqualTo(nativeGranular));
                    foreach (var (layer, strategy) in nativeStrategies)
                        Assert.That(layer.RenderingStrategy, Is.EqualTo(strategy));
                    continue;
                }

                var width = body.ActualRsi!.Size.X;
                var wide = width > 32;
                // These are opaque side-frame and transparent central-opening pixels in the historical PNGs.
                var frame = new Vector2((0.5f - width / 2f) / 32f, 0.5f / 32f);
                var opening = new Vector2(0.5f / 32f, 0.5f / 32f);
                foreach (var camera in new[] { Angle.Zero, new Angle(Math.PI / 2) })
                {
                    eye.Rotation = camera;
                    for (var cardinal = 0; cardinal < 4; cardinal++)
                    {
                        var rotation = new Angle(cardinal * Math.PI / 2);
                        transforms.SetWorldRotation(uid, rotation);
                        var origin = transforms.GetWorldPosition(uid);
                        // Ordinary facades face the camera at cardinal rotations; wide facades follow the opening.
                        var renderedRotation = wide ? rotation : -camera;
                        var frameWorld = origin + renderedRotation.RotateVec(frame + sprite.Offset);
                        var openingWorld = origin + renderedRotation.RotateVec(opening + sprite.Offset);
                        Assert.That(clicks.CheckClick((uid, null, sprite, null), frameWorld, eye, false, out _, out _, out _),
                            Is.True, $"{prototype}: visible frame, rotation {cardinal}, camera {camera}");
                        Assert.That(clicks.CheckClick((uid, null, sprite, null), openingWorld, eye, false, out _, out _, out _),
                            Is.False, $"{prototype}: transparent opening, rotation {cardinal}, camera {camera}");
                    }
                }
            }
        });
    }
}
