using System.Globalization;
using System.Linq;
using System.Text;
using Content.Arcane.Client.Paint;
using Content.Arcane.Client.Paper;
using Content.Arcane.Client.Photography;
using Content.Arcane.Shared.DetectiveBoard;
using Content.Arcane.Shared.Forensics;
using Content.Arcane.Shared.Photography;
using Content.Client.ContextMenu.UI;
using Content.Client.Guidebook;
using Content.Client.Localizations;
using Content.Client.Paper.UI;
using Content.Client.Stylesheets;
using Content.Client.UserInterface.Controls;
using Content.Shared.Guidebook;
using Robust.Shared.Input;
using Robust.Shared.Prototypes;

namespace Content.Arcane.Client.DetectiveBoard;

[GenerateTypedNameReferences]
public sealed partial class DetectiveBoardWindow : FancyWindow
{
    private const string VerbIcons = "/Textures/Interface/VerbIcons/";
    private const string NanoChemIcons = "/Textures/_Arcane/Interface/NanoChem/";

    private readonly Dictionary<NetEntity, BoardCanvas.View> _views = new();
    private readonly Button _startCase = new() { HorizontalAlignment = HAlignment.Center, VerticalAlignment = VAlignment.Center, Visible = false };
    private BoardPrompt? _prompt;
    private (NetEntity Folder, Vector2 Position)? _pendingTabMenu;
    private int _tabCapacity;
    private readonly Button _zoomOut;
    private readonly Button _zoomIn;
    private readonly Button _fitView;
    private readonly DynamicLocalizationManager _localization = IoCManager.Resolve<DynamicLocalizationManager>();
    private readonly BoardCanvas _canvas = new() { EditingEnabled = false };
    private readonly Dictionary<int, OwnedTexture> _previews = new();
    private NetEntity _selected = NetEntity.Invalid;
    private int? _card;
    private (int Card, bool Right)? _pin;
    private Popup? _context;
    private int? _contextCard;
    private DetectiveLink? _contextThread;
    private bool _openRequested;
    private bool _renameRequested;
    private ArcanePaperWindow? _paperWindow;
    private RichTextLabel? _paperTruncationNotice;
    private FancyWindow? _viewer;
    private CardTitleEditor? _titleEditor;
    private BoxContainer? _viewerBody;
    private OwnedTexture? _viewerImage;
    private Action? _refreshViewerLocalization;
    private DetectiveBoardSnapshot? _snapshot;
    private bool CanEdit => _selected != NetEntity.Invalid && _snapshot is { CanEdit: true };

    public event Action<DetectiveBoardCommandMessage>? Command;

    public DetectiveBoardWindow()
    {
        HelpGuidebookIds = new List<ProtoId<GuideEntryPrototype>> { new("ArcaneDetectiveBoardGuide") };
        RobustXamlLoader.Load(this);
        NewCaseButton.OnPressed += _ => ShowPrompt(DetectiveCommand.NewCase);
        _startCase.OnPressed += _ => ShowPrompt(DetectiveCommand.NewCase);
        CaseMenu.OnPressed += _ => ShowCaseMenu(CaseMenu.GlobalPosition + Vector2.UnitY * CaseMenu.Height);
        NewNote.OnPressed += _ => ShowPrompt(DetectiveCommand.Note);
        AttachHeld.OnPressed += _ => Send(DetectiveCommand.AttachHeld);
        PaperStock.OnPressed += _ => Send(DetectiveCommand.TakeBlank);
        CaseRow.OnResized += () =>
        {
            RefreshTabs();
            RefreshToolbar();
        };
        Workspace.AddChild(_canvas);
        Workspace.AddChild(_startCase);
        _zoomOut = ViewButton("−", StyleClass.ButtonOpenRight, () => _canvas.ZoomAtCenter(1f / 1.2f));
        _fitView = new JoinedButton(StyleClass.ButtonOpenBoth) { MinWidth = 34 };
        _fitView.AddChild(MakeIcon(NanoChemIcons + "fit_screen.png"));
        _fitView.OnPressed += _ => _canvas.FitView();
        _zoomIn = ViewButton("+", StyleClass.ButtonOpenLeft, () => _canvas.ZoomAtCenter(1.2f));
        ViewActions.AddChild(_zoomOut);
        ViewActions.AddChild(_fitView);
        ViewActions.AddChild(_zoomIn);

        _canvas.Moved += (id, position) => Send(DetectiveCommand.Move, id, point: position);
        _canvas.CardResized += (id, position, size) => Send(DetectiveCommand.Resize, id, point: position, size: size);
        _canvas.Selected += Select;
        _canvas.BackgroundRequested += ShowBackgroundMenu;
        _canvas.PinClicked += OnPinClicked;
        _canvas.ThreadCancelled += CancelThread;
        _canvas.ContextRequested += ShowContext;
        _canvas.ThreadContextRequested += ShowThreadContext;
        _canvas.OpenRequested += id => RequestOpen(id);
        _canvas.NameRequested += ShowFullName;
    }

    protected override void EnteredTree()
    {
        base.EnteredTree();
        _localization.CultureChanged += OnCultureChanged;
        RefreshLocalization();
    }

    protected override void ExitedTree()
    {
        _localization.CultureChanged -= OnCultureChanged;
        _pendingTabMenu = null;
        _prompt?.Close();
        CloseContext();
        CancelThread();
        CloseEvidence();
        base.ExitedTree();
    }

    private void OnCultureChanged(CultureInfo before, CultureInfo after) => RefreshLocalization();

    private void RefreshLocalization()
    {
        Title = Loc.GetString("detective-board-title");
        RefreshInstructions();
        _startCase.Text = Loc.GetString("detective-new");
        CaseMenu.ToolTip = Loc.GetString("detective-case-actions");
        PaperStock.ToolTip = Loc.GetString("detective-take-paper");
        _zoomOut.ToolTip = Loc.GetString("detective-zoom-out");
        _fitView.ToolTip = Loc.GetString("detective-fit-board");
        _zoomIn.ToolTip = Loc.GetString("detective-zoom-in");

        if (_snapshot is { } snapshot)
            RefreshBoardControls(snapshot, true);

        _canvas.RefreshLocalization();
        _refreshViewerLocalization?.Invoke();
        if (_paperTruncationNotice is { } paperNotice)
            SetDetailText(paperNotice, Loc.GetString("detective-paper-limit"));
        RefreshCardTitle();
        CloseContext();
    }

    private void RefreshInstructions()
    {
        ThreadStatus.Text = Loc.GetString("detective-thread-cancel");
        ThreadStatus.Visible = _pin != null;
        ToolbarSpace.Visible = _pin == null;
        NewNote.Visible = AttachHeld.Visible = PaperStock.Visible = CanEdit && _pin == null;
    }

    private static Button Button(string key, Action action)
    {
        var button = new Button { Text = Loc.GetString(key) };
        button.OnPressed += _ => action();
        return button;
    }

    private static JoinedButton ViewButton(string text, string edge, Action action)
    {
        var button = new JoinedButton(edge) { Text = text, MinWidth = 34 };
        button.OnPressed += _ => action();
        return button;
    }

    private static TextureRect MakeIcon(string texture) => new()
    {
        TexturePath = texture,
        SetSize = new Vector2(16, 16),
        Stretch = TextureRect.StretchMode.KeepAspectCentered,
        VerticalAlignment = VAlignment.Center,
        MouseFilter = MouseFilterMode.Ignore,
    };

    private sealed class JoinedButton : Button
    {
        private readonly bool _openLeft;
        private readonly bool _openRight;

        public JoinedButton(string edge)
        {
            if (string.IsNullOrEmpty(edge))
                return;

            _openLeft = edge != StyleClass.ButtonOpenRight;
            _openRight = edge != StyleClass.ButtonOpenLeft;
            StyleClasses.Add(edge);
        }

        protected override void StylePropertiesChanged()
        {
            base.StylePropertiesChanged();
            // The common theme reserves a pixel or two around each button. Keep only the outer padding.
            StyleBoxOverride = TryGetStyleProperty<StyleBox>(StylePropertyStyleBox, out var style) &&
                style is StyleBoxTexture texture
                ? new StyleBoxTexture(texture)
                {
                    PaddingLeft = _openLeft ? 0 : texture.PaddingLeft,
                    PaddingRight = _openRight ? 0 : texture.PaddingRight,
                }
                : null;
        }
    }

    private void Send(DetectiveCommand command, int card = 0, int other = 0, Vector2i point = default,
        string text = "", Vector2i size = default, bool firstRight = false, bool secondRight = false)
    {
        if (command is not (DetectiveCommand.Inspect or DetectiveCommand.NewCase or DetectiveCommand.TakeCase) && !CanEdit)
            return;
        if ((command is DetectiveCommand.NewCase or DetectiveCommand.TakeCase) && _snapshot is not { IsBoard: true })
            return;

        Command?.Invoke(new DetectiveBoardCommandMessage(command, _selected, card, other, point, text, size,
            firstRight: firstRight, secondRight: secondRight));
    }

    private static string? NewCaseBlockReason(DetectiveBoardSnapshot snapshot)
    {
        if (snapshot.Cases.Length >= DetectiveBoardRules.CaseLimit)
            return Loc.GetString("detective-case-limit");

        if (snapshot.FreeCasesRemaining <= 0)
            return Loc.GetString("detective-case-supply-empty");

        return null;
    }

    private string? NoteBlockReason(DetectiveBoardSnapshot snapshot)
        => snapshot.BlankPaper == 0 ? Loc.GetString("detective-note-needs-paper") :
            snapshot.Cards.Length >= DetectiveBoardRules.CardLimit ? Loc.GetString("detective-card-limit") : null;

    private void ShowPrompt(DetectiveCommand command)
    {
        if (Root is not { } root || _snapshot is not { IsBoard: true } snapshot ||
            (command == DetectiveCommand.NewCase ? NewCaseButton.Disabled : !CanEdit))
            return;

        CancelThread();
        CloseContext();
        _prompt?.Close();
        var folder = _selected;
        var name = Array.Find(snapshot.Cases, entry => entry.Folder == folder)?.Name ?? "";
        var prompt = new BoardPrompt(command, name, text =>
        {
            if (command == DetectiveCommand.NewCase || folder == _selected)
                Send(command, text: text);
        });
        _prompt = prompt;
        prompt.OnPopupHide += () =>
        {
            _prompt = null;
            prompt.Orphan();
        };
        root.ModalRoot.AddChild(prompt);
        RefreshPrompt(snapshot);
        var center = GlobalPosition + Size * 0.5f;
        prompt.Open(UIBox2.FromDimensions(center - new Vector2(210, command == DetectiveCommand.Note ? 125 : 72), Vector2.One));
        prompt.FocusInput();
    }

    private void RefreshPrompt(DetectiveBoardSnapshot snapshot)
    {
        if (_prompt is not { } prompt)
            return;

        if (!snapshot.IsBoard || prompt.Operation != DetectiveCommand.NewCase && !CanEdit)
        {
            prompt.Close();
            return;
        }

        prompt.Refresh(snapshot.BlankPaper, prompt.Operation switch
        {
            DetectiveCommand.NewCase => NewCaseBlockReason(snapshot),
            DetectiveCommand.Note => NoteBlockReason(snapshot),
            _ => null,
        });
    }

    /// <summary>
    /// Apply only the server selection and retain a local camera for each folder still on this board.
    /// </summary>
    public void UpdateBoard(DetectiveBoardSnapshot snapshot)
    {
        var wasEditable = CanEdit;
        var previous = _snapshot;
        var changed = _selected != snapshot.Selected;
        var tabsChanged = changed || previous == null || !previous.Cases.SequenceEqual(snapshot.Cases);
        _snapshot = snapshot;
        if (changed)
        {
            _prompt?.Close();
            if (_selected.Valid)
                _views[_selected] = _canvas.CurrentView;
            _canvas.CurrentView = _views.GetValueOrDefault(snapshot.Selected, new BoardCanvas.View(Vector2.Zero, 1, true));
            _selected = snapshot.Selected;
            _card = null;
            ClearTextures();
        }

        if (tabsChanged)
        {
            foreach (var folder in _views.Keys)
            {
                if (!Array.Exists(snapshot.Cases, entry => entry.Folder == folder))
                    _views.Remove(folder);
            }
        }

        foreach (var id in new List<int>(_previews.Keys))
        {
            if (Array.Exists(snapshot.Cards, card => card.Id == id))
                continue;
            _previews[id].Dispose();
            _previews.Remove(id);
        }

        if (_card is { } selected && !Array.Exists(snapshot.Cards, entry => entry.Id == selected))
        {
            _card = null;
            CloseEvidence();
        }
        if (_pin is { } pin && !Array.Exists(snapshot.Cards, entry => entry.Id == pin.Card))
            CancelThread();
        if (wasEditable != CanEdit || tabsChanged || previous?.BlankPaper != snapshot.BlankPaper || previous?.Cards.Length != snapshot.Cards.Length)
        {
            if (!CanEdit)
                CancelThread();
            CloseContext();
        }
        else if ((_contextCard is { } context && !Array.Exists(snapshot.Cards, entry => entry.Id == context)) ||
                 (_contextThread is { } thread && !Array.Exists(snapshot.Links, link => link.First == thread.First && link.Second == thread.Second)))
        {
            CloseContext();
        }

        _canvas.EditingEnabled = CanEdit;
        RefreshBoardControls(snapshot, tabsChanged);
        _canvas.SetCards(snapshot.Cards, snapshot.Links, _previews, _card, _pin?.Card, updateGeometry: true);
        RefreshCardTitle();
    }

    private void RefreshBoardControls(DetectiveBoardSnapshot snapshot, bool tabsChanged)
    {
        var newCaseBlocked = NewCaseBlockReason(snapshot);
        NewCaseButton.Visible = snapshot.IsBoard;
        NewCaseButton.Disabled = newCaseBlocked != null;
        NewCaseButton.ToolTip = newCaseBlocked ?? Loc.GetString("detective-new");
        _startCase.Visible = snapshot.IsBoard && snapshot.Cases.Length == 0;
        _startCase.Disabled = newCaseBlocked != null;
        _startCase.ToolTip = newCaseBlocked;
        CaseMenu.Visible = snapshot.IsBoard && _selected.Valid;
        CaseStatus.Visible = !CanEdit && snapshot.Cases.Length > 0;
        CaseStatus.Text = Loc.GetString(snapshot.IsSealed ? "detective-case-sealed" :
            snapshot.IsBoard ? "detective-select-case" : "detective-read-only");
        Toolbar.Visible = _selected.Valid;
        RefreshToolbar();
        RefreshInstructions();
        RefreshPrompt(snapshot);
        RefreshTabs(tabsChanged);

        if (_pendingTabMenu is { } menu)
        {
            _pendingTabMenu = null;
            if (menu.Folder == _selected)
                ShowCaseMenu(menu.Position);
        }
    }

    private void RefreshToolbar()
    {
        if (_snapshot is not { } snapshot)
            return;

        var compact = CaseRow.Width < 680;
        var blocked = NoteBlockReason(snapshot);
        NewNote.Text = Loc.GetString(compact ? "detective-note-short" : "detective-note");
        NewNote.ToolTip = blocked ?? (compact ? Loc.GetString("detective-note") : null);
        NewNote.Disabled = blocked != null;
        AttachHeld.Text = Loc.GetString(compact ? "detective-attach-short" : "detective-attach");
        AttachHeld.ToolTip = compact ? Loc.GetString("detective-attach") : null;
        PaperStock.Text = Loc.GetString(compact ? "detective-stock-short" : "detective-paper-stock", ("count", snapshot.BlankPaper));
        PaperStock.Disabled = snapshot.BlankPaper == 0;
    }

    private static string CaseTitle(DetectiveCaseEntry entry)
        => string.IsNullOrEmpty(entry.Name) ? Loc.GetString("detective-case-untitled") : entry.Name;

    private void RefreshTabs(bool force = false)
    {
        if (_snapshot is not { } snapshot)
            return;

        // Reserve room for overflow, +, case actions and the read-only status at any width.
        const int tabWidth = 180;
        var capacity = Math.Max(1, (int) ((CaseRow.Width - 330) / tabWidth));
        if (!force && capacity == _tabCapacity)
            return;

        _tabCapacity = capacity;
        Tabs.RemoveAllChildren();
        var entries = snapshot.Cases;
        var active = Array.FindIndex(entries, e => e.Folder == _selected);
        var first = Math.Max(0, active - capacity + 1);
        for (var i = first; i < Math.Min(entries.Length, first + capacity); i++)
        {
            var entry = entries[i];
            var title = CaseTitle(entry);
            var tab = new Button
            {
                Text = title,
                Pressed = entry.Folder == _selected,
                SetWidth = tabWidth - 3,
                ClipText = true,
            };
            tab.Label.OnResized += () =>
            {
                tab.Text = BoardCanvas.FitCaption(tab.Label, title);
                tab.ToolTip = tab.Text == title ? null : title;
            };
            tab.OnPressed += _ => SelectCase(entry.Folder);
            tab.OnKeyBindDown += args =>
            {
                if (args.Function != EngineKeyFunctions.UIRightClick)
                    return;
                args.Handle();
                if (_pin != null)
                {
                    CancelThread();
                    return;
                }
                SelectCase(entry.Folder, tab.GlobalPosition + args.RelativePosition);
            };
            Tabs.AddChild(tab);
        }

        if (entries.Length > capacity)
        {
            var more = new Button { Text = "▼", ToolTip = Loc.GetString("detective-all-cases"), MinWidth = 32 };
            more.OnPressed += _ =>
            {
                if (_snapshot is not { } current)
                    return;
                CancelThread();
                var menu = NewMenu();
                foreach (var entry in current.Cases)
                {
                    var item = new ContextMenuElement();
                    SetDetailText(item.FindControl<RichTextLabel>("Label"), CaseTitle(entry));
                    item.OnPressed += _ => SelectCase(entry.Folder);
                    menu.MenuBody.AddChild(item);
                }
                OpenPopup(menu, more.GlobalPosition + Vector2.UnitY * more.Height);
            };
            Tabs.AddChild(more);
        }
    }

    private void SelectCase(NetEntity folder, Vector2? menuPosition = null)
    {
        CloseContext();
        CancelThread();
        _pendingTabMenu = null;
        if (_selected == folder)
        {
            if (menuPosition is { } position)
                ShowCaseMenu(position);
            return;
        }

        if (menuPosition is { } point)
            _pendingTabMenu = (folder, point);
        Command?.Invoke(new DetectiveBoardCommandMessage(DetectiveCommand.SelectCase, folder));
    }

    private void Select(int id)
    {
        if (_card != id)
            CloseEvidence();
        _card = id;
        if (_snapshot is { } snapshot)
            _canvas.SetCards(snapshot.Cards, snapshot.Links, _previews, _card, _pin?.Card);
    }

    private void OnPinClicked(int id, bool right)
    {
        if (!CanEdit || _snapshot is not { } snapshot || !Array.Exists(snapshot.Cards, card => card.Id == id))
            return;

        if (_pin is not { } source)
        {
            StartThread(id, right);
            return;
        }

        if (source.Card == id)
        {
            CancelThread();
            return;
        }

        var first = source.Card;
        var firstRight = source.Right;
        var second = id;
        var secondRight = right;
        if (first > second)
        {
            (first, second) = (second, first);
            (firstRight, secondRight) = (secondRight, firstRight);
        }

        var remove = Array.Exists(snapshot.Links, link => link.First == first && link.Second == second);
        CancelThread();
        Select(id);
        _openRequested = false;
        _renameRequested = false;
        Send(remove ? DetectiveCommand.Unlink : DetectiveCommand.Link, first, second,
            firstRight: firstRight, secondRight: secondRight);
    }

    private void StartThread(int id, bool right)
    {
        if (!CanEdit || FindCard(id) == null)
            return;

        _pin = (id, right);
        _canvas.SetThreadSource(id, right);
        RefreshInstructions();
        Select(id);
    }

    private void CancelThread()
    {
        _pin = null;
        _canvas.SetThreadSource(null, false);
        RefreshInstructions();
    }

    private ContextMenuPopup NewMenu()
        => new(UserInterfaceManager.GetUIController<ContextMenuUIController>(), null);

    private void ShowCaseMenu(Vector2 position)
    {
        if (_snapshot is not { IsBoard: true } || !_selected.Valid)
            return;

        CancelThread();
        var menu = NewMenu();
        if (CanEdit)
            AddAction(menu, "detective-rename", "/Textures/Interface/pencil.png", () => ShowPrompt(DetectiveCommand.Rename));
        AddAction(menu, "detective-take", VerbIcons + "pickup.svg.192dpi.png", () => Send(DetectiveCommand.TakeCase));
        if (CanEdit)
            AddAction(menu, "detective-delete-case", VerbIcons + "lock-red.svg.192dpi.png", () => ShowPrompt(DetectiveCommand.DeleteCase));

        OpenPopup(menu, position);
    }

    private void ShowBackgroundMenu(Vector2 position)
    {
        if (_snapshot is not { } snapshot)
            return;

        var menu = NewMenu();
        if (CanEdit)
        {
            AddAction(menu, "detective-note", NanoChemIcons + "menu_book.png", () => ShowPrompt(DetectiveCommand.Note), NoteBlockReason(snapshot));
            AddAction(menu, "detective-attach", "/Textures/Interface/Bwoink/pinned.png", () => Send(DetectiveCommand.AttachHeld));
        }
        else if (snapshot.IsBoard && !_selected.Valid)
            AddAction(menu, "detective-new", VerbIcons + "plus.svg.192dpi.png", () => ShowPrompt(DetectiveCommand.NewCase),
                NewCaseButton.Disabled ? NewCaseButton.ToolTip : null);

        AddAction(menu, "detective-fit-board", NanoChemIcons + "fit_screen.png", _canvas.FitView);
        OpenPopup(menu, position);
    }

    private void ShowContext(int id, Vector2 position)
    {
        if (FindCard(id) == null)
            return;

        var menu = NewMenu();
        AddAction(menu, "detective-context-open", VerbIcons + "examine.svg.192dpi.png", () => RequestOpen(id));
        if (CanEdit)
        {
            AddAction(menu, "detective-context-link", NanoChemIcons + "account_tree.png", () => StartThread(id, false));
            AddAction(menu, "detective-context-rename", "/Textures/Interface/pencil.png", () => RequestOpen(id, rename: true));
            AddAction(menu, "detective-remove", VerbIcons + "eject.svg.192dpi.png", () => Send(DetectiveCommand.Remove, id));
        }

        OpenPopup(menu, position, id);
    }

    private void AddAction(ContextMenuPopup menu, string key, string texture, Action action, string? reason = null)
    {
        var item = new ContextMenuElement(Loc.GetString(key)) { Disabled = reason != null, ToolTip = reason };
        var icon = MakeIcon(texture);
        icon.SetSize = new Vector2(24);
        icon.HorizontalAlignment = HAlignment.Center;
        item.FindControl<SpriteView>("Icon").AddChild(icon);
        item.OnPressed += _ =>
        {
            if (_context != menu)
                return;
            CloseContext();
            action();
        };
        menu.MenuBody.AddChild(item);
    }

    private void ShowThreadContext(DetectiveLink link, Vector2 position)
    {
        if (!CanEdit || _snapshot is not { } snapshot || !snapshot.Links.Contains(link))
            return;

        var menu = NewMenu();
        AddAction(menu, "detective-break-thread", VerbIcons + "scissors.svg.236dpi.png",
            () => Send(DetectiveCommand.Unlink, link.First, link.Second,
                firstRight: link.FirstRight, secondRight: link.SecondRight));
        OpenPopup(menu, position, link.First, link);
    }

    private void ShowFullName(int id, Vector2 position)
    {
        if (FindCard(id) is not { } card)
            return;

        var title = new RichTextLabel { MaxWidth = 360, Margin = new Thickness(8) };
        SetDetailText(title, CardTitle(card));
        var panel = new PanelContainer { MinWidth = 160, Children = { title } };
        panel.AddStyleClass("BackgroundPanel");
        var popup = new Popup { Children = { panel } };
        Root!.ModalRoot.AddChild(popup);
        OpenPopup(popup, position, id);
    }

    private void OpenPopup(Popup popup, Vector2 position, int? id = null, DetectiveLink? thread = null)
    {
        CloseContext();
        _context = popup;
        _contextCard = id;
        _contextThread = thread;
        popup.OnPopupHide += () =>
        {
            _context = null;
            _contextCard = null;
            _contextThread = null;
            popup.Orphan();
        };
        popup.Open(UIBox2.FromDimensions(position, Vector2.One));
    }

    private void CloseContext() => _context?.Close();

    internal void RequestOpen(int id, bool rename = false)
    {
        if (FindCard(id) == null)
            return;

        rename &= CanEdit;
        Select(id);
        if (_titleEditor != null && (_paperWindow != null || _viewer != null))
        {
            _paperWindow?.MoveToFront();
            _viewer?.MoveToFront();
            if (rename)
                _titleEditor.BeginEdit();
            return;
        }

        _openRequested = true;
        _renameRequested |= rename;
        Send(DetectiveCommand.Inspect, id);
    }

    private DetectiveCardEntry? FindCard(int id)
        => _snapshot == null ? null : Array.Find(_snapshot.Cards, card => card.Id == id);

    private static string DefaultTitle(DetectiveCardEntry card)
        => card.Kind == DetectiveEvidenceKind.Note ? Loc.GetString("detective-evidence-note") : card.Title;

    private static string CardTitle(DetectiveCardEntry card)
        => string.IsNullOrEmpty(card.CustomTitle) ? DefaultTitle(card) : card.CustomTitle;

    private void RefreshCardTitle()
    {
        if (_card is not { } id || FindCard(id) is not { } card)
            return;

        var title = CardTitle(card);
        if (_viewer != null)
            _viewer.Title = title;
        _titleEditor?.Refresh(title, DefaultTitle(card), card.CustomTitle, CanEdit);
    }

    public void SetPreview(DetectivePhotoPreview preview)
    {
        if (preview.Folder != _selected || _snapshot is not { } snapshot ||
            preview.Pixels.Length != DetectivePhotoPreview.Size ||
            !Array.Exists(snapshot.Cards, card => card.Id == preview.Card && card.Kind == DetectiveEvidenceKind.Photo))
            return;

        var texture = ScenePhotoTexture.Create(preview.Pixels, DetectivePhotoPreview.Side);
        if (_previews.Remove(preview.Card, out var old))
            old.Dispose();
        _previews.Add(preview.Card, texture);
        _canvas.SetCards(snapshot.Cards, snapshot.Links, _previews, _card, _pin?.Card);
    }

    /// <summary>
    /// Applies an asynchronous detail reply only while its case and card are still selected.
    /// Opening a viewer or title editor requires a matching local request.
    /// </summary>
    internal void ShowDetail(DetectiveEvidenceDetail detail)
    {
        if (detail.Folder != _selected || detail.Card != _card)
            return;

        var card = FindCard(detail.Card);
        var open = _openRequested;
        var rename = _renameRequested;
        _openRequested = false;
        _renameRequested = false;
        if (detail.Paper != null)
        {
            if (open)
                OpenPaper(detail);
            if (rename)
                _titleEditor?.BeginEdit();
            return;
        }

        if (open || _viewer != null)
            OpenEvidenceViewer(detail, card?.Kind);
        if (rename)
            _titleEditor?.BeginEdit();
    }

    private BoxContainer PageControls(DetectiveEvidenceDetail detail, Action<Action> registerRefresh)
    {
        var navigation = new BoxContainer { Orientation = BoxContainer.LayoutOrientation.Horizontal, SeparationOverride = 6 };
        var back = Button("detective-prev", () => Send(DetectiveCommand.Inspect, detail.Card, detail.Page - 1));
        var next = Button("detective-next", () => Send(DetectiveCommand.Inspect, detail.Card, detail.Page + 1));
        registerRefresh(() =>
        {
            back.Text = Loc.GetString("detective-prev");
            next.Text = Loc.GetString("detective-next");
        });
        back.Disabled = detail.Page == 0;
        next.Disabled = detail.Page >= detail.Pages - 1;
        navigation.AddChild(back);
        navigation.AddChild(new Label { Text = $"{detail.Page + 1} / {detail.Pages}" });
        navigation.AddChild(next);
        return navigation;
    }

    private void OpenEvidenceViewer(DetectiveEvidenceDetail detail, DetectiveEvidenceKind? kind)
    {
        if (_viewer == null)
        {
            var window = new FancyWindow { SetSize = new Vector2(560, 554), MinSize = new Vector2(360, 300) };
            var scroll = new ScrollContainer { HScrollEnabled = false, VerticalExpand = true, HorizontalExpand = true };
            _viewer = window;
            _viewerBody = new BoxContainer
            {
                Orientation = BoxContainer.LayoutOrientation.Vertical,
                HorizontalExpand = true,
                Margin = new Thickness(10),
                SeparationOverride = 8,
            };
            scroll.AddChild(_viewerBody);
            var layout = new BoxContainer { Orientation = BoxContainer.LayoutOrientation.Vertical, VerticalExpand = true };
            layout.AddChild(CreateTitleEditor(detail.Card));
            layout.AddChild(scroll);
            window.ContentsContainer.AddChild(layout);
            window.OnClose += () =>
            {
                ResetViewerBody();
                _viewerBody = null;
                _viewer = null;
                _titleEditor = null;
                window.Dispose();
            };
            window.OpenCentered();
        }

        var viewer = _viewer!;
        var guide = EvidenceGuide(kind);
        if (viewer.HelpGuidebookIds is not { Count: 1 } guides || guides[0] != guide)
            viewer.HelpGuidebookIds = new List<ProtoId<GuideEntryPrototype>> { guide };
        var body = _viewerBody!;
        ResetViewerBody();
        RefreshCardTitle();

        var isPhoto = kind == DetectiveEvidenceKind.Photo;
        var hasPhoto = isPhoto && detail.Pixels is { Length: ScenePhotoRules.PixelBytes };
        if (hasPhoto)
            _viewerImage = ScenePhotoTexture.Create(detail.Pixels!);
        else if (detail.Drawing is { } drawing && drawing.Width <= DetectiveBoardRules.DrawingSizeLimit &&
                 drawing.Height <= DetectiveBoardRules.DrawingSizeLimit && drawing.IsValid())
            _viewerImage = PaintTextures.Create(IoCManager.Resolve<IClyde>(), drawing, "detective-evidence-drawing");

        if (_viewerImage != null)
        {
            body.AddChild(new TextureRect
            {
                MinHeight = 400,
                HorizontalExpand = true,
                Stretch = TextureRect.StretchMode.KeepAspectCentered,
                Texture = _viewerImage,
            });
        }
        if (hasPhoto)
        {
            var certification = new RichTextLabel { HorizontalExpand = true };
            body.AddChild(certification);
            _refreshViewerLocalization += () => ScenePhotoTexture.SetCertification(certification, detail.PhotoInscription);
        }
        if (detail.FieldSample is { } identity)
        {
            var sample = new RichTextLabel { HorizontalExpand = true };
            body.AddChild(sample);
            _refreshViewerLocalization += () => SetDetailText(sample, ForensicReportText.DescribeSample(identity));
        }
        else if (kind == DetectiveEvidenceKind.Fingerprint)
        {
            var sample = new RichTextLabel { HorizontalExpand = true };
            body.AddChild(sample);
            _refreshViewerLocalization += () =>
                SetDetailText(sample, Loc.GetString("forensic-pad-sample", ("sample", detail.Text)));
        }
        else if (!isPhoto && !string.IsNullOrEmpty(detail.Text))
        {
            var text = new RichTextLabel { HorizontalExpand = true };
            body.AddChild(text);
            if (detail.TapeCues is { Length: > 0 })
                _refreshViewerLocalization += () => SetDetailText(text, RenderTapePage(detail));
            else
                SetDetailText(text, detail.Text);
        }
        if (detail.Truncated)
        {
            var notice = new RichTextLabel { Name = "TranscriptTruncationNotice", HorizontalExpand = true };
            body.AddChild(notice);
            _refreshViewerLocalization += () => SetDetailText(notice, Loc.GetString("detective-transcript-limit"));
        }
        if (detail.Pages > 1)
            body.AddChild(PageControls(detail, refresh => _refreshViewerLocalization += refresh));

        _refreshViewerLocalization?.Invoke();
        viewer.MoveToFront();
    }

    private static string RenderTapePage(DetectiveEvidenceDetail detail)
    {
        var builder = new StringBuilder();
        var start = 0;
        foreach (var cue in detail.TapeCues!)
        {
            if (cue.Offset < start || cue.Offset > detail.Text.Length)
                continue;

            builder.Append(detail.Text, start, cue.Offset - start);
            var label = $"{Loc.GetString("arcane-tape-sound-source")}: {Loc.GetString(cue.Text)}";
            var limit = Math.Min(label.Length, DetectiveBoardRules.TapeCueLabelLimit);
            if (limit < label.Length && char.IsHighSurrogate(label[limit - 1]))
                limit--;
            builder.Append(label, 0, limit);
            start = cue.Offset;
        }

        builder.Append(detail.Text, start, detail.Text.Length - start);
        return builder.ToString();
    }

    private static void SetDetailText(RichTextLabel label, string text)
    {
        var message = new FormattedMessage();
        message.AddText(text);
        label.SetMessage(message, tagsAllowed: Array.Empty<Type>());
    }

    private void OpenPaper(DetectiveEvidenceDetail detail)
    {
        if (detail.Paper is not { } state)
            return;

        if (_paperWindow is { } existing)
        {
            existing.MoveToFront();
            return;
        }

        var window = new ArcanePaperWindow { ReadOnlyPreview = true };
        AddPaperPreviewHelp(window, detail.PaperPrototype == "ForensicReportPaper"
            ? DetectiveEvidenceKind.Forensics
            : DetectiveEvidenceKind.Paper);
        if (detail.PaperPrototype is { } id &&
            IoCManager.Resolve<IPrototypeManager>().TryIndex<EntityPrototype>(id, out var prototype) &&
            prototype.TryGetComponent<PaperVisualsComponent>(out var visuals, IoCManager.Resolve<IComponentFactory>()))
            window.InitVisuals(new EntityUid(detail.Card), visuals);

        window.Populate(state);
        _paperWindow = window;
        var contentsRoot = window.FindControl<BoxContainer>("ContentsRoot");
        var editor = CreateTitleEditor(detail.Card);
        contentsRoot.AddChild(editor);
        editor.SetPositionInParent(1);
        if (detail.Truncated)
        {
            var notice = new RichTextLabel
            {
                Name = "PaperTruncationNotice",
                HorizontalExpand = true,
                Margin = new Thickness(8, 4),
            };
            SetDetailText(notice, Loc.GetString("detective-paper-limit"));
            var noticePanel = new PanelContainer { Children = { notice } };
            noticePanel.AddStyleClass("BackgroundPanel");
            contentsRoot.AddChild(noticePanel);
            noticePanel.SetPositionInParent(2);
            _paperTruncationNotice = notice;
        }
        window.OnClose += () =>
        {
            if (_paperWindow == window)
            {
                _paperWindow = null;
                _titleEditor = null;
                _paperTruncationNotice = null;
            }
            window.Dispose();
        };
        RefreshCardTitle();
        window.OpenCentered();
    }

    private static ProtoId<GuideEntryPrototype> EvidenceGuide(DetectiveEvidenceKind? kind)
        => new(kind switch
        {
            DetectiveEvidenceKind.Photo => "ArcaneScenePhotography",
            DetectiveEvidenceKind.Forensics or DetectiveEvidenceKind.Fingerprint or DetectiveEvidenceKind.FieldSample
                => "ArcaneForensicEquipmentGuide",
            _ => "ArcaneDetectiveBoardGuide",
        });

    // The native paper window has only a close button, not a FancyWindow title bar.
    // Reuse the stock button style and help action only for this board-created preview.
    private static void AddPaperPreviewHelp(ArcanePaperWindow window, DetectiveEvidenceKind kind)
    {
        var close = window.FindControl<TextureButton>("CloseButton");
        if (close.Parent is not PanelContainer panel)
            return;

        var row = new BoxContainer { Orientation = BoxContainer.LayoutOrientation.Horizontal };
        var help = new TextureButton { VerticalAlignment = VAlignment.Center };
        help.AddStyleClass(StyleClassWindowHelpButton);
        help.OnPressed += _ => IoCManager.Resolve<IEntitySystemManager>().GetEntitySystem<GuidebookSystem>()
            .OpenHelp(new List<ProtoId<GuideEntryPrototype>> { EvidenceGuide(kind) });
        close.Orphan();
        row.AddChild(help);
        row.AddChild(close);
        panel.AddChild(row);
    }

    private CardTitleEditor CreateTitleEditor(int id)
    {
        var editor = new CardTitleEditor(value =>
        {
            if (_card == id && FindCard(id) != null)
                Send(DetectiveCommand.RenameCard, id, text: value);
        });
        _titleEditor = editor;
        return editor;
    }

    private sealed class CardTitleEditor : BoxContainer
    {
        private readonly RichTextLabel _title = new() { HorizontalExpand = true, VerticalAlignment = VAlignment.Center };
        private readonly LineEdit _edit = new() { Visible = false, HorizontalExpand = true };
        private readonly Button _pencil = new() { MinSize = new Vector2(32, 28) };
        private readonly Button _save = new() { Visible = false };
        private readonly Label _error = new() { Visible = false };
        private string _customTitle = "";
        private bool _canEdit;

        public CardTitleEditor(Action<string> submit)
        {
            Orientation = LayoutOrientation.Vertical;
            Margin = new Thickness(8, 4);
            SeparationOverride = 2;
            var row = new BoxContainer { Orientation = LayoutOrientation.Horizontal, SeparationOverride = 5 };
            row.AddChild(_title);
            row.AddChild(_edit);
            var icon = MakeIcon("/Textures/Interface/pencil.png");
            icon.HorizontalAlignment = HAlignment.Center;
            _pencil.AddChild(icon);
            row.AddChild(_pencil);
            row.AddChild(_save);
            AddChild(row);
            AddChild(_error);

            _pencil.OnPressed += _ => BeginEdit();
            _edit.OnTextChanged += _ => RefreshValidation();
            _edit.OnTextEntered += _ => Save();
            _save.OnPressed += _ => Save();

            void Save()
            {
                if (!_canEdit || !_edit.Visible || _save.Disabled)
                    return;

                var text = _edit.Text.Trim();
                _edit.Visible = false;
                _save.Visible = false;
                _error.Visible = false;
                _title.Visible = true;
                _pencil.Visible = true;
                submit(text);
            }
        }

        public void Refresh(string title, string defaultTitle, string customTitle, bool canEdit)
        {
            _customTitle = customTitle;
            _canEdit = canEdit;
            if (!canEdit)
            {
                _edit.Visible = false;
                _save.Visible = false;
                _error.Visible = false;
                _title.Visible = true;
            }
            _pencil.Visible = canEdit && !_edit.Visible;
            SetDetailText(_title, title);
            _pencil.ToolTip = Loc.GetString("detective-context-rename");
            _edit.PlaceHolder = string.IsNullOrEmpty(defaultTitle) ? Loc.GetString("detective-card-name") : defaultTitle;
            _save.Text = Loc.GetString("detective-card-name-save");
            _error.Text = Loc.GetString("detective-input-too-long", ("limit", DetectiveBoardRules.TitleLimit));
        }

        public void BeginEdit()
        {
            if (!_canEdit)
                return;

            if (!_edit.Visible)
            {
                _title.Visible = false;
                _pencil.Visible = false;
                _edit.Text = _customTitle;
                _edit.CursorPosition = _edit.Text.Length;
                _edit.Visible = true;
                _save.Visible = true;
                RefreshValidation();
            }
            _edit.GrabKeyboardFocus();
        }

        private void RefreshValidation()
        {
            _save.Disabled = _edit.Text.Trim().Length > DetectiveBoardRules.TitleLimit;
            _error.Visible = _edit.Visible && _save.Disabled;
        }
    }

    private void ResetViewerBody()
    {
        _refreshViewerLocalization = null;
        _viewerBody?.RemoveAllChildren();
        _viewerImage?.Dispose();
        _viewerImage = null;
    }

    private void CloseEvidence()
    {
        _openRequested = false;
        _renameRequested = false;
        _paperWindow?.Close();
        _viewer?.Close();
    }

    public void ClearTextures()
    {
        CloseContext();
        CancelThread();
        CloseEvidence();
        _canvas.ClearCards();
        foreach (var image in _previews.Values)
            image.Dispose();
        _previews.Clear();
    }
}
