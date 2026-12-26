#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using Content.Arcane.Client.EnvironmentThemes;
using Content.Arcane.Shared.EnvironmentThemes;
using Content.Client.Doors;
using Content.Client.IconSmoothing;
using Content.Client.Wires.Visualizers;
using Content.IntegrationTests.Fixtures;
using Content.Shared.Doors.Components;
using NUnit.Framework.Interfaces;
using Robust.Client.GameObjects;
using Robust.Client.Graphics;
using Robust.Client.ResourceManagement;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Prototypes;
using Robust.Shared.Utility;

namespace Content.IntegrationTests.Tests._Arcane.EnvironmentThemes;

/// <summary>
/// Exercises the real client systems and component lifecycle, without replacing their resource or event paths.
/// </summary>
[TestFixture]
public sealed partial class EnvironmentThemeTest : GameTest
{
    [SidedDependency(Side.Client)] private EnvironmentThemeSystem _themes = default!;
    [SidedDependency(Side.Client)] private SpriteSystem _sprite = default!;
    [SidedDependency(Side.Client)] private IconSmoothSystem _smoothing = default!;
    [SidedDependency(Side.Client)] private AppearanceSystem _appearance = default!;
    [SidedDependency(Side.Client)] private DoorSystem _doors = default!;
    [SidedDependency(Side.Client)] private AnimationPlayerSystem _animations = default!;
    [SidedDependency(Side.Client)] private IResourceCache _resources = default!;

    private static readonly ProtoId<EnvironmentThemePrototype> OldEnvironment = "OldArcane";
    private static readonly ProtoId<AirlockThemePrototype> OldAirlocks = "OldArcaneAirlocks";
    private static readonly ProtoId<EnvironmentThemePrototype> NativeEnvironment = "NewArcane";
    private static readonly ProtoId<AirlockThemePrototype> NativeAirlocks = "NewArcaneAirlocks";

    public override async Task DoSetup()
    {
        await base.DoSetup();
        await Client.WaitPost(() =>
        {
            _themes.ApplyTheme(NativeEnvironment.Id);
            _themes.FrameUpdate(0f);
        });
    }

    public override async Task DoTeardown()
    {
        var failed = TestContext.CurrentContext.Result.Outcome.Status == TestStatus.Failed;
        var failure = TestContext.CurrentContext.Result.Message;
        if (failed)
        {
            TestContext.Out.WriteLine(failure);
            TestContext.Out.WriteLine(TestContext.CurrentContext.Result.StackTrace);
        }
        if (Pair != null)
            await Client.WaitPost(() => _themes.ApplyTheme(NativeEnvironment.Id));
        await base.DoTeardown();
        // The pool warns when disposing a failed pair; retain the original failure instead of reporting a skip.
        if (failed)
            Assert.Fail(failure);
    }

    private SpriteComponent.Layer Layer(EntityUid uid, object key)
    {
        var sprite = CComp<SpriteComponent>(uid);
        var index = -1;
        var found = key switch
        {
            Enum value => _sprite.LayerMapTryGet((uid, sprite), value, out index, false),
            string value => _sprite.LayerMapTryGet((uid, sprite), value, out index, false),
            _ => false,
        };
        Assert.That(found, Is.True, $"{CToPrettyString(uid)}: missing layer {key}");
        Assert.That(_sprite.TryGetLayer((uid, sprite), index, out var layer, false), Is.True);
        return layer!;
    }

    private RSI Rsi(ResPath path)
    {
        Assert.That(_resources.TryGetResource<RSIResource>(SpriteSystem.TextureRoot / path, out var resource), Is.True, path.ToString());
        return resource!.RSI;
    }

    private static ResPath NativePath(SpriteComponent sprite)
    {
        Assert.That(EnvironmentThemeSystem.NormalizeRsiPath(sprite.BaseRSI), Is.Not.Null);
        return EnvironmentThemeSystem.NormalizeRsiPath(sprite.BaseRSI)!.Value;
    }

    private AirlockThemeRule? AirlockRule(ResPath native)
    {
        return CProtoMan.Index(OldAirlocks).AirlockRules.SingleOrDefault(rule => rule.SourceBodyRsi == native && rule.Prototypes.Count == 0);
    }

    private EnvironmentThemeRule? EnvironmentRule(ResPath native)
    {
        return CProtoMan.Index(OldEnvironment).Rules.SingleOrDefault(rule => rule.SourceRsi == native && rule.Prototypes.Count == 0);
    }

    private void AssertValidLayers(EntityUid uid)
    {
        var sprite = CComp<SpriteComponent>(uid);
        foreach (var layer in sprite.AllLayers)
        {
            if (!layer.RsiState.IsValid)
                continue;
            var rsi = layer.Rsi ?? sprite.BaseRSI;
            Assert.That(rsi, Is.Not.Null, CToPrettyString(uid));
            Assert.That(rsi!.TryGetState(layer.RsiState, out _), Is.True,
                $"{CToPrettyString(uid)}: {rsi.Path}, {layer.RsiState}");
        }
    }

    private void SetDoorState(EntityUid uid, DoorState state)
    {
        _doors.SetState(uid, state);
        _appearance.OnChangeData(uid, CComp<SpriteComponent>(uid));
    }
}
