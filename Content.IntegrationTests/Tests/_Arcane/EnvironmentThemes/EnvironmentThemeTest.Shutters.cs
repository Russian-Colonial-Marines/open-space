#nullable enable
using System.Collections.Generic;
using System.Linq;
using Content.Shared.Doors.Components;
using Robust.Client.Animations;
using Robust.Client.GameObjects;

namespace Content.IntegrationTests.Tests._Arcane.EnvironmentThemes;

public sealed partial class EnvironmentThemeTest
{
    [TestCase("ShuttersNormal", true)]
    [TestCase("ShuttersNormal", false)]
    [TestCase("ShuttersWindow", true)]
    [TestCase("ShuttersWindow", false)]
    [TestCase("ShuttersRadiation", true)]
    [TestCase("ShuttersRadiation", false)]
    [TestCase("BlastDoor", true)]
    [TestCase("BlastDoor", false)]
    [TestCase("BlastDoorXenoborg", true)]
    [TestCase("BlastDoorXenoborg", false)]
    [TestCase("BlastDoorXeno", true)]
    [TestCase("BlastDoorXeno", false)]
    public async Task ShutterTransitionsReachEveryFrameWithinTheNativeAnimationWindow(string prototype, bool opening)
    {
        await Client.WaitAssertion(() =>
        {
            var uid = CSpawn(prototype);
            var door = CComp<DoorComponent>(uid);
            var animation = (Animation) (opening ? door.OpeningAnimation : door.ClosingAnimation);
            var nativeWindow = animation.Length;
            var physical = (door.OpenTimeOne, door.OpenTimeTwo, door.CloseTimeOne, door.CloseTimeTwo);
            _themes.ApplyTheme(OldEnvironment.Id);
            SetDoorState(uid, opening ? DoorState.Opening : DoorState.Closing);
            var body = Layer(uid, DoorVisualLayers.Base);
            Assert.That(body.ActualRsi!.TryGetState(body.State, out var clip), Is.True);
            var seen = new HashSet<int> { body.AnimationFrame };
            const int steps = 240;
            for (var i = 1; i < steps; i++)
            {
                _animations.FrameUpdate((float) nativeWindow.TotalSeconds / steps);
                seen.Add(body.AnimationFrame);
            }

            Assert.That(seen, Is.EquivalentTo(Enumerable.Range(0, clip!.DelayCount)),
                $"{prototype}: the native animation must not truncate the RSI before its final frame.");
            Assert.That(body.AnimationFrame, Is.EqualTo(clip.DelayCount - 1));
            Assert.That(animation.Length, Is.EqualTo(nativeWindow));
            Assert.That((door.OpenTimeOne, door.OpenTimeTwo, door.CloseTimeOne, door.CloseTimeTwo), Is.EqualTo(physical));
        });
    }
}
