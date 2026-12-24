using Content.Arcane.Client.PdaMessenger;
using NUnit.Framework;
using Robust.Shared.Maths;

namespace Content.Tests.Client;

[TestFixture]
public sealed class PdaMessengerPortraitClipTest
{
    [Test]
    public void ClipsSuccessivelyAgainstEveryAncestor()
    {
        var portrait = new UIBox2i(0, 0, 32, 32);
        Assert.That(PdaMessengerPortraitControl.IntersectClip(ref portrait, new UIBox2i(0, 10, 32, 30)), Is.True);
        Assert.That(portrait, Is.EqualTo(new UIBox2i(0, 10, 32, 30)));
        Assert.That(PdaMessengerPortraitControl.IntersectClip(ref portrait, new UIBox2i(8, 24, 28, 36)), Is.True);
        Assert.That(portrait, Is.EqualTo(new UIBox2i(8, 24, 28, 30)));
        Assert.That(PdaMessengerPortraitControl.IntersectClip(ref portrait, new UIBox2i(0, 0, 32, 24)), Is.False);
    }

    [Test]
    public void AScrolledOutRowDoesNotIntersectTheViewport()
    {
        var portrait = new UIBox2i(0, 80, 32, 112);
        Assert.That(PdaMessengerPortraitControl.IntersectClip(ref portrait, new UIBox2i(0, 0, 260, 64)), Is.False);
    }
}
