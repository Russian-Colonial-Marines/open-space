#nullable enable
using System.Linq;
using Content.Arcane.Client.EnvironmentThemes;
using Content.Client.Damage;
using Content.Shared.Damage;
using Content.Shared.Damage.Prototypes;
using Content.Shared.Damage.Systems;
using Robust.Client.GameObjects;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests._Arcane.EnvironmentThemes;

public sealed partial class EnvironmentThemeTest
{
    private static readonly ProtoId<DamageTypePrototype> BluntDamageType = "Blunt";

    [TestCase("WindowDirectionalCorner")]
    [TestCase("WindowFrostedDirectionalCorner")]
    [TestCase("WindowReinforcedDirectionalCorner")]
    [TestCase("PlasmaWindowDirectionalCorner")]
    [TestCase("PlasmaReinforcedWindowDirectionalCorner")]
    [TestCase("UraniumWindowDirectionalCorner")]
    [TestCase("UraniumReinforcedWindowDirectionalCorner")]
    public async Task CornerWindowCracksFollowThemesAfterDamageAndOverlayRecreation(string prototype)
    {
        await Client.WaitAssertion(() =>
        {
            var uid = CSpawn(prototype);
            var sprite = CComp<SpriteComponent>(uid);
            var body = sprite.BaseRSI;
            var visuals = CComp<DamageVisualsComponent>(uid);
            var key = visuals.TopMostLayerKey;
            var native = Layer(uid, key).RSI;
            Assert.That(native, Is.Not.Null);
            var source = EnvironmentThemeSystem.NormalizeRsiPath(native)!.Value;
            var target = Rsi(EnvironmentRule(source)!.TargetRsi);
            var damage = CEntMan.System<DamageableSystem>();
            var blunt = CProtoMan.Index(BluntDamageType);
            var firstThreshold = visuals.Thresholds[1];
            var secondThreshold = visuals.Thresholds[2];
            var lastThreshold = visuals.Thresholds[3];
            damage.SetDamage(uid, new DamageSpecifier(blunt, firstThreshold * visuals.Divisor));
            _appearance.OnChangeData(uid, sprite);
            Assert.That(Layer(uid, key).Visible, Is.True);
            Assert.That(Layer(uid, key).State.Name, Is.EqualTo($"DamageOverlay_{firstThreshold}"));

            _themes.ApplyTheme(OldEnvironment.Id);
            var themed = Layer(uid, key);
            Assert.That(themed.RSI, Is.SameAs(target));
            Assert.That(themed.State.Name, Is.EqualTo($"DamageOverlay_{firstThreshold}"));
            Assert.That(sprite.BaseRSI, Is.SameAs(body), "The corner-window body is intentionally unchanged.");

            var extra = _sprite.AddBlankLayer((uid, sprite), sprite.AllLayers.Count());
            damage.SetDamage(uid, new DamageSpecifier(blunt, secondThreshold * visuals.Divisor));
            _appearance.OnChangeData(uid, sprite);
            Assert.That(Layer(uid, key), Is.Not.SameAs(themed), "DamageVisuals must have recreated the overlay above the extra layer.");
            Assert.That(Layer(uid, key).RSI, Is.SameAs(target));
            Assert.That(Layer(uid, key).State.Name, Is.EqualTo($"DamageOverlay_{secondThreshold}"));
            Assert.That(Layer(uid, key).Visible, Is.True);
            Assert.That(CComp<EnvironmentThemeBaselineComponent>(uid).OriginalKeyedLayerRsis[key], Is.SameAs(native));
            var index = sprite.AllLayers.ToList().IndexOf(extra);
            Assert.That(index, Is.GreaterThanOrEqualTo(0));
            _sprite.RemoveLayer((uid, sprite), index);

            _themes.ApplyTheme("EnvironmentThemeSparseTest");
            Assert.That(Layer(uid, key).RSI, Is.SameAs(native));
            _themes.ApplyTheme(OldEnvironment.Id);
            var preview = CSpawn(prototype);
            var previewSprite = CComp<SpriteComponent>(preview);
            Assert.That(Layer(preview, key).RSI, Is.SameAs(target), "Nullspace previews must be themed before Spawn returns.");
            damage.SetDamage(preview, new DamageSpecifier(blunt, lastThreshold * visuals.Divisor));
            _appearance.OnChangeData(preview, previewSprite);
            Assert.That(Layer(preview, key).RSI, Is.SameAs(target));
            Assert.That(Layer(preview, key).State.Name, Is.EqualTo($"DamageOverlay_{lastThreshold}"));
            _themes.ApplyTheme(NativeEnvironment.Id);
            Assert.That(Layer(uid, key).RSI, Is.SameAs(native));
            Assert.That(Layer(preview, key).RSI, Is.SameAs(native));
            Assert.That(Layer(preview, key).Visible, Is.True);
            Assert.That(Layer(preview, key).State.Name, Is.EqualTo($"DamageOverlay_{lastThreshold}"));
            Assert.That(sprite.BaseRSI, Is.SameAs(body));
            AssertValidLayers(uid);
            AssertValidLayers(preview);
            CEntMan.DeleteEntity(uid);
            CEntMan.DeleteEntity(preview);
        });
    }
}
