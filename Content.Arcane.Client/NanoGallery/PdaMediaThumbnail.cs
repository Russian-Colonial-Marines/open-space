using Content.Arcane.Shared.NanoGallery;
using Robust.Client.Graphics;
using Robust.Client.UserInterface.Controls;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace Content.Arcane.Client.NanoGallery;

/// <summary>
/// Owns the texture of one visible PDA image.
/// </summary>
public sealed partial class PdaMediaThumbnail : TextureRect
{
    private OwnedTexture? _owned;
    private PdaMediaImage? _image;

    internal event Action? TextureUpdated;

    public PdaMediaThumbnail()
    {
        Stretch = StretchMode.KeepAspectCentered;
    }

    public void SetImage(PdaMediaImage? image)
    {
        _image = image;
        UpdateTexture();
    }

    private void UpdateTexture()
    {
        ClearTexture();
        if (!IsInsideTree || _image is not { } pixels || !pixels.IsValid())
        {
            TextureUpdated?.Invoke();
            return;
        }

        using var bitmap = new Image<Rgba32>(pixels.Width, pixels.Height);
        for (var y = 0; y < pixels.Height; y++)
        {
            for (var x = 0; x < pixels.Width; x++)
            {
                var i = y * pixels.Width + x;
                if (pixels.Palette is { } colors)
                {
                    var color = colors[pixels.Pixels[i]];
                    bitmap[x, y] = new Rgba32(color.RByte, color.GByte, color.BByte, color.AByte);
                }
                else
                {
                    bitmap[x, y] = new Rgba32(pixels.Pixels[i * 3], pixels.Pixels[i * 3 + 1], pixels.Pixels[i * 3 + 2]);
                }
            }
        }

        _owned = IoCManager.Resolve<IClyde>().LoadTextureFromImage(bitmap, nameof(PdaMediaThumbnail));
        Texture = _owned;
        TextureUpdated?.Invoke();
    }

    protected override void EnteredTree()
    {
        base.EnteredTree();
        UpdateTexture();
    }

    private void ClearTexture()
    {
        Texture = null;
        _owned?.Dispose();
        _owned = null;
    }

    protected override void ExitedTree()
    {
        ClearTexture();
        base.ExitedTree();
    }
}
