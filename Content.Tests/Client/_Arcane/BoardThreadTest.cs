using System.Numerics;
using Content.Arcane.Client.DetectiveBoard;
using NUnit.Framework;

namespace Content.Tests.Client._Arcane;

[TestFixture]
public sealed class BoardThreadTest
{
    [TestCase(0.75f)]
    [TestCase(1f)]
    [TestCase(2f)]
    public void PointerFollowsTheSagNotTheStraightChord(float scale)
    {
        var a = new Vector2(30, 20) * scale;
        var b = new Vector2(630, 20) * scale;
        var thread = new BoardThread(a, b, scale);
        var middle = (a + b) / 2;
        var sag = middle + new Vector2(0, 28 * scale);
        Assert.Multiple(() =>
        {
            Assert.That(thread.DistanceSquared(a), Is.Zero);
            Assert.That(thread.DistanceSquared(b), Is.Zero);
            Assert.That(thread.DistanceSquared(sag), Is.LessThan(1f));
            Assert.That(thread.DistanceSquared(middle), Is.GreaterThan(36 * scale * scale));
            Assert.That(thread.Segments, Is.LessThanOrEqualTo(BoardThread.MaxSegments));
        });
    }

    [Test]
    public void OverlappingPinsAndVerticalThreadsHaveFiniteDistances()
    {
        var point = new Vector2(7, 0);
        Assert.That(new BoardThread(point, point, 1).DistanceSquared(Vector2.Zero), Is.EqualTo(49));
        var vertical = new BoardThread(point, point + Vector2.UnitY * 300, 1);
        Assert.That(vertical.DistanceSquared(new Vector2(7, 100)), Is.LessThan(0.001f));
    }
}
