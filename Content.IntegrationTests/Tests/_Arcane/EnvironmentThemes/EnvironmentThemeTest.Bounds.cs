#nullable enable
using System.Linq;
using Robust.Client.GameObjects;

namespace Content.IntegrationTests.Tests._Arcane.EnvironmentThemes;

public sealed partial class EnvironmentThemeTest
{
    [TestCase("DoubleGlassAirlock")]
    [TestCase("TripleGlassAirlock")]
    [TestCase("DoubleGlassAirlockAssembly")]
    [TestCase("TripleGlassAirlockAssembly")]
    public async Task ResizedAtlasesRefreshCachedSpriteAndLayerBounds(string prototype)
    {
        await Client.WaitAssertion(() =>
        {
            var uid = CSpawn(prototype);
            try
            {
                var sprite = CComp<SpriteComponent>(uid);
                var body = sprite.LayerData.First(layer => layer.RSI == null && layer.Visible && layer.State.IsValid);
                var nativeBounds = _sprite.GetLocalBounds(body);
                _sprite.GetLocalBounds((uid, sprite));

                foreach (var theme in new[] { OldEnvironment, NativeEnvironment })
                {
                    _themes.ApplyTheme(theme.Id);
                    var fresh = CSpawn(prototype);
                    try
                    {
                        var freshSprite = CComp<SpriteComponent>(fresh);
                        var freshBody = freshSprite.LayerData.First(layer => layer.RSI == null && layer.Visible && layer.State.IsValid);
                        var expectedLayerBounds = _sprite.GetLocalBounds(freshBody);
                        if (theme == OldEnvironment)
                            Assert.That(expectedLayerBounds, Is.Not.EqualTo(nativeBounds), "The atlas must actually change the body's geometry.");

                        Assert.That(body.RSI, Is.Null, "A base-RSI change must preserve layer inheritance.");
                        Assert.That(_sprite.GetLocalBounds(body), Is.EqualTo(expectedLayerBounds), $"{prototype}: {theme} layer bounds");
                        Assert.That(_sprite.GetLocalBounds((uid, sprite)), Is.EqualTo(_sprite.GetLocalBounds((fresh, freshSprite))),
                            $"{prototype}: {theme} sprite bounds");
                        Assert.That(_sprite.GetLocalBounds(body), Is.EqualTo(expectedLayerBounds), "Reading cached bounds again must remain valid.");
                    }
                    finally
                    {
                        CEntMan.DeleteEntity(fresh);
                    }
                }
            }
            finally
            {
                CEntMan.DeleteEntity(uid);
            }
        });
    }
}
