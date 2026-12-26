using System;
using System.IO;
using System.Security.Cryptography;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace Content.IntegrationTests.Tests._Arcane.EnvironmentThemes;

[TestFixture]
public sealed class HistoricalAirlockArtTest
{
    [Test]
    public void DockingLeafKeyframesMatchPinnedSource()
    {
        // Concatenated RGBA of the eight original frames from Old Arcane fccc709a1ee4.
        int[] opening = [0, 2, 5, 7, 9, 11, 13, 15];
        int[] closing = [0, 2, 4, 6, 8, 10, 13, 15];
        foreach (var (atlas, openingHash, closingHash) in new[]
                 {
                     ("Glass/shuttle-base", "C58DECA81389BE5136BEC128BC26D7CF810553D2EFC4757F472563E5547CF61A", "0A74CC6CFADC073DFFB2F671D2BC86A6675BD7A1CF9353D8FA71EB9346E514F9"),
                     ("Glass/shuttle-syndicate", "0E84C6686C1F4A7BA4C5355586E63B59668D93BD55AF6C26ED10F80F14B9FFD2", "B08BD711BEEDC5EEA33F67F1C1689578785952CCE81D73E2D5B92540DABF8A31"),
                     ("Standard/shuttle-base", "7239F9B8EECF105B2EEA45D736ACDEE7895E4E3F775198BD75183F1E0AD03473", "9900F36AE66305A9B4566FB2566B6C6EFD906CA91C43225061CF6613C02A7544"),
                     ("Standard/shuttle-syndicate", "B77FCB683852FF4E3D1E4BD7FB887F1DAE5D132056B8004FBE22992B5AC59BE4", "BA6ED2760AAD0AC71F9C74C1B0AC203B74A6109EF4A6688CDFDC6ED6DF545BC2"),
                     ("Standard/shuttle-xenoborg", "89122AB9D464B518F955CE4453985B406B5FB84FF95F814696202599DB472EC3", "0D67C34342BD1D810366AF17004D5878FF3DEA0957493B31889623D229C2A7E4"),
                 })
        {
            AssertKeyframes(atlas, "opening", opening, openingHash);
            AssertKeyframes(atlas, "closing", closing, closingHash);
        }
    }

    private static void AssertKeyframes(string atlas, string state, int[] indices, string expected)
    {
        const int frameSize = 32;
        using var image = Image.Load<Rgba32>(AssetPath(atlas, state));
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var columns = image.Width / frameSize;
        var row = new byte[frameSize * 4];
        foreach (var index in indices)
        {
            for (var y = 0; y < frameSize; y++)
            {
                for (var x = 0; x < frameSize; x++)
                {
                    var pixel = image[index % columns * frameSize + x, index / columns * frameSize + y];
                    row[x * 4] = pixel.R;
                    row[x * 4 + 1] = pixel.G;
                    row[x * 4 + 2] = pixel.B;
                    row[x * 4 + 3] = pixel.A;
                }
                hash.AppendData(row);
            }
        }
        Assert.That(Convert.ToHexString(hash.GetHashAndReset()), Is.EqualTo(expected),
            $"{atlas}/{state}: original keyframes changed");
    }

    [Test]
    public void MovingLeafDecorationRetainsItsClosedPosePixels()
    {
        int[] opening = [0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 11, 12];
        int[] closing = [12, 12, 11, 10, 9, 8, 7, 6, 5, 4, 3, 2, 1, 0];
        foreach (var atlas in new[] { "Standard/airlock-base", "Standard/centcomm-base", "Standard/syndicate-base" })
        {
            using var closed = Image.Load<Rgba32>(AssetPath(atlas, "closed"));
            AssertDecoration(atlas, "opening", opening, closed);
            AssertDecoration(atlas, "closing", closing, closed);
        }
    }

    private static void AssertDecoration(string atlas, string state, int[] offsets, Image<Rgba32> closed)
    {
        using var moving = Image.Load<Rgba32>(AssetPath(atlas, state));
        var columns = moving.Width / closed.Width;
        for (var frame = 0; frame < offsets.Length; frame++)
        {
            for (var y = 5; y <= 15; y++)
            {
                for (var x = 4; x <= 13; x++)
                {
                    var targetX = x - offsets[frame];
                    if (targetX < 2) // The stationary jamb occludes the retracted decoration.
                        continue;
                    var expected = closed[x, y];
                    var actual = moving[frame % columns * closed.Width + targetX, frame / columns * closed.Height + y];
                    if (!actual.Equals(expected))
                        Assert.Fail($"{atlas}/{state}: frame {frame}, decoration pixel ({x}, {y}): expected {expected}, got {actual}");
                }
            }
        }
    }

    [Test]
    public void GlassFacadesRetainTheirDistinctHistoricalPngBytes()
    {
        foreach (var (atlas, expected) in new[]
                 {
                     ("airlock-base", "A8CC7A9C10F22ADC1515576A3A3485AFCA2FFA947031EE01B13A5D9CD09667DE"),
                     ("standard-base", "BAC3219B8E33F44A48174A67EC00A162A6D5148F656EE6DC877AA0B35F2A1AAE"),
                 })
        {
            using var stream = File.OpenRead(AssetPath($"Glass/{atlas}", "closed"));
            Assert.That(Convert.ToHexString(SHA256.HashData(stream)), Is.EqualTo(expected), atlas);
        }
    }

    private static string AssetPath(string atlas, string state)
    {
        return GameDataScrounger.GetContentPathOnDisk($"/Textures/_Arcane/EnvironmentThemes/Old/Doors/Airlocks/{atlas}.rsi/{state}.png");
    }
}
