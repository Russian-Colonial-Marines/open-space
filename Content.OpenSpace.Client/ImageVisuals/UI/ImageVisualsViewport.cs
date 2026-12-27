namespace Content.OpenSpace.Client.ImageVisuals.UI;

/// <summary>
/// Maps image pixels to physical screen pixels, independent of the UI scale.
/// </summary>
public sealed class ImageVisualsViewport(Vector2i imageSize)
{
    private const float Step = 1.25f;
    private const float MaximumZoom = 16f;
    private readonly Vector2 _image = imageSize;
    private Vector2 _size;
    private Vector2 _offset;

    public float Zoom { get; private set; } = 1f;
    public bool Fitting { get; private set; } = true;

    private float FitZoom => MathF.Min(1f, MathF.Min(_size.X / _image.X, _size.Y / _image.Y));
    // Resizing can leave a manual zoom below the new fit level. Scrolling out
    // must never enlarge the image to catch up with the new lower bound.
    private float MinimumZoom => MathF.Min(Zoom, MathF.Min(0.125f, FitZoom));
    private Vector2 Limit => Vector2.Max((_image * Zoom - _size) / 2, Vector2.Zero);
    public bool CanPan => Limit != Vector2.Zero;
    public bool CanZoomIn => Zoom < MaximumZoom;
    public bool CanZoomOut => Zoom > MinimumZoom;

    public UIBox2 Bounds
    {
        get
        {
            var scaled = _image * Zoom;
            var origin = (_size - scaled) / 2 + _offset;
            // An odd difference in dimensions must not blur a 1:1 image by half a pixel.
            if (Zoom == 1f)
                origin = Vector2.Round(origin);

            return UIBox2.FromDimensions(origin, scaled);
        }
    }

    public void Resize(Vector2i size)
    {
        if (size.X <= 0 || size.Y <= 0)
            return;

        _size = size;
        if (Fitting)
            Fit();
        else
            Pan(Vector2.Zero);
    }

    public void Fit()
    {
        Fitting = true;
        _offset = Vector2.Zero;
        if (_size != Vector2.Zero)
            Zoom = FitZoom;
    }

    public void OriginalSize()
    {
        Fitting = false;
        Zoom = 1f;
        _offset = Vector2.Zero;
    }

    public void ZoomBy(float steps, Vector2? anchor = null)
    {
        if (_size == Vector2.Zero || steps == 0)
            return;

        var target = Math.Clamp(Zoom * MathF.Pow(Step, steps), MinimumZoom, MaximumZoom);
        if (target == Zoom)
            return;

        // Keep (anchor - origin) / zoom fixed until an edge reaches the viewport.
        var point = anchor ?? _size / 2;
        var origin = point - (point - Bounds.TopLeft) * (target / Zoom);
        Zoom = target;
        Fitting = false;
        _offset = Vector2.Clamp(origin - (_size - _image * Zoom) / 2, -Limit, Limit);
    }

    public void Pan(Vector2 delta)
    {
        var limit = Limit;
        _offset = Vector2.Clamp(_offset + delta, -limit, limit);
    }
}
