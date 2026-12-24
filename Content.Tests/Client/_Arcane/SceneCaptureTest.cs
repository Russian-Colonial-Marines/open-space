using System;
using System.Numerics;
using Content.Arcane.Client.Photography;
using Content.Arcane.Shared.Photography;
using NUnit.Framework;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace Content.Tests.Client._Arcane;

[TestFixture]
public sealed class SceneCaptureTest
{
    [Test]
    public void CropSamplesTheSceneAndBlacksOutPixelsBeyondTheViewport()
    {
        using var scene = new Image<Rgba32>(96, 96, new Rgba32(42, 75, 120));
        scene[13, 9] = new Rgba32(240, 33, 2);

        var full = SceneCaptureSystem.Sample(scene, new Vector2(48, 48), 32);
        var clipped = SceneCaptureSystem.Sample(scene, Vector2.Zero, 32);

        var index = (13 + 9 * 96) * 3;
        Assert.Multiple(() =>
        {
            Assert.That(ScenePhotoRules.ValidImage(full), Is.True);
            Assert.That(ScenePhotoRules.ValidImage(new byte[full.Length + 1]), Is.False);
            Assert.That(full[index], Is.EqualTo(240));
            Assert.That(full[index + 1], Is.EqualTo(33));
            Assert.That(full[index + 2], Is.EqualTo(2));
            Assert.That(clipped[0], Is.Zero);
            Assert.That(clipped[(48 + 48 * 96) * 3], Is.EqualTo(42));
        });
    }

    [Test]
    public void UploadRequiresAnExactSizedPacket()
    {
        const int expected = (ScenePhotoRules.PixelBytes + sizeof(uint)) * 8;
        Assert.Multiple(() =>
        {
            Assert.That(ScenePhotoUploadMessage.IsValidWireLength(expected), Is.True);
            Assert.That(ScenePhotoUploadMessage.IsValidWireLength(expected + 8), Is.False);
            Assert.That(ScenePhotoUploadMessage.IsValidWireLength(expected - 8), Is.False);
            Assert.That(ScenePhotoUploadMessage.IsValidWireLength(-1), Is.False);
        });
    }

    [Test]
    public void HandlingLogKeepsTheOriginalShotReference()
    {
        var id = Guid.NewGuid();
        var pick = $"Picked up photograph [photo 50:{id:N}]";
        var drop = $"Dropped photograph [photo 50:{id:N}]";

        Assert.That(ScenePhotoAuditReference.TryFind(pick, out var round, out var parsed), Is.True);
        Assert.That(round, Is.EqualTo(50));
        Assert.That(parsed, Is.EqualTo(id));
        Assert.That(ScenePhotoAuditReference.TryFind(drop, out _, out parsed), Is.True);
        Assert.That(parsed, Is.EqualTo(id));
        Assert.That(ScenePhotoAuditReference.TryFind(drop + "x", out _, out _), Is.False);
        Assert.That(ScenePhotoAuditReference.TryFind("picked up a normal photograph", out _, out _), Is.False);
    }
}
