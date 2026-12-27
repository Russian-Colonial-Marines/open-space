using System;
using System.IO;
using Content.OpenSpace.Client.ImageVisuals;
using NUnit.Framework;
using Robust.Shared.Maths;
using Robust.Shared.Utility;

namespace Content.Tests._OpenSpace;

[TestFixture]
public sealed class ImageVisualsTest
{
    // Three-by-two solid swatches encoded with libwebp, independent of the runtime decoder.
    private const string Lossy = "UklGRjoAAABXRUJQVlA4IC4AAADQAQCdASoDAAIAAUAmJaACdLoB+AADsAD+8dyP/iQvwpr4U1/xIX/xDPR6lwAA";
    private const string Lossless = "UklGRh4AAABXRUJQVlA4TBEAAAAvAkAAEAfQi/b1v4CBiOh/AAA=";
    private const string WithAlpha = "UklGRlwAAABXRUJQVlA4WAoAAAAQAAAAAgAAAQAAQUxQSAcAAAAAgICAgICAAFZQOCAuAAAA0AEAnQEqAwACAAFAJiWgAnS6AfgAA7AA/vHcj/4kL8Ka+FNf8SF/8Qz0epcAAA==";
    private const string Animated = "UklGRrwAAABXRUJQVlA4WAoAAAASAAAAAgAAAQAAQU5JTQYAAAAAAAAAAABBTk1GWAAAAAAAAAAAAAIAAAEAAAAAAAJBTFBIBwAAAACAgICAgIAAVlA4IDAAAAAwAQCdASoDAAIAAUAmJaAAA3AA/vHcj//8SF//wpr//Cmv+JC///EOf1t/3KZgAABBTk1GMAAAAAAAAAAAAAIAAAEAAAAAAABWUDggGAAAADQBAJ0BKgMAAgAAACYlpAADcAD+/TZoAA==";
    private static readonly ImageVisualsLimits Limits = new(1024, 3, 2, 6, 24);

    [TestCase(Lossy, 255)]
    [TestCase(Lossless, 128)]
    [TestCase(WithAlpha, 128)]
    public void DecodesOnlyOneFrameAtItsOriginalSize(string data, int alpha)
    {
        var bytes = Convert.FromBase64String(data);
        Assert.That(StaticWebP.Inspect(bytes, Limits, out var size), Is.EqualTo(ImageVisualsError.None));
        Assert.That(size, Is.EqualTo(new Vector2i(3, 2)));
        var result = StaticWebP.Decode(bytes, Limits);
        Assert.That(result.Error, Is.EqualTo(ImageVisualsError.None));
        using var image = result.Image!;
        Assert.That(image.Frames.Count, Is.EqualTo(1));
        Assert.That(image[0, 0].A, Is.EqualTo(alpha));
    }

    [TestCase("/Textures/_OpenSpace/art.WeBp", ImageVisualsError.None)]
    [TestCase("/Uploaded/Ивент 1/map.webp", ImageVisualsError.None)]
    [TestCase("/Textures/test.webp.png", ImageVisualsError.Format)]
    [TestCase("/Uploaded/a.jpg", ImageVisualsError.Format)]
    [TestCase("/Uploaded/a.svg", ImageVisualsError.Format)]
    [TestCase("/Textures/test.webp/../other.webp", ImageVisualsError.Path)]
    [TestCase("/Textures/.. /other.webp", ImageVisualsError.Path)]
    [TestCase("/Uploaded/./test.webp", ImageVisualsError.Path)]
    [TestCase("/Uploaded/%2e%2e/test.webp", ImageVisualsError.Path)]
    [TestCase("/Textures//test.webp", ImageVisualsError.Path)]
    [TestCase("/Uploaded/test:stream.webp", ImageVisualsError.Path)]
    [TestCase("C:/tmp/test.webp", ImageVisualsError.Path)]
    [TestCase("https://example.org/a.webp", ImageVisualsError.Path)]
    [TestCase("relative.webp", ImageVisualsError.Path)]
    [TestCase("/etc/config.webp", ImageVisualsError.Path)]
    [TestCase("", ImageVisualsError.Path)]
    public void RestrictsPaths(string path, ImageVisualsError error)
    {
        Assert.That(StaticWebP.CheckPath(new ResPath(path)), Is.EqualTo(error));
    }

    [TestCase(Animated)]
    [TestCase("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=")]
    [TestCase("/9j/4AAQSkZJRgABAQAAAQABAAA=")]
    [TestCase("R0lGODlhAQABAIAAAAAAAP///ywAAAAAAQABAAACAUwAOw==")]
    [TestCase("PHN2ZyB3aWR0aD0iMSIvPg==")]
    [TestCase("")]
    public void RejectsDisguisedFiles(string data)
    {
        Assert.That(StaticWebP.CheckPath(new ResPath("/Uploaded/image.webp")), Is.EqualTo(ImageVisualsError.None));
        var bytes = Convert.FromBase64String(data);
        Assert.That(StaticWebP.Inspect(bytes, Limits, out _), Is.EqualTo(ImageVisualsError.Format));
        Assert.That(StaticWebP.Decode(bytes, Limits).Image, Is.Null);
    }

    [Test]
    public void ChecksEveryFrameHeaderBeforeDecoding()
    {
        var bytes = Convert.FromBase64String(WithAlpha);
        bytes[24] = 0xff;
        Assert.That(StaticWebP.Inspect(bytes, Limits, out _), Is.EqualTo(ImageVisualsError.Dimensions));
        bytes[24] = 1;
        Assert.That(StaticWebP.Inspect(bytes, Limits, out _), Is.EqualTo(ImageVisualsError.Corrupt));
        bytes[24] = 2;
        bytes[62] = 255;
        Assert.That(StaticWebP.Inspect(bytes, Limits, out _), Is.EqualTo(ImageVisualsError.Dimensions));
    }

    [Test]
    public void RejectsBadFramingAndDamagedPayload()
    {
        var bytes = Convert.FromBase64String(Lossless);
        for (var i = 0; i < bytes.Length; i++)
            Assert.That(StaticWebP.Inspect(bytes.AsSpan(0, i), Limits, out _), Is.Not.EqualTo(ImageVisualsError.None));

        bytes[19] = 255;
        Assert.That(StaticWebP.Inspect(bytes, Limits, out _), Is.EqualTo(ImageVisualsError.Corrupt));
        bytes = Convert.FromBase64String(Lossy);
        bytes[23] = 0;
        Assert.That(StaticWebP.Inspect(bytes, Limits, out _), Is.EqualTo(ImageVisualsError.Corrupt));
        bytes = Convert.FromBase64String(Lossless);
        Array.Fill(bytes, (byte) 255, 25, 12);
        Assert.Catch<Exception>(() => StaticWebP.Decode(bytes, Limits));
    }

    [Test]
    public void AppliesIndependentBudgets()
    {
        var bytes = Convert.FromBase64String(Lossless);
        foreach (var limits in new[] { Limits with { Pixels = 5 }, Limits with { DecodedBytes = 23 },
                     Limits with { Width = 2 }, Limits with { Height = 1 } })
            Assert.That(StaticWebP.Inspect(bytes, limits, out _), Is.EqualTo(ImageVisualsError.Dimensions));

        Assert.That(StaticWebP.Inspect(bytes, Limits with { FileBytes = bytes.Length - 1 }, out _),
            Is.EqualTo(ImageVisualsError.FileSize));
        Assert.That(StaticWebP.Read(null, 10, out _), Is.EqualTo(ImageVisualsError.Missing));
        using var stream = new MemoryStream(bytes);
        Assert.That(StaticWebP.Read(stream, bytes.Length - 1, out _), Is.EqualTo(ImageVisualsError.FileSize));
        Assert.That(stream.Position, Is.Zero);
        Assert.That(StaticWebP.Read(stream, bytes.Length, out var copy), Is.EqualTo(ImageVisualsError.None));
        Assert.That(copy, Is.EqualTo(bytes));
    }
}
