using System.Globalization;
using Content.Client.Localizations;
using Content.Client.UserInterface.Controls;

namespace Content.OpenSpace.Client.ImageVisuals.UI;

[GenerateTypedNameReferences]
public sealed partial class ImageVisualsWindow : FancyWindow
{
    // Leave room for the tool groups and at least 200 logical pixels of caption.
    private const float InlineWidth = 560f;
    [Dependency] private DynamicLocalizationManager _localization = default!;
    private Vector2i? _dimensions;
    private Control? _windowRoot;

    public ImageVisualsWindow()
    {
        RobustXamlLoader.Load(this);
        IoCManager.InjectDependencies(this);
        ImageCanvas.ViewChanged += RefreshControls;
        Fit.OnPressed += _ =>
        {
            ImageCanvas.Viewport?.Fit();
            RefreshControls();
        };
        Original.OnPressed += _ =>
        {
            ImageCanvas.Viewport?.OriginalSize();
            RefreshControls();
        };
        ZoomIn.OnPressed += _ => Zoom(1);
        ZoomOut.OnPressed += _ => Zoom(-1);
        Translate();
    }

    public void Configure(string title, string? description, Vector2i initialSize)
    {
        SetMetadata(title, description);
        SetImage(null);
        if (Parent == null)
            return;

        ConstrainWindow();
        SetSize = Vector2.Clamp(initialSize, MinSize, MaxSize);
        Measure(Parent.Size);
        RecenterWindow(new Vector2(0.5f));
    }

    public void SetMetadata(string title, string? description)
    {
        var caption = FormattedMessage.FromMarkupOrThrow($"[bold]{FormattedMessage.EscapeText(title)}[/bold]");
        if (!string.IsNullOrWhiteSpace(description))
        {
            caption.PushNewline();
            caption.AddText(description);
        }

        Caption.SetMessage(caption);
    }

    public void ShowImage(Texture texture) => SetImage(texture);

    public void ShowError(string localizedMessage)
    {
        SetImage(null);
        Loading.Visible = false;
        Failure.Visible = true;
        FailureDetail.SetMessage(localizedMessage);
    }

    private void SetImage(Texture? texture)
    {
        _dimensions = texture?.Size;
        Failure.Visible = false;
        Loading.Visible = texture == null;
        ImageCanvas.Visible = Toolbar.Visible = texture != null;
        ImageCanvas.SetImage(texture);
        RefreshTitle();
    }

    protected override void EnteredTree()
    {
        base.EnteredTree();
        _localization.CultureChanged += OnCultureChanged;
        _windowRoot = Parent;
        if (_windowRoot != null)
            _windowRoot.OnResized += ConstrainWindow;
    }

    protected override void ExitedTree()
    {
        if (_windowRoot != null)
            _windowRoot.OnResized -= ConstrainWindow;
        _windowRoot = null;
        _localization.CultureChanged -= OnCultureChanged;
        base.ExitedTree();
    }

    private void ConstrainWindow()
    {
        if (Parent == null)
            return;

        MaxSize = Vector2.Max(MinSize, Parent.Size);
        SetSize = Vector2.Min(SetSize, MaxSize);
    }

    protected override Vector2 MeasureOverride(Vector2 availableSize)
    {
        var orientation = availableSize.X < InlineWidth
            ? BoxContainer.LayoutOrientation.Vertical
            : BoxContainer.LayoutOrientation.Horizontal;
        if (Footer.Orientation != orientation)
            Footer.Orientation = orientation;

        return base.MeasureOverride(availableSize);
    }

    private void OnCultureChanged(CultureInfo previous, CultureInfo current) => Translate();

    private void Translate()
    {
        Loading.Text = Loc.GetString("os-image-visuals-loading");
        FailureTitle.Text = Loc.GetString("os-image-visuals-failure");
        Fit.Text = Loc.GetString("os-image-visuals-fit");
        Fit.ToolTip = Loc.GetString("os-image-visuals-fit-hint");
        Original.Text = Loc.GetString("os-image-visuals-original");
        Original.ToolTip = Loc.GetString("os-image-visuals-original-hint");
        ZoomOut.Text = Loc.GetString("os-image-visuals-minus");
        ZoomOut.ToolTip = Loc.GetString("os-image-visuals-zoom-out");
        ZoomIn.Text = Loc.GetString("os-image-visuals-plus");
        ZoomIn.ToolTip = Loc.GetString("os-image-visuals-zoom-in");
        Percentage.ToolTip = Loc.GetString("os-image-visuals-controls");
        RefreshTitle();
        RefreshControls();
    }

    private void RefreshTitle()
    {
        Title = _dimensions is { } size
            ? Loc.GetString("os-image-visuals-dimensions", ("width", size.X.ToString()), ("height", size.Y.ToString()))
            : Loc.GetString("os-image-visuals-title");
    }

    private void Zoom(int steps)
    {
        ImageCanvas.Viewport?.ZoomBy(steps);
        RefreshControls();
    }

    private void RefreshControls()
    {
        if (ImageCanvas.Viewport is not { } view)
            return;

        Fit.Pressed = view.Fitting;
        Original.Pressed = !view.Fitting && view.Zoom == 1f;
        ZoomOut.Disabled = !view.CanZoomOut;
        ZoomIn.Disabled = !view.CanZoomIn;
        ImageCanvas.DefaultCursorShape = view.CanPan ? CursorShape.Hand : CursorShape.Arrow;
        Percentage.Text = Loc.GetString("os-image-visuals-percent", ("value", (view.Zoom * 100).ToString("0.#")));
    }
}
