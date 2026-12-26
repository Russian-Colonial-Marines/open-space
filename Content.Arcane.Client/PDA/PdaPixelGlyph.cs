using Robust.Client.ResourceManagement;

namespace Content.Arcane.Client.PDA;

/// <summary>
/// Centers a PDA glyph within the actual painted button, not its independently rounded child slot.
/// </summary>
internal static class PdaPixelGlyph
{
    internal static Vector2 Center(Control glyph, ContainerButton? owner = null, bool centerAcrossButton = true)
    {
        var local = (Vector2) glyph.PixelSize * 0.5f;
        owner ??= glyph.Parent as ContainerButton;
        if (owner == null)
            return local;

        var frame = owner.PixelSizeBox;
        var content = owner.StyleBoxOverride?.GetContentBox(frame, owner.UIScale) ?? (UIBox2) frame;
        var center = PixelCenter(content) + (Vector2) (owner.GlobalPixelPosition - glyph.GlobalPixelPosition);
        return centerAcrossButton ? center : new Vector2(local.X, center.Y);
    }

    /// <summary>
    /// Round the real content edges together. The midpoint can be a whole or a half pixel.
    /// </summary>
    internal static Vector2 PixelCenter(UIBox2 content)
        // At an exact half-pixel inset, both edges round toward the interior. Rounding them
        // both upward instead would move an otherwise centered frame by half a pixel.
        => (RoundPixels(content.TopLeft) - RoundPixels(-content.BottomRight)) * 0.5f;

    /// <summary>
    /// Round the size and origin, preserving the center to within half a physical pixel.
    /// </summary>
    internal static UIBox2 InkRect(Vector2 center, Vector2 size)
    {
        var pixels = Vector2.Max(Vector2.One, RoundPixels(size));
        return UIBox2.FromDimensions(RoundPixels(center - pixels * 0.5f), pixels);
    }

    private static Vector2 RoundPixels(Vector2 point) => new(MathF.Floor(point.X + 0.5f), MathF.Floor(point.Y + 0.5f));
}

/// <summary>
/// Existing texture drawn about its visible ink center; the source PNG is not edited.
/// </summary>
internal sealed class PdaPixelTextureGlyph : Control
{
    private readonly Texture _texture;
    private readonly float _drawSize;
    private readonly Vector2 _inkOffset;

    public ContainerButton? AnchorButton { get; set; }
    public bool CenterAcrossButton { get; set; } = true;
    public Color Ink { get; set; } = Color.White;

    public PdaPixelTextureGlyph(string path, float drawSize, Vector2? inkCenter = null)
    {
        _texture = IoCManager.Resolve<IResourceCache>().GetResource<TextureResource>(path).Texture;
        _drawSize = drawSize;
        _inkOffset = (Vector2) _texture.Size * 0.5f - (inkCenter ?? (Vector2) _texture.Size * 0.5f);
        MinSize = new Vector2(drawSize);
        HorizontalAlignment = HAlignment.Center;
        VerticalAlignment = VAlignment.Center;
        MouseFilter = MouseFilterMode.Ignore;
    }

    protected override void Draw(DrawingHandleScreen handle)
    {
        var center = PdaPixelGlyph.Center(this, AnchorButton, CenterAcrossButton);
        var scale = Math.Max(1f, MathF.Round(_drawSize * UIScale)) / Math.Max(_texture.Size.X, _texture.Size.Y);
        var size = _texture.Size * scale;
        handle.DrawTextureRect(_texture, UIBox2.FromDimensions(center - size * 0.5f + _inkOffset * scale, size), Ink);
    }
}
