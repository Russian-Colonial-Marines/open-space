using Content.Arcane.Shared.Paint;
using Content.Shared.CartridgeLoader;
using Robust.Shared.Serialization;

namespace Content.Arcane.Shared.NanoGallery;

[Serializable, NetSerializable]
public enum PdaMediaSourceKind : byte
{
    Photo,
    Canvas,
    Board,
}

/// <summary>
/// Compact gallery metadata; pixel data is requested separately.
/// </summary>
/// <remarks>The title is authored text, or empty for a client-localized untitled label.</remarks>
[Serializable, NetSerializable]
public sealed record PdaMediaEntry(Guid ImageId, string Title, PdaMediaSourceKind SourceKind,
    int Width, int Height, TimeSpan SavedAt, DateTime? SavedOn = null);

/// <summary>
/// Bounded image with either an indexed palette or interleaved RGB bytes.
/// </summary>
[Serializable, NetSerializable]
public sealed record PdaMediaImage(int Width, int Height, Color[]? Palette, byte[] Pixels)
{
    public const int MaxSide = 128;

    public bool IsValid()
    {
        if (Width is < 1 or > MaxSide || Height is < 1 or > MaxSide)
            return false;

        if (Palette == null)
            return Pixels.Length == Width * Height * 3;

        if (Palette.Length is < 1 or > PaintImage.MaxPaletteSize || Pixels.Length != Width * Height)
            return false;

        foreach (var pixel in Pixels)
        {
            if (pixel >= Palette.Length)
                return false;
        }

        return true;
    }

    /// <summary>
    /// Snapshots a canvas at a bounded size using nearest-neighbor sampling.
    /// </summary>
    public static PdaMediaImage? FromPaint(PaintImage paint)
    {
        if (!paint.IsValid())
            return null;

        var longestSide = Math.Max(paint.Width, paint.Height);
        var width = Math.Max(1, paint.Width * MaxSide / Math.Max(MaxSide, longestSide));
        var height = Math.Max(1, paint.Height * MaxSide / Math.Max(MaxSide, longestSide));
        var pixels = new byte[width * height];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
                pixels[y * width + x] = paint.Pixels[(y * paint.Height / height) * paint.Width + x * paint.Width / width];
        }

        return new PdaMediaImage(width, height, paint.Palette.ToArray(), pixels);
    }
}

[Serializable, NetSerializable]
public sealed class PdaMediaImageRequest(Guid imageId) : CartridgeMessageEvent
{
    public readonly Guid ImageId = imageId;
}

[Serializable, NetSerializable]
public sealed class PdaMediaImageMessage(Guid imageId, PdaMediaImage image) : BoundUserInterfaceMessage
{
    public readonly Guid ImageId = imageId;
    public readonly PdaMediaImage Image = image;
}
