#nullable enable
using Content.Client.IconSmoothing;
using Robust.Client.GameObjects;

namespace Content.IntegrationTests.Tests._Arcane.EnvironmentThemes;

public sealed partial class EnvironmentThemeTest
{
    [Test]
    public async Task ImmediateSmoothingReplacementCancelsStaleWorkAndAllowsLaterInvalidation()
    {
        await Client.WaitAssertion(() =>
        {
            _themes.ApplyTheme(OldEnvironment.Id);
            var uid = CSpawn("WallSolid");
            var sprite = CComp<SpriteComponent>(uid);
            var smooth = CComp<IconSmoothComponent>(uid);
            var states = IconSmoothSystem.CloneSmoothingStates(smooth.States);
            Assert.That(_smoothing.TryReplaceSmoothingStates((uid, smooth, sprite), states, recalculateNow: false), Is.True);
            Assert.That(_smoothing.TryReplaceSmoothingStates((uid, smooth, sprite), states), Is.True);
            var corner = Layer(uid, "cornerSouthEast");
            var calculated = corner.State;
            var sentinel = calculated.Name == "solid0" ? "solid1" : "solid0";
            _sprite.LayerSetRsiState((uid, sprite), "cornerSouthEast", sentinel);

            _smoothing.FrameUpdate(0f);
            Assert.That(corner.State.Name, Is.EqualTo(sentinel), "Cancelled queued work must not repaint the sprite.");

            Assert.That(_smoothing.TryReplaceSmoothingStates((uid, smooth, sprite), states, recalculateNow: false), Is.True);
            _smoothing.FrameUpdate(0f);
            Assert.That(corner.State, Is.EqualTo(calculated), "A later invalidation must still be processed.");
        });
    }
}
