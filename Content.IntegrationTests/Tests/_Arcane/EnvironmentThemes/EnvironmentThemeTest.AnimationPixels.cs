#nullable enable
using System.Collections.Generic;
using System.Linq;
using Content.Client.Sprites;
using Content.Shared.Doors.Components;
using Robust.Client.Animations;
using Robust.Client.GameObjects;
using Robust.Shared.GameObjects;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests._Arcane.EnvironmentThemes;

public sealed partial class EnvironmentThemeTest
{
    [Test]
    public async Task AllThemedAirlockClipsFinishWithinNativeAnimationWindows()
    {
        await Client.WaitAssertion(() =>
        {
            var sources = CProtoMan.Index(OldAirlocks).AirlockRules.Select(rule => rule.SourceBodyRsi).ToHashSet();
            var entities = new List<EntityUid>();
            var checkedDoors = 0;
            try
            {
                foreach (var prototype in CProtoMan.EnumeratePrototypes<EntityPrototype>())
                {
                    if (prototype.Abstract || !prototype.TryComp<SpriteComponent>(out _, CEntMan.ComponentFactory)
                        || PrototypeSpriteHelpers.GetBaseRsiPath(CProtoMan, prototype) is not { } native || !sources.Contains(native))
                        continue;
                    entities.Add(CSpawn(prototype.ID));
                }

                _themes.ApplyTheme(OldEnvironment.Id);
                foreach (var uid in entities)
                {
                    if (!CEntMan.TryGetComponent<DoorComponent>(uid, out var door))
                        continue;
                    checkedDoors++;
                    foreach (var opening in new[] { true, false })
                    {
                        var animation = (Animation) (opening ? door.OpeningAnimation : door.ClosingAnimation);
                        var name = opening ? door.OpeningSpriteState : door.ClosingSpriteState;
                        var body = Layer(uid, DoorVisualLayers.Base);
                        Assert.That(body.ActualRsi!.TryGetState(name, out var state), Is.True);
                        var duration = NativePath(CComp<SpriteComponent>(uid)).ToString().EndsWith("/triple_glass_airlock.rsi") ? 0.68 : 0.6;
                        Assert.That(state!.AnimationLength, Is.EqualTo(duration).Within(0.00001));
                        Assert.That(state.AnimationLength, Is.LessThanOrEqualTo(animation.Length.TotalSeconds + 0.00001),
                            $"{CToPrettyString(uid)}/{name}: the complete RSI must fit the native animation window.");
                    }
                }
                Assert.That(checkedDoors, Is.GreaterThan(0));
            }
            finally
            {
                _themes.ApplyTheme(NativeEnvironment.Id);
                foreach (var uid in entities)
                    CEntMan.DeleteEntity(uid);
            }
        });
    }
}
