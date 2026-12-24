using System.Globalization;
using System.Linq;
using Content.Arcane.Shared.NanoGallery;
using Content.Client.Localizations;
using Content.Client._Arcane.PDA;
using Content.Shared.CartridgeLoader;
using Robust.Client.ResourceManagement;
using Robust.Client.UserInterface.Controls;
using Robust.Shared.Timing;

namespace Content.Arcane.Client.NanoGallery;

internal sealed partial class NanoGalleryFragment : BoxContainer, IPdaThemeable
{
    private readonly DynamicLocalizationManager _locale = IoCManager.Resolve<DynamicLocalizationManager>();
    private readonly Action<CartridgeMessageEvent> _send;
    private readonly LineEdit _title = new() { IsValid = text => text.Length <= 64 };
    private Guid? _editing;
    private readonly Label _capacity = new();
    private readonly BoxContainer _header = new() { Orientation = LayoutOrientation.Horizontal, SeparationOverride = 8 };
    private readonly ScrollContainer _scroll = new()
    {
        HorizontalExpand = true,
        VerticalExpand = true,
        HScrollEnabled = false,
        ReserveScrollbarSpace = true,
    };
    private readonly BoxContainer _content = new() { Orientation = LayoutOrientation.Vertical, SeparationOverride = 6 };
    private readonly Dictionary<Guid, PdaMediaImage> _images = new();
    private readonly Dictionary<Guid, PdaMediaThumbnail> _thumbnails = new();
    private List<PdaMediaEntry> _entries = new();
    private PdaInteriorPalette? _palette;
    private PdaMediaEntry? _selected;
    private float _nextRequest;
    private TextureRect? _trashIcon;
    private (Guid Id, PdaMediaZoomViewport View)? _preview;
    private int _requestCursor;

    public NanoGalleryFragment(Action<CartridgeMessageEvent> send)
    {
        _send = send;
        Orientation = LayoutOrientation.Vertical;
        HorizontalExpand = true;
        VerticalExpand = true;
        SeparationOverride = 6;
        AddChild(_capacity);
        AddChild(_header);
        _scroll.AddChild(_content);
        AddChild(_scroll);
        Rebuild();
    }

    protected override void EnteredTree()
    {
        base.EnteredTree();
        _locale.CultureChanged += OnCultureChanged;
        Rebuild();
    }

    protected override void ExitedTree()
    {
        _locale.CultureChanged -= OnCultureChanged;
        _images.Clear();
        _editing = null;
        base.ExitedTree();
    }

    private void OnCultureChanged(CultureInfo previous, CultureInfo current) => Rebuild();

    public void ApplyState(NanoGalleryUiState state)
    {
        _entries = state.Entries;
        foreach (var id in _images.Keys.ToArray())
        {
            if (!_entries.Exists(entry => entry.ImageId == id))
                _images.Remove(id);
        }

        if (_selected is { } selected)
            _selected = _entries.Find(entry => entry.ImageId == selected.ImageId);

        Rebuild();
    }

    public void ApplyImage(PdaMediaImageMessage reply)
    {
        if (!_entries.Exists(entry => entry.ImageId == reply.ImageId) || !reply.Image.IsValid())
            return;

        _images[reply.ImageId] = reply.Image;
        if (_thumbnails.TryGetValue(reply.ImageId, out var thumbnail))
            thumbnail.SetImage(reply.Image);
    }

    protected override void FrameUpdate(FrameEventArgs args)
    {
        base.FrameUpdate(args);
        _nextRequest -= args.DeltaSeconds;
        if (_nextRequest > 0 || !VisibleInTree)
            return;

        // Cycle through displayed entries even if one response was throttled or lost.
        for (var i = 0; i < _entries.Count; i++)
        {
            var id = _entries[_requestCursor % _entries.Count].ImageId;
            _requestCursor = (_requestCursor + 1) % _entries.Count;
            if (!_thumbnails.ContainsKey(id) || _images.ContainsKey(id))
                continue;

            _send(new PdaMediaImageRequest(id));
            _nextRequest = 0.18f;
            return;
        }
    }

    public void ApplyPdaTheme(in PdaInteriorPalette palette)
    {
        _palette = palette;
        PdaInteriorTheme.ApplyTo(_capacity, palette);
        PdaInteriorTheme.ApplyTo(_header, palette);
        PdaInteriorTheme.ApplyTo(_content, palette);
        if (_trashIcon != null)
            _trashIcon.ModulateSelfOverride = palette.Fg;
    }

    private void Rebuild()
    {
        _capacity.Visible = _selected == null;
        _capacity.Text = Loc.GetString("nano-gallery-capacity", ("count", _entries.Count));
        _header.RemoveAllChildren();
        _header.Visible = _selected != null;
        _trashIcon = null;
        // Reuse the text field (including its draft) in the newly built detail row.
        _title.Orphan();
        _content.RemoveAllChildren();
        _thumbnails.Clear();
        if (_selected is { } entry)
        {
            BuildDetail(entry);
        }
        else
        {
            _editing = null;
            _preview = null;
            BuildMosaic();
        }

        if (_palette is { } palette)
            ApplyPdaTheme(palette);
    }

    private void BuildMosaic()
    {
        if (_entries.Count == 0)
        {
            _content.AddChild(new Label { Text = Loc.GetString("nano-gallery-hint"), ClipText = true });
            return;
        }

        var culture = IoCManager.Resolve<ILocalizationManager>().DefaultCulture;
        foreach (var section in NanoGalleryMosaic.Sections(_entries))
        {
            var title = new Label
            {
                Text = section.Key is { } month
                    ? month.ToString("Y", culture)
                    : Loc.GetString("nano-gallery-undated"),
            };
            title.StyleClasses.Add("LabelHeading");
            _content.AddChild(title);

            var grid = new NanoGalleryMosaic();
            _content.AddChild(grid);
            foreach (var item in section)
            {
                var thumbnail = MakeThumbnail(item, TextureRect.StretchMode.KeepAspectCovered);
                var button = new ContainerButton { ToolTip = DisplayTitle(item), StyleBoxOverride = new StyleBoxFlat(Color.Transparent) };
                button.OnPressed += _ => Select(item);
                button.AddChild(thumbnail);
                grid.AddChild(button);
            }
        }
    }

    internal static string DisplayTitle(PdaMediaEntry entry)
        => string.IsNullOrEmpty(entry.Title) ? Loc.GetString("nano-gallery-untitled") : entry.Title;

    private void BuildDetail(PdaMediaEntry entry)
    {
        if (_preview == null || _preview.Value.Id != entry.ImageId)
            _preview = (entry.ImageId, new PdaMediaZoomViewport(240, embedToolbar: false));

        var preview = _preview.Value.View;
        preview.RefreshLocalization();

        _header.AddChild(MakeButton("nano-gallery-back", () => Select(null)));
        _header.AddChild(new Label
        {
            Text = DisplayTitle(entry),
            ToolTip = DisplayTitle(entry),
            ClipText = true,
            HorizontalExpand = true,
            VerticalAlignment = VAlignment.Center,
        });
        _header.AddChild(preview.Toolbar);
        var delete = new ContainerButton { ToolTip = Loc.GetString("nano-gallery-delete"), SetSize = new Vector2(30, 30) };
        _trashIcon = new TextureRect
        {
            Texture = IoCManager.Resolve<IResourceCache>()
                .GetResource<TextureResource>("/Textures/Interface/VerbIcons/delete_transparent.svg.192dpi.png").Texture,
            CanShrink = true,
            Stretch = TextureRect.StretchMode.KeepAspectCentered,
            SetSize = new Vector2(17, 17),
            HorizontalAlignment = HAlignment.Center,
            VerticalAlignment = VAlignment.Center,
        };
        delete.AddChild(_trashIcon);
        delete.OnPressed += _ => _send(new NanoGalleryEditMessage(entry.ImageId, null));
        _header.AddChild(delete);

        BindThumbnail(entry.ImageId, preview.Image);
        _content.AddChild(preview);
        var source = Loc.GetString(entry.SourceKind switch
        {
            PdaMediaSourceKind.Photo => "nano-gallery-photo",
            PdaMediaSourceKind.Board => "nano-gallery-board",
            _ => "nano-gallery-canvas",
        });
        _content.AddChild(new Label { Text = Loc.GetString("nano-gallery-source", ("source", source)) });
        if (entry.SavedOn is { } date)
        {
            _content.AddChild(new Label
            {
                Text = Loc.GetString("nano-gallery-added-date", ("date", date.ToString("d", IoCManager.Resolve<ILocalizationManager>().DefaultCulture))),
            });
        }
        _content.AddChild(new Label
        {
            Text = Loc.GetString("nano-gallery-added-shift", ("time", entry.SavedAt.ToString(@"hh\:mm\:ss"))),
        });

        if (_editing != entry.ImageId)
        {
            _title.Text = entry.Title;
            _editing = entry.ImageId;
        }

        var renameRow = new BoxContainer { Orientation = LayoutOrientation.Horizontal, SeparationOverride = 6 };
        _title.HorizontalExpand = true;
        _title.PlaceHolder = Loc.GetString("nano-gallery-untitled");
        renameRow.AddChild(_title);
        renameRow.AddChild(MakeButton("nano-gallery-rename", () =>
        {
            if (string.IsNullOrWhiteSpace(_title.Text))
                return;

            _editing = null;
            _send(new NanoGalleryEditMessage(entry.ImageId, _title.Text));
        }));
        _content.AddChild(renameRow);
    }

    private void Select(PdaMediaEntry? entry)
    {
        _scroll.VScroll = 0;
        _selected = entry;
        Rebuild();
    }

    private PdaMediaThumbnail MakeThumbnail(PdaMediaEntry entry, TextureRect.StretchMode stretch)
    {
        var thumbnail = new PdaMediaThumbnail { CanShrink = true, Stretch = stretch, HorizontalExpand = true };
        BindThumbnail(entry.ImageId, thumbnail);
        return thumbnail;
    }

    private void BindThumbnail(Guid id, PdaMediaThumbnail thumbnail)
    {
        thumbnail.SetImage(_images.GetValueOrDefault(id));
        _thumbnails[id] = thumbnail;
    }

    private static Button MakeButton(string key, Action action)
    {
        var button = new Button { Text = Loc.GetString(key) };
        button.OnPressed += _ => action();
        return button;
    }
}
