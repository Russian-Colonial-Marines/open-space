#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using Content.Arcane.Client.EnvironmentThemes;
using Content.Client.Wires.Visualizers;
using Content.Shared.Doors.Components;
using Content.Shared.SprayPainter.Prototypes;
using Robust.Client.Animations;
using Robust.Client.GameObjects;
using Robust.Client.Graphics;
using Robust.Shared.GameObjects;
using Robust.Shared.Prototypes;
using Robust.Shared.Utility;

namespace Content.IntegrationTests.Tests._Arcane.EnvironmentThemes;

public sealed partial class EnvironmentThemeTest
{
    [TestPrototypes]
    private const string HistoricalSkinChild = """
- type: entity
  id: EnvironmentThemeStandardGlassChildTest
  parent: AirlockStandardGlass
""";

    [Test]
    public async Task HistoricalSkinsDistinguishPrototypesSharingNativeAtlases()
    {
        await Client.WaitAssertion(() =>
        {
            const string root = "_Arcane/EnvironmentThemes/Old/";
            var cases = new Dictionary<string, string>
            {
                ["AirlockGlass"] = "Doors/Airlocks/Glass/airlock-base.rsi",
                ["AirlockAssemblyGlass"] = "Doors/Airlocks/Glass/airlock-base.rsi",
                ["AirlockStandardGlass"] = "Doors/Airlocks/Glass/standard-base.rsi",
                ["AirlockChapelStandardGlassLocked"] = "Doors/Airlocks/Glass/standard-base.rsi",
                ["EnvironmentThemeStandardGlassChildTest"] = "Doors/Airlocks/Glass/standard-base.rsi",
                ["HighSecAtmosLocked"] = "Doors/Airlocks/Glass/atmossealed.rsi",
                ["XenoborgWindow"] = "Windows/xenoborg.rsi",
                ["BlastDoorXenoborg"] = "Doors/Shutters/xenoborg_blastdoor.rsi",
                ["BlastDoorXenoborgOpen"] = "Doors/Shutters/xenoborg_blastdoor.rsi",
                ["BlastDoor"] = "Doors/Shutters/blastdoor.rsi",
            };
            foreach (var (role, file) in new[]
                     {
                         ("Captain", "captain"), ("ChiefMedicalOfficer", "cmo"), ("ChiefEngineer", "ce"),
                         ("HeadOfSecurity", "hos"), ("ResearchDirector", "rd"), ("HeadOfPersonnel", "hop"),
                         ("Quartermaster", "qm"), ("Lawyer", "lawyer"), ("Janitor", "janitor"),
                     })
            {
                cases.Add($"Airlock{role}Locked", $"Doors/Airlocks/Standard/{file}.rsi");
                cases.Add($"Airlock{role}GlassLocked", $"Doors/Airlocks/Glass/{file}.rsi");
            }

            foreach (var (prototype, path) in cases)
            {
                var uid = CSpawn(prototype);
                try
                {
                    var sprite = CComp<SpriteComponent>(uid);
                    var native = sprite.BaseRSI;
                    _themes.ApplyTheme(OldEnvironment.Id);
                    Assert.That(sprite.BaseRSI, Is.SameAs(Rsi(new ResPath(root + path))), prototype);
                    AssertValidLayers(uid);
                    _themes.ApplyTheme(NativeEnvironment.Id);
                    Assert.That(sprite.BaseRSI, Is.SameAs(native), prototype);
                    AssertValidLayers(uid);
                }
                finally
                {
                    CEntMan.DeleteEntity(uid);
                    _themes.ApplyTheme(NativeEnvironment.Id);
                }
            }
        });
    }

    [Test]
    public async Task PaintingSharedAtlasesReevaluatesTheRequestedPrototype()
    {
        await Client.WaitAssertion(() =>
        {
            var uid = CSpawn("AirlockCaptainLocked");
            try
            {
                var sprite = CComp<SpriteComponent>(uid);
                _themes.ApplyTheme(OldEnvironment.Id);
                const string root = "_Arcane/EnvironmentThemes/Old/";
                foreach (var (paint, target) in new[]
                         {
                             ("AirlockCommand", "Doors/Airlocks/Standard/command-base.rsi"),
                             ("AirlockCaptainLocked", "Doors/Airlocks/Standard/captain.rsi"),
                             ("AirlockGlass", "Doors/Airlocks/Glass/airlock-base.rsi"),
                             ("AirlockStandardGlass", "Doors/Airlocks/Glass/standard-base.rsi"),
                             ("AirlockGlass", "Doors/Airlocks/Glass/airlock-base.rsi"),
                         })
                {
                    _appearance.SetData(uid, PaintableVisuals.Prototype, paint);
                    _appearance.OnChangeData(uid, sprite);
                    Assert.That(sprite.BaseRSI, Is.SameAs(Rsi(new ResPath(root + target))), paint);
                    AssertValidLayers(uid);
                }

                // A skin omitted by the active theme must restore its native body, effects and rendering policy.
                _themes.ApplyTheme("EnvironmentThemeSparseTest");
                _appearance.SetData(uid, PaintableVisuals.Prototype, "AirlockJanitor");
                _appearance.OnChangeData(uid, sprite);
                var janitor = CSpawn("AirlockJanitor");
                try
                {
                    var nativeJanitor = CComp<SpriteComponent>(janitor);
                    Assert.That(sprite.BaseRSI, Is.SameAs(nativeJanitor.BaseRSI));
                    Assert.That(sprite.GranularLayersRendering, Is.EqualTo(nativeJanitor.GranularLayersRendering));
                    Assert.That(Layer(uid, DoorVisualLayers.BaseUnlit).RSI,
                        Is.SameAs(Layer(janitor, DoorVisualLayers.BaseUnlit).RSI));
                    Assert.That(((Animation) CComp<DoorComponent>(uid).OpeningAnimation).AnimationTracks.All(track => track is AnimationTrackSpriteFlick), Is.True);
                    AssertValidLayers(uid);
                }
                finally
                {
                    CEntMan.DeleteEntity(janitor);
                }
            }
            finally
            {
                CEntMan.DeleteEntity(uid);
            }
        });
    }

    [TestCase("Airlock", true)]
    [TestCase("AirlockGlass", true)]
    [TestCase("AirlockAssemblyGlass", true)]
    [TestCase("AirlockJanitor", true)]
    [TestCase("DoubleGlassAirlock", false)]
    [TestCase("TripleGlassAirlock", false)]
    [TestCase("DoubleGlassAirlockAssembly", false)]
    [TestCase("TripleGlassAirlockAssembly", false)]
    public async Task OrdinaryFacadesSnapAndWideFacadesRotateWithTheirOpening(string prototype, bool snap)
    {
        await Client.WaitAssertion(() =>
        {
            var uid = CSpawn(prototype);
            try
            {
                var sprite = CComp<SpriteComponent>(uid);
                var granular = sprite.GranularLayersRendering;
                var native = sprite.AllLayers.Cast<SpriteComponent.Layer>()
                    .ToDictionary(layer => layer, layer => layer.RenderingStrategy);
                var rotation = CComp<TransformComponent>(uid).LocalRotation;
                _themes.ApplyTheme(OldEnvironment.Id);
                var body = CEntMan.HasComponent<DoorComponent>(uid)
                    ? Layer(uid, DoorVisualLayers.Base)
                    : sprite.AllLayers.Cast<SpriteComponent.Layer>().First();
                Assert.That(sprite.GranularLayersRendering, Is.True);
                Assert.That(body.RenderingStrategy,
                    Is.EqualTo(snap ? LayerRenderingStrategy.SnapToCardinals : LayerRenderingStrategy.Default));
                Assert.That(CComp<TransformComponent>(uid).LocalRotation, Is.EqualTo(rotation));
                foreach (var layer in sprite.AllLayers.Cast<SpriteComponent.Layer>())
                    _sprite.GetLocalBounds(layer);
                _sprite.GetLocalBounds((uid, sprite));
                _themes.ApplyTheme(NativeEnvironment.Id);
                Assert.That(sprite.GranularLayersRendering, Is.EqualTo(granular));
                foreach (var (layer, strategy) in native)
                    Assert.That(layer.RenderingStrategy, Is.EqualTo(strategy), prototype);
                _sprite.GetLocalBounds((uid, sprite));
            }
            finally
            {
                CEntMan.DeleteEntity(uid);
            }
        });
    }

    [TestCase("ShuttersNormal", true)]
    [TestCase("ShuttersNormal", false)]
    [TestCase("AirlockGlass", true)]
    [TestCase("AirlockGlass", false)]
    [TestCase("DoubleGlassAirlock", true)]
    [TestCase("TripleGlassAirlock", false)]
    public async Task ThemeChangesKeepNativeDoorAnimationWindowsAndTracks(string prototype, bool opening)
    {
        await Client.WaitAssertion(() =>
        {
            var uid = CSpawn(prototype);
            try
            {
                var door = CComp<DoorComponent>(uid);
                var animation = (Animation) (opening ? door.OpeningAnimation : door.ClosingAnimation);
                var tracks = animation.AnimationTracks.ToArray();
                var nativeLength = animation.Length;
                var physical = (door.OpenTimeOne, door.OpenTimeTwo, door.CloseTimeOne, door.CloseTimeTwo);
                var timingFields = (door.OpeningAnimationTime, door.ClosingAnimationTime);
                _themes.ApplyTheme(OldEnvironment.Id);
                Assert.That(animation.Length, Is.EqualTo(nativeLength), "Animation retiming is deferred.");
                Assert.That(animation.AnimationTracks, Is.EqualTo(tracks));
                Assert.That((door.OpenTimeOne, door.OpenTimeTwo, door.CloseTimeOne, door.CloseTimeTwo), Is.EqualTo(physical));
                Assert.That((door.OpeningAnimationTime, door.ClosingAnimationTime), Is.EqualTo(timingFields));
                SetDoorState(uid, opening ? DoorState.Opening : DoorState.Closing);
                var body = Layer(uid, DoorVisualLayers.Base);
                var stateName = opening ? door.OpeningSpriteState : door.ClosingSpriteState;
                Assert.That(body.State.Name, Is.EqualTo(stateName), "The first frame must be seeded synchronously.");
                _animations.FrameUpdate(0.2f);
                Assert.That(body.AnimationTime, Is.EqualTo(0.2f).Within(0.001f), "Keep the original RSI playback speed.");
                _themes.ApplyTheme(NativeEnvironment.Id);
                Assert.That(animation.AnimationTracks, Is.EqualTo(tracks), "Restore the original tracks on native presentation.");
                Assert.That(animation.Length, Is.EqualTo(nativeLength));
            }
            finally
            {
                CEntMan.DeleteEntity(uid);
            }
        });
    }

    [TestCase("AirlockShuttle")]
    [TestCase("AirlockGlassShuttle")]
    [TestCase("AirlockShuttleSyndicate")]
    [TestCase("AirlockGlassShuttleSyndicate")]
    [TestCase("AirlockShuttleXenoborg")]
    public async Task DockingAnimationsFinishWithinTheirNativePlaybackWindow(string prototype)
    {
        await Client.WaitAssertion(() =>
        {
            var uid = CSpawn(prototype);
            try
            {
                var door = CComp<DoorComponent>(uid);
                var physical = (door.OpenTimeOne, door.OpenTimeTwo, door.CloseTimeOne, door.CloseTimeTwo);
                _themes.ApplyTheme(OldEnvironment.Id);
                foreach (var opening in new[] { true, false })
                {
                    var animation = (Animation) (opening ? door.OpeningAnimation : door.ClosingAnimation);
                    var direction = opening ? "opening" : "closing";
                    foreach (var (key, state) in new (Enum, string)[]
                             {
                                 (DoorVisualLayers.Base, direction),
                                 (DoorVisualLayers.BaseUnlit, direction + "_unlit"),
                                 (WiresVisualLayers.MaintenancePanel, "panel_" + direction),
                             })
                    {
                        var layer = Layer(uid, key);
                        Assert.That(layer.ActualRsi!.TryGetState(state, out var clip), Is.True);
                        Assert.That(clip!.AnimationLength, Is.EqualTo(0.6f).Within(0.00001));
                        Assert.That(clip.AnimationLength,
                            Is.LessThanOrEqualTo(animation.Length.TotalSeconds + 0.00001),
                            $"{prototype}/{state} must reach its endpoint before the native animation completes.");
                    }
                }

                Assert.That((door.OpenTimeOne, door.OpenTimeTwo, door.CloseTimeOne, door.CloseTimeTwo),
                    Is.EqualTo(physical));
            }
            finally
            {
                CEntMan.DeleteEntity(uid);
            }
        });
    }

    [TestCase("ShuttersNormal")]
    [TestCase("AirlockGlass")]
    public async Task LiveThemeChangesRetainTheDoorPlaybackClockAndAllowReversal(string prototype)
    {
        await Client.WaitAssertion(() =>
        {
            var uid = CSpawn(prototype);
            try
            {
                var door = CComp<DoorComponent>(uid);
                var window = (float) door.OpeningAnimationTime.TotalSeconds;
                SetDoorState(uid, DoorState.Opening);
                _animations.FrameUpdate(window * 0.2f);
                _themes.ApplyTheme(OldEnvironment.Id);
                _animations.FrameUpdate(window * 0.1f);
                var body = Layer(uid, DoorVisualLayers.Base);
                Assert.That(body.ActualRsi!.TryGetState(door.OpeningSpriteState, out var clip), Is.True);
                Assert.That(body.AnimationTime, Is.EqualTo(window * 0.3f).Within(0.001f));
                _themes.ApplyTheme(NativeEnvironment.Id);
                _animations.FrameUpdate(window * 0.1f);
                Assert.That(body.AnimationTime, Is.EqualTo(window * 0.4f).Within(0.001f));
                _themes.ApplyTheme(OldEnvironment.Id);
                SetDoorState(uid, DoorState.Closing);
                Assert.That(_animations.HasRunningAnimation(uid, DoorComponent.OpenKey), Is.False);
                Assert.That(body.State.Name, Is.EqualTo(door.ClosingSpriteState));
                Assert.That(body.AnimationTime, Is.EqualTo(0f));
                _animations.FrameUpdate((float) ((Animation) door.ClosingAnimation).Length.TotalSeconds * 0.4f);
                Assert.That(body.ActualRsi!.TryGetState(door.ClosingSpriteState, out clip), Is.True);
                Assert.That(body.AnimationTime, Is.EqualTo(window * 0.4f).Within(0.001f));
                SetDoorState(uid, DoorState.Open);
                Assert.That(_animations.HasRunningAnimation(uid, DoorComponent.CloseKey), Is.False);
                Assert.That(body.State.Name, Is.EqualTo(door.OpenSpriteState));
                AssertValidLayers(uid);
            }
            finally
            {
                CEntMan.DeleteEntity(uid);
            }
        });
    }

    [Test]
    public async Task NonTransitionDoorFlicksRetainTheirNativeTracksAndTiming()
    {
        await Client.WaitAssertion(() =>
        {
            var uid = CSpawn("AirlockGlass");
            try
            {
                var door = CComp<DoorComponent>(uid);
                var animations = new[] { (Animation) door.DenyingAnimation, (Animation) door.EmaggingAnimation };
                var originals = animations.Select(animation => (animation.Length, animation.AnimationTracks.ToArray())).ToArray();
                _themes.ApplyTheme(OldEnvironment.Id);
                for (var i = 0; i < animations.Length; i++)
                {
                    Assert.That(animations[i].Length, Is.EqualTo(originals[i].Length));
                    Assert.That(animations[i].AnimationTracks, Is.EqualTo(originals[i].Item2));
                }
                _themes.ApplyTheme(NativeEnvironment.Id);
                for (var i = 0; i < animations.Length; i++)
                {
                    Assert.That(animations[i].Length, Is.EqualTo(originals[i].Length));
                    Assert.That(animations[i].AnimationTracks, Is.EqualTo(originals[i].Item2));
                }
            }
            finally
            {
                CEntMan.DeleteEntity(uid);
            }
        });
    }
}
