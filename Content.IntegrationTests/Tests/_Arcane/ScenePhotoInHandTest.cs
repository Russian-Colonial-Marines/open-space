using System.Linq;
using Content.Arcane.Shared.Photography;
using Content.IntegrationTests.Tests.Interaction;
using Content.Server.Verbs;
using Content.Shared.DoAfter;
using Content.Shared.Nutrition;
using Content.Shared.Verbs;
using Robust.Shared.Localization;

namespace Content.IntegrationTests.Tests._Arcane;

public sealed class ScenePhotoInHandTest : InteractionTest
{
    protected override string PlayerPrototype => "MobHuman";

    [TestCase(false)]
    [TestCase(true)]
    public async Task UsingPhotographOpensCardAndOnlyExplicitEatStartsIngestion(bool withImage)
    {
        var photo = ToServer(await PlaceInHands("PhotographBlack"));

        await Server.WaitAssertion(() =>
        {
            if (withImage)
                SEntMan.EnsureComponent<ScenePhotoComponent>(photo).Pixels = new byte[ScenePhotoRules.PixelBytes];

            Assert.That(HandSys.GetActiveItem(SPlayer), Is.EqualTo(photo));
            Assert.That(InteractSys.UseInHandInteraction(SPlayer, photo), Is.True);
            Assert.That(SUiSys.IsUiOpen(photo, ScenePhotoUiKey.Key, SPlayer), Is.True);
            Assert.That(IsEating(), Is.False);

            var eat = SEntMan.System<VerbSystem>().GetLocalVerbs(photo, SPlayer, typeof(AlternativeVerb))
                .Single(verb => verb.Text == Loc.GetString("ingestion-verb-food"));
            Assert.That(eat.Act, Is.Not.Null);
            eat.Act!();
            Assert.That(IsEating(), Is.True);
        });
    }

    private bool IsEating()
        => SEntMan.GetComponent<DoAfterComponent>(SPlayer).DoAfters.Values
            .Any(action => action.Args.Event is EatingDoAfterEvent && !action.Cancelled && !action.Completed);
}
