using Content.Arcane.Server.Forensics;
using Content.Shared._Arcane.Forensics;

namespace Content.IntegrationTests.Tests._Arcane;

[TestFixture]
public sealed class ForensicReferenceTest
{
    [Test]
    public void ReferenceFingerprintsMatchEitherHandWithoutTurningAFragmentIntoAFullMatch()
    {
        const string reference = "1A223456789ABCDEF123456789ABCDEF";
        var left = HandFingerprint.OrganicCode(reference, "left");
        var right = HandFingerprint.OrganicCode(reference, "right");
        var fragment = HandFingerprint.Mask(right, 2);
        Assert.That(ArcaneForensicHistorySystem.CompareReference(reference, new[] { left }),
            Is.EqualTo(ArcaneForensicHistorySystem.ReferenceMatch.Exact));
        Assert.That(ArcaneForensicHistorySystem.CompareReference(reference, new[] { right }),
            Is.EqualTo(ArcaneForensicHistorySystem.ReferenceMatch.Exact));
        Assert.That(ArcaneForensicHistorySystem.CompareReference(reference, new[] { fragment }),
            Is.EqualTo(ArcaneForensicHistorySystem.ReferenceMatch.CompatibleFragment));
        Assert.That(ArcaneForensicHistorySystem.CompareReference(fragment, new[] { right }),
            Is.EqualTo(ArcaneForensicHistorySystem.ReferenceMatch.None));
    }
}
