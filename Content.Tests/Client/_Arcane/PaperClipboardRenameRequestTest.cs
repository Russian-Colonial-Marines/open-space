using System;
using Content.Arcane.Client.Clipboard;
using NUnit.Framework;

namespace Content.Tests.Client._Arcane;

[TestFixture]
public sealed class PaperClipboardRenameRequestTest
{
    [Test]
    public void ExpiredRequestCanRetryAndIgnoresLateAcknowledgement()
    {
        var request = new PaperClipboardRenameRequest();
        Assert.That(request.TryStart(TimeSpan.Zero, out var first), Is.True);
        Assert.That(request.TryStart(TimeSpan.Zero, out _), Is.False);
        Assert.That(request.TryExpire(TimeSpan.FromSeconds(4)), Is.False);
        Assert.That(request.TryExpire(TimeSpan.FromSeconds(5)), Is.True);

        Assert.That(request.TryStart(TimeSpan.FromSeconds(5), out var second), Is.True);
        Assert.That(second, Is.Not.EqualTo(first));
        Assert.That(request.TryComplete(first), Is.False);
        Assert.That(request.Pending, Is.True);
        Assert.That(request.TryComplete(second), Is.True);
        Assert.That(request.Pending, Is.False);
    }
}
