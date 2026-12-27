using System.Buffers.Binary;
using System.IO;
using SixLabors.ImageSharp.PixelFormats;
using Image = SixLabors.ImageSharp.Image;

namespace Content.OpenSpace.Client.ImageVisuals;

public enum ImageVisualsError : byte
{
    None,
    Path,
    Format,
    Missing,
    FileSize,
    Dimensions,
    Corrupt,
    Busy,
}

/// <summary>
/// Validates WebP framing before passing the very same bytes to the engine's ImageSharp decoder.
/// Image.Identify and format-specific decoder APIs are unavailable in the client sandbox.
/// </summary>
public static class StaticWebP
{
    /// <summary>
    /// Accept only canonical paths in the two VFS roots used for artwork and GM uploads.
    /// </summary>
    public static ImageVisualsError CheckPath(ResPath path)
    {
        var value = path.CanonPath;
        if (string.IsNullOrEmpty(value) || value.Length > 512 ||
            !(value.StartsWith("/Textures/", StringComparison.Ordinal) ||
              value.StartsWith("/Uploaded/", StringComparison.Ordinal)) ||
            !ResPath.IsValidPath(value) || path.Clean() != path)
            return ImageVisualsError.Path;

        foreach (var c in value)
        {
            if (!char.IsLetterOrDigit(c) && c is not ('/' or '_' or '-' or '.' or ' '))
                return ImageVisualsError.Path;
        }

        foreach (var segment in value[1..].Split('/'))
        {
            if (segment.EndsWith(' ') || segment.EndsWith('.'))
                return ImageVisualsError.Path;
        }

        return path.Extension.Equals("webp", StringComparison.OrdinalIgnoreCase)
            ? ImageVisualsError.None
            : ImageVisualsError.Format;
    }

    /// <summary>
    /// Read at most one byte past the limit, including for non-seekable package streams.
    /// </summary>
    public static ImageVisualsError Read(Stream? stream, int limit, out byte[] bytes)
    {
        bytes = [];
        if (stream == null)
            return ImageVisualsError.Missing;

        if (stream.CanSeek)
        {
            var length = stream.Length - stream.Position;
            if (length < 0)
                return ImageVisualsError.Corrupt;
            if (length > limit)
                return ImageVisualsError.FileSize;

            bytes = new byte[(int) length];
            stream.ReadExactly(bytes);
            return stream.ReadByte() == -1 ? ImageVisualsError.None : ImageVisualsError.Corrupt;
        }

        using var buffer = new MemoryStream();
        var block = new byte[16384];
        while (buffer.Length <= limit)
        {
            var count = stream.Read(block, 0, Math.Min(block.Length, limit + 1 - (int) buffer.Length));
            if (count == 0)
            {
                bytes = buffer.ToArray();
                return ImageVisualsError.None;
            }

            buffer.Write(block, 0, count);
        }

        return ImageVisualsError.FileSize;
    }

    /// <summary>
    /// Reject animation, truncated chunks, conflicting canvas and frame sizes, and multiple images.
    /// Both VP8 and VP8L carry their own dimensions even inside a VP8X container.
    /// </summary>
    public static ImageVisualsError Inspect(ReadOnlySpan<byte> data, ImageVisualsLimits limits, out Vector2i size)
    {
        size = default;
        if (data.Length > limits.FileBytes)
            return ImageVisualsError.FileSize;
        if (data.Length < 12 || !IsTag(data[..4], "RIFF") || !IsTag(data[8..12], "WEBP"))
            return ImageVisualsError.Format;
        if (BinaryPrimitives.ReadUInt32LittleEndian(data[4..]) != data.Length - 8)
            return ImageVisualsError.Corrupt;

        var extended = false;
        var alpha = false;
        var hasAlphaFlag = false;
        var canvas = Vector2i.Zero;
        var first = true;
        data = data[12..];
        while (!data.IsEmpty)
        {
            if (data.Length < 8)
                return ImageVisualsError.Corrupt;

            var type = data[..4];
            var length = BinaryPrimitives.ReadUInt32LittleEndian(data[4..]);
            data = data[8..];
            if (length > data.Length || length + (length & 1) > data.Length)
                return ImageVisualsError.Corrupt;

            var chunk = data[..(int) length];
            data = data[(int) length..];
            if ((length & 1) != 0)
            {
                if (data[0] != 0)
                    return ImageVisualsError.Corrupt;
                data = data[1..];
            }

            if (IsTag(type, "ANIM") || IsTag(type, "ANMF"))
                return ImageVisualsError.Format;

            if (IsTag(type, "VP8X"))
            {
                if (!first || length != 10)
                    return ImageVisualsError.Corrupt;
                if ((chunk[0] & 2) != 0)
                    return ImageVisualsError.Format;
                if ((chunk[0] & 0xc1) != 0 || Read24(chunk[1..]) != 0)
                    return ImageVisualsError.Corrupt;

                hasAlphaFlag = (chunk[0] & 0x10) != 0;
                extended = true;
                canvas = new Vector2i(1 + Read24(chunk[4..]), 1 + Read24(chunk[7..]));
                if (!limits.Allows(canvas))
                    return ImageVisualsError.Dimensions;
            }
            else if (IsTag(type, "ALPH"))
            {
                if (!hasAlphaFlag || alpha || size != default || length < 2 ||
                    (chunk[0] & 0xc2) != 0 || (chunk[0] & 0x30) > 0x10)
                    return ImageVisualsError.Corrupt;
                if ((chunk[0] & 1) == 0 && length != 1 + canvas.X * canvas.Y)
                    return ImageVisualsError.Corrupt;
                alpha = true;
            }
            else if (IsTag(type, "VP8 ") || IsTag(type, "VP8L"))
            {
                var lossless = type[3] == 'L';
                if (size != default || (!lossless && hasAlphaFlag != alpha) ||
                    !TryReadFrame(chunk, lossless, alpha, out size))
                    return ImageVisualsError.Corrupt;
                if (!limits.Allows(size))
                    return ImageVisualsError.Dimensions;
                if (extended && canvas != size)
                    return ImageVisualsError.Corrupt;
            }
            else if (!extended || !(IsTag(type, "ICCP") || IsTag(type, "EXIF") ||
                                    IsTag(type, "XMP ")))
            {
                return ImageVisualsError.Format;
            }

            first = false;
        }

        return size == default ? ImageVisualsError.Corrupt : ImageVisualsError.None;
    }

    // UTF-8 literals emit a pointer-based span constructor rejected by Robust's IL verifier.
    private static bool IsTag(ReadOnlySpan<byte> bytes, string tag) =>
        bytes[0] == tag[0] && bytes[1] == tag[1] && bytes[2] == tag[2] && bytes[3] == tag[3];

    private static int Read24(ReadOnlySpan<byte> bytes) => bytes[0] | bytes[1] << 8 | bytes[2] << 16;

    private static bool TryReadFrame(ReadOnlySpan<byte> frame, bool lossless, bool alpha, out Vector2i size)
    {
        size = default;
        if (lossless)
        {
            if (alpha || frame.Length <= 5 || frame[0] != 0x2f || (frame[4] & 0xe0) != 0)
                return false;

            var bits = BinaryPrimitives.ReadUInt32LittleEndian(frame[1..]);
            size = new Vector2i(1 + (int) (bits & 0x3fff), 1 + (int) ((bits >> 14) & 0x3fff));
            return true;
        }

        if (frame.Length <= 10 || (frame[0] & 1) != 0 || Read24(frame) >> 5 > frame.Length - 10 ||
            frame[3] != 0x9d || frame[4] != 1 || frame[5] != 0x2a)
            return false;

        size = new Vector2i(BinaryPrimitives.ReadUInt16LittleEndian(frame[6..]) & 0x3fff,
            BinaryPrimitives.ReadUInt16LittleEndian(frame[8..]) & 0x3fff);
        return true;
    }

    /// <summary>
    /// The caller owns the decoded pixels until the GPU upload finishes.
    /// </summary>
    public static (ImageVisualsError Error, SixLabors.ImageSharp.Image<Rgba32>? Image) Decode(
        byte[] bytes, ImageVisualsLimits limits)
    {
        var error = Inspect(bytes, limits, out var size);
        if (error != ImageVisualsError.None)
            return (error, null);

        using var stream = new MemoryStream(bytes, false);
        var image = Image.Load<Rgba32>(stream);
        if (image.Width == size.X && image.Height == size.Y)
            return (ImageVisualsError.None, image);

        image.Dispose();
        return (ImageVisualsError.Corrupt, null);
    }
}
