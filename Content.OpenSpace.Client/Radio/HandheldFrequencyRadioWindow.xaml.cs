using System.Globalization;
using System.Text;
using Content.Client.Audio;
using Content.Shared.CCVar;
using Robust.Client.Audio;
using Robust.Shared.Audio;
using Robust.Shared.Audio.Systems;
using Robust.Shared.Configuration;
using Robust.Shared.Player;
using Robust.Shared.Timing;
using Content.Client.Localizations;
using Content.Client.Stylesheets;
using Content.Client.Stylesheets.Fonts;
using Robust.Client.UserInterface.CustomControls;
using Content.OpenSpace.Shared.Radio;
using Robust.Client.ResourceManagement;

namespace Content.OpenSpace.Client.Radio;

/// <summary>
/// The editable frequency is a local draft; only the last server snapshot drives the receiver display.
/// </summary>
[GenerateTypedNameReferences]
public sealed partial class HandheldFrequencyRadioWindow : BaseWindow
{
    [Dependency] private DynamicLocalizationManager _localization = default!;
    [Dependency] private IConfigurationManager _configuration = default!;
    [Dependency] private IEntityManager _entities = default!;
    [Dependency] private IGameTiming _timing = default!;

    private static readonly Color ReadoutColor = Color.FromHex("#F2EEE5");
    private static readonly Color MutedTextColor = Color.FromHex("#ABAAB8");
    private static readonly Color ReservedTextColor = Color.FromHex("#F29B9B");
    private static readonly Color CurrentReadoutColor = Color.FromHex("#A8F5F5");
    private static readonly Color StandbyReadoutColor = Color.FromHex("#608F94");
    private static readonly Color EmagReadoutColor = Color.FromHex("#FFE0A0");
    private static readonly Color EmagStandbyColor = Color.FromHex("#977647");
    private static readonly Color EmagLabelColor = Color.FromHex("#D3AD72");
    private static readonly StyleBoxFlat NormalRow = MakeRowBox(Color.Transparent);
    private static readonly StyleBoxFlat SelectedRow = MakeRowBox(Color.FromHex("#2E2D39"));
    private static readonly StyleBoxFlat HoveredRow = MakeRowBox(Color.FromHex("#252633"));
    private static readonly StyleBoxFlat SelectedHoveredRow = MakeRowBox(Color.FromHex("#373642"));
    private static readonly StyleBoxFlat SelectedMarker = new(Color.FromHex("#B79C65"));
    private static readonly StyleBoxFlat ClearMarker = new(Color.Transparent);

    private readonly List<FrequencyRow> _rows = [];
    private readonly Font[] _readoutFonts;
    private const int ReadoutWidth = 104;
    private const int ReadoutHeight = 36;
    private readonly StyleBoxTexture _greenKey;
    private readonly StyleBoxTexture _grayKey;
    private readonly NotoFontFamilyStack _fonts;
    private Font _rowNumberFont;
    private Font _compactRowNumberFont;
    private Font _rowSecondaryFont;
    private Control? _fitParent;
    private bool _viewportFitQueued;
    private int _viewportVerifyPasses;
    private float _deviceScale = 1f;

    private HandheldRadioUiState? _state;
    private bool _securitySkin;
    private bool _emagSkin;
    private PendingMutation? _pendingMutation;
    private static int _lastMutationId;
    private TimeSpan _nextMutationAt;
    private bool _initialTimedOut;
    private bool _awaitingResync;
    private int _resyncAttempts;
    private TimeSpan _nextResyncAt;
    private string? _feedbackKey;

    private readonly record struct PendingMutation(int Id, bool? Powered, int? Frequency, string Draft, TimeSpan Deadline);
    private static readonly TimeSpan MutationTimeout = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan MutationCooldown = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan ResyncInterval = TimeSpan.FromMilliseconds(500);
    private const int MaxResyncAttempts = 6;
    private const string NoResponseKey = "os-handheld-radio-no-response";
    private const string LoadingKey = "os-handheld-radio-loading";
    private const string SelectSound = "/Audio/Machines/quickbeep.ogg";
    private const string PowerSound = "/Audio/Machines/beep.ogg";
    private const string ConfirmSound = "/Audio/Machines/twobeep.ogg";
    private const string DeniedSound = "/Audio/Machines/buzz-sigh.ogg";

    internal event Action<bool, int>? PowerRequested;
    internal event Action<int, int>? TuneRequested;
    internal event Action? StateRequested;

    private sealed class FrequencyRow(
        ContainerButton button,
        PanelContainer marker,
        Label frequency,
        Label reservation,
        Label count)
    {
        public ContainerButton Button { get; } = button;
        public PanelContainer Marker { get; } = marker;
        public Label Frequency { get; } = frequency;
        public Label Reservation { get; } = reservation;
        public Label Count { get; } = count;
        public bool Current { get; set; }
    }

    /// <summary>
    /// Creates the radio face and wires the draft controls.
    /// </summary>
    public HandheldFrequencyRadioWindow()
    {
        IoCManager.InjectDependencies(this);
        RobustXamlLoader.Load(this);
        var cache = IoCManager.Resolve<IResourceCache>();
        _fonts = new NotoFontFamilyStack(cache);
        var fonts = _fonts;
        var segments = cache.GetResource<FontResource>("/Fonts/_Arcane/DSEG/DSEG7Classic-Regular.ttf");
        _readoutFonts = [new VectorFont(segments, 28), new VectorFont(segments, 26),
            new VectorFont(segments, 24), new VectorFont(segments, 22), new VectorFont(segments, 20),
            new VectorFont(segments, 18), new VectorFont(segments, 16), new VectorFont(segments, 14),
            new VectorFont(segments, 12), new VectorFont(segments, 10), new VectorFont(segments, 8)];
        _rowNumberFont = fonts.GetFont(15, FontKind.Bold);
        _compactRowNumberFont = fonts.GetFont(11, FontKind.Bold);
        _rowSecondaryFont = fonts.GetFont(13);
        _greenKey = MakeKey(cache, "key-green");
        _grayKey = MakeKey(cache, "key-gray");

        LayoutDevice();

        TitleLabel.FontOverride = fonts.GetFont(13, FontKind.Bold);
        TitleLabel.FontColorOverride = Color.FromHex("#302019");
        CurrentLabel.FontOverride = fonts.GetFont(10);
        CurrentLabel.FontColorOverride = Color.FromHex("#9BC8CF");
        EmagIndicator.FontOverride = fonts.GetFont(9, FontKind.Bold);
        EmagIndicator.FontColorOverride = EmagReadoutColor;
        CurrentFrequency.FontColorOverride = StandbyReadoutColor;
        CurrentFrequency.Text = "-";
        CurrentFrequency.FontOverride = FitReadout("-");
        CurrentFrequency.OutlineThicknessOverride = 0f;
        InputLabel.FontOverride = fonts.GetFont(13, FontKind.Bold);
        InputLabel.FontColorOverride = Color.FromHex("#C3C2CB");
        OccupiedLabel.FontOverride = fonts.GetFont(15, FontKind.Bold);
        OccupiedLabel.FontColorOverride = Color.FromHex("#D9BE78");

        ConfigureKey(PowerButton, _grayKey, fonts.GetFont(13, FontKind.Bold));
        ConfigureKey(ApplyButton, _grayKey, fonts.GetFont(13, FontKind.Bold));
        ConfigureKey(CloseButton, MakeKey(cache, "key-gold"), fonts.GetFont(14, FontKind.Bold));
        CloseButton.Text = "\u00D7";
        CloseButton.Label.FontColorOverride = Color.FromHex("#FFE7BC");
        PowerButton.MuteSounds = true;
        ApplyButton.MuteSounds = true;
        CloseButton.OnPressed += _ => Close();
        PowerButton.Text = "-";

        // The shell already provides the field bezel, so the editable native control only draws its contents.
        FrequencyInput.StyleBoxOverride = new StyleBoxFlat(Color.Transparent)
        {
            ContentMarginLeftOverride = 6,
            ContentMarginRightOverride = 5,
            ContentMarginTopOverride = 3,
            ContentMarginBottomOverride = 3
        };
        UpdateInputStyle();
        FeedbackPanel.PanelOverride = new StyleBoxFlat(Color.FromHex("#26212A"))
        {
            BorderColor = Color.FromHex("#755A52"),
            BorderThickness = new Thickness(1)
        };
        Feedback.Stylesheet = new Stylesheet([
            new StyleRule(new SelectorElement(typeof(RichTextLabel), null, null, null), [
                new StyleProperty("font", fonts.GetFont(11))
            ])
        ]);
        FrequencyInput.IsValid = text => text.Length <= 11;
        FrequencyInput.OnTextChanged += _ => DraftChanged();
        PowerButton.OnPressed += _ =>
        {
            if (_state is { } state)
                StartMutation(!state.Powered, null);
        };
        ApplyButton.OnPressed += _ =>
        {
            if (_state is { Powered: true } && TryGetDraft(out var frequency))
                StartMutation(null, frequency);
        };
        Translate();
        Render();
    }

    protected override void EnteredTree()
    {
        base.EnteredTree();
        _localization.CultureChanged += OnCultureChanged;
        _fitParent = Parent;
        if (_fitParent != null)
            _fitParent.OnResized += FitToViewport;
        FitToViewport();
    }

    protected override void ExitedTree()
    {
        if (_fitParent != null)
            _fitParent.OnResized -= FitToViewport;
        _fitParent = null;
        _viewportVerifyPasses = 0;
        _localization.CultureChanged -= OnCultureChanged;
        base.ExitedTree();
    }

    private void OnCultureChanged(CultureInfo previous, CultureInfo current)
    {
        Translate();
        Render();
    }

    private void Translate()
    {
        TitleLabel.Text = Loc.GetString(_securitySkin ? "os-handheld-radio-title-security" : "os-handheld-radio-title").ToUpperInvariant();
        PowerButton.ToolTip = Loc.GetString("os-handheld-radio-power");
        EmagIndicator.ToolTip = Loc.GetString("os-handheld-radio-emagged");
        EmagIndicator.Text = Loc.GetString("os-handheld-radio-emagged-indicator");
        CurrentLabel.Text = Loc.GetString("os-handheld-radio-current");
        InputLabel.Text = Loc.GetString("os-handheld-radio-new-frequency");
        ApplyButton.Text = Loc.GetString("os-handheld-radio-apply");
        OccupiedLabel.Text = Loc.GetString("os-handheld-radio-occupied");
    }

    internal void SetSecuritySkin(bool security)
    {
        if (_securitySkin == security)
            return;

        _securitySkin = security;
        ApplySkin();
    }

    private Color ActiveFrequencyColor => _emagSkin ? EmagReadoutColor : CurrentReadoutColor;
    private Color IdleFrequencyColor => _emagSkin ? EmagStandbyColor : StandbyReadoutColor;

    private void ApplySkin()
    {
        // The special casing follows only the authorized snapshot, not the item type or draft.
        var shell = _securitySkin
            ? (_emagSkin ? "handheld-shell-security-emagged" : "handheld-shell-security")
            : (_emagSkin ? "handheld-shell-emagged" : "handheld-shell");
        var key = _securitySkin ? "key-security" : "key-gold";
        DeviceShell.TexturePath = $"/Textures/_OpenSpace/Interface/Radio/{shell}.png";
        TitleLabel.FontColorOverride = Color.FromHex(_securitySkin ? "#F7E4DE" : "#302019");
        CloseButton.StyleBoxOverride = MakeKey(IoCManager.Resolve<IResourceCache>(), key);
        CurrentLabel.FontColorOverride = _emagSkin ? EmagLabelColor : Color.FromHex("#9BC8CF");
        CurrentFrequency.FontColorOverride = _state is { Powered: true } ? ActiveFrequencyColor : IdleFrequencyColor;
        EmagIndicator.Visible = _emagSkin;
        LayoutReadoutHeader();
        UpdateInputStyle();
        Translate();
    }

    private void PlayLocalSound(string path, float pitch = 1f)
    {
        var gain = Math.Clamp(_configuration.GetCVar(CCVars.InterfaceVolume), 0f, 1f) * 0.32f;
        if (gain <= 0f)
            return;

        var parameters = AudioParams.Default.WithVolume(SharedAudioSystem.GainToVolume(gain)).WithPitchScale(pitch);
        _entities.System<ContentAudioSystem>().MarkInterfaceAudio(
            _entities.System<AudioSystem>().PlayGlobal(new SoundPathSpecifier(path), Filter.Local(), false, parameters));
    }

    private bool CanMutate => _state != null && _pendingMutation == null && !_awaitingResync
        && (_nextMutationAt == TimeSpan.Zero || _timing.RealTime >= _nextMutationAt);

    // All UI handlers and result processing run on the game thread; never reuse an ID on reopen.
    private static int NextMutationId()
    {
        _lastMutationId = unchecked(_lastMutationId + 1);
        if (_lastMutationId == 0)
            _lastMutationId = 1;

        return _lastMutationId;
    }

    private void StartMutation(bool? powered, int? frequency)
    {
        if (!CanMutate)
            return;

        var id = NextMutationId();
        _pendingMutation = new PendingMutation(id, powered, frequency, FrequencyInput.Text, _timing.RealTime + MutationTimeout);
        _feedbackKey = null;
        RefreshForm();
        if (powered is { } power)
            PowerRequested?.Invoke(power, id);
        else if (frequency is { } tune)
            TuneRequested?.Invoke(tune, id);
    }

    protected override void FrameUpdate(FrameEventArgs args)
    {
        base.FrameUpdate(args);
        if (_viewportVerifyPasses > 0 && !_viewportFitQueued)
        {
            _viewportVerifyPasses--;
            UserInterfaceManager.DeferAction(VerifyViewportBounds);
        }

        var now = _timing.RealTime;
        if (_pendingMutation is { } pending && now >= pending.Deadline)
        {
            _pendingMutation = null;
            // Do not continue operating on potentially stale authoritative data.
            _awaitingResync = true;
            _resyncAttempts = 0;
            _nextResyncAt = now;
            _feedbackKey = LoadingKey;
            RefreshForm();
        }

        if (_awaitingResync && now >= _nextResyncAt)
        {
            if (_resyncAttempts < MaxResyncAttempts)
            {
                _resyncAttempts++;
                _nextResyncAt = now + ResyncInterval;
                StateRequested?.Invoke();
            }
            else if (_feedbackKey != NoResponseKey)
            {
                _feedbackKey = NoResponseKey;
                RefreshForm();
            }
        }

        if (_nextMutationAt != TimeSpan.Zero && now >= _nextMutationAt)
        {
            _nextMutationAt = TimeSpan.Zero;
            RefreshForm();
        }
    }

    internal void ShowInitialTimeout()
    {
        if (_state != null)
            return;

        _initialTimedOut = true;
        Render();
    }

    internal bool AcceptMutationResult(HandheldRadioMutationResultMessage result)
    {
        if (_pendingMutation is not { } pending || pending.Id != result.RequestId)
            return false;

        _pendingMutation = null;
        _nextMutationAt = _timing.RealTime + MutationCooldown;
        // Update from the matching authoritative result, never from a stale or unrelated request.
        DisplayState(result.State);
        if (result.Accepted)
        {
            if (pending.Powered is { } power && power == result.State.Powered)
                PlayLocalSound(PowerSound, power ? 1.15f : 0.8f);
            else if (pending.Frequency == result.State.Frequency)
                PlayLocalSound(ConfirmSound);
        }
        else if (pending.Powered.HasValue || FrequencyInput.Text == pending.Draft)
        {
            _feedbackKey = pending.Powered.HasValue ? "os-handheld-radio-power-denied" : "os-handheld-radio-denied";
            PlayLocalSound(DeniedSound);
        }

        RefreshForm();
        return true;
    }

    /// <summary>
    /// Refreshes the device without replacing an unfinished edit during occupancy updates.
    /// </summary>
    public void DisplayState(HandheldRadioUiState state)
    {
        if (_awaitingResync)
        {
            _awaitingResync = false;
            _resyncAttempts = 0;
            _nextResyncAt = TimeSpan.Zero;
            _feedbackKey = null;
        }

        _initialTimedOut = false;
        if (_state == null || FrequencyInput.Text == Number(_state.Frequency))
            FrequencyInput.Text = Number(state.Frequency);

        if (_state?.Frequency != state.Frequency || _state?.Powered != state.Powered)
            _feedbackKey = null;

        _state = state;
        Render();
    }

    private void Render()
    {
        if (_state is not { } state)
        {
            EmptyMessage.SetMessage(Loc.GetString(_initialTimedOut ? NoResponseKey : LoadingKey));
            return;
        }

        if (_emagSkin != state.Emagged)
        {
            _emagSkin = state.Emagged;
            ApplySkin();
        }
        PowerButton.Disabled = !CanMutate;
        PowerButton.Text = Loc.GetString(state.Powered ? "os-handheld-radio-on" : "os-handheld-radio-off");
        PowerButton.StyleBoxOverride = state.Powered ? _greenKey : _grayKey;
        PowerButton.Label.FontColorOverride = state.Powered ? ReadoutColor : MutedTextColor;

        var current = Number(state.Frequency);
        CurrentFrequency.Text = current;
        CurrentFrequency.FontColorOverride = state.Powered ? ActiveFrequencyColor : IdleFrequencyColor;
        CurrentFrequency.FontOverride = FitReadout(current);
        FrequencyInput.Editable = state.Powered && state.AllowedRanges.Length != 0;
        UpdateRangeHint(state.AllowedRanges);
        RenderRows(state);
        RefreshForm();
    }

    // Choose a size using the engine's actual glyph metrics, reserving room for every segment.
    private Font FitReadout(string value)
    {
        var scale = CurrentFrequency.UIScale;
        var width = MathF.Floor(ReadoutWidth * _deviceScale * scale) - 2;
        var height = MathF.Floor(ReadoutHeight * _deviceScale * scale) - 2;
        foreach (var font in _readoutFonts)
        {
            if (font.GetHeight(scale) > height)
                continue;

            var advance = 0;
            foreach (var rune in value.EnumerateRunes())
                advance += font.GetCharMetrics(rune, scale)?.Advance ?? 0;

            if (advance <= width)
                return font;
        }

        return _readoutFonts[^1];
    }

    private void RenderRows(HandheldRadioUiState state)
    {
        var count = state.Powered ? state.Frequencies.Length : 0;
        FrequencyScroll.Visible = count != 0;
        EmptyMessage.Visible = count == 0;
        if (count == 0)
            EmptyMessage.SetMessage(Loc.GetString(state.Powered ? "os-handheld-radio-empty" : "os-handheld-radio-offline"));

        // Reuse visible slots so a change in count does not rebuild the scroller or reset its position.
        while (_rows.Count > count)
        {
            FrequencyList.RemoveChild(_rows[^1].Button);
            _rows.RemoveAt(_rows.Count - 1);
        }

        for (var i = 0; i < count; i++)
        {
            var row = state.Frequencies[i];
            var view = i < _rows.Count ? _rows[i] : AddRow(i);
            view.Current = row.Frequency == state.Frequency;
            view.Marker.PanelOverride = view.Current ? SelectedMarker : ClearMarker;
            view.Button.StyleBoxOverride = RowBox(view.Current, view.Button.IsHovered);
            view.Frequency.Text = Number(row.Frequency);
            view.Frequency.FontOverride = view.Frequency.Text.Length > 6 ? _compactRowNumberFont : _rowNumberFont;
            view.Frequency.FontColorOverride = row.Reserved ? ReservedTextColor : ReadoutColor;
            view.Reservation.Text = row.Reserved ? Loc.GetString("os-handheld-radio-reserved") : string.Empty;
            view.Reservation.Visible = row.Reserved;
            view.Count.Text = "(" + Number(row.Count) + ")";
            view.Count.FontColorOverride = MutedTextColor;

            var description = Loc.GetString("os-handheld-radio-row", ("frequency", Number(row.Frequency)), ("count", Number(row.Count)));
            var hint = Loc.GetString("os-handheld-radio-pick-tooltip");
            view.Button.ToolTip = description + "\n" + (view.Current ? Loc.GetString("os-handheld-radio-current-marker") + "\n" : string.Empty) + hint;
        }
    }

    private FrequencyRow AddRow(int index)
    {
        var button = new ContainerButton { HorizontalExpand = true, MinHeight = 29, StyleBoxOverride = NormalRow, MuteSounds = true };
        var content = new BoxContainer { SeparationOverride = 4, HorizontalExpand = true };
        var marker = new PanelContainer
        {
            Name = "FrequencyMarker",
            SetWidth = 3,
            VerticalExpand = true,
            PanelOverride = ClearMarker
        };
        var frequency = new Label
        {
            Name = "FrequencyText",
            MinWidth = 40,
            VerticalAlignment = VAlignment.Center,
            FontOverride = _rowNumberFont
        };
        var reservation = new Label
        {
            Name = "FrequencyReservation",
            VerticalAlignment = VAlignment.Center,
            FontColorOverride = ReservedTextColor
        };
        var count = new Label
        {
            Name = "FrequencyCount",
            VerticalAlignment = VAlignment.Center
        };

        content.AddChild(marker);
        content.AddChild(frequency);
        content.AddChild(reservation);
        content.AddChild(new Control { HorizontalExpand = true });
        content.AddChild(count);
        button.AddChild(content);

        var view = new FrequencyRow(button, marker, frequency, reservation, count);
        button.OnMouseEntered += _ => button.StyleBoxOverride = RowBox(view.Current, true);
        button.OnMouseExited += _ => button.StyleBoxOverride = RowBox(view.Current, false);
        button.OnPressed += _ =>
        {
            if (_state is not { Powered: true } state || index >= state.Frequencies.Length)
                return;

            FrequencyInput.Text = Number(state.Frequencies[index].Frequency);
            DraftChanged();
            PlayLocalSound(SelectSound);
        };
        FrequencyList.AddChild(button);
        _rows.Add(view);
        LayoutRow(view);
        return view;
    }

    private void LayoutDevice()
    {
        BodyLayout.SetSize = new Vector2(240, 486) * _deviceScale;
        Place(DeviceShell, 0, 0, 240, 486);
        Place(TitleLabel, 25, 102, 164, 22);
        Place(CloseButton, 196, 101, 19, 21);
        LayoutReadoutHeader();
        Place(CurrentFrequency, 40, 162, ReadoutWidth, ReadoutHeight);
        Place(PowerButton, 146, 164, 54, 30);
        Place(InputLabel, 24, 228, 192, 25);
        Place(FrequencyInput, 24, 253, 75, 31);
        Place(ApplyButton, 104, 253, 112, 31);
        Place(OccupiedLabel, 24, 293, 192, 26);
        Place(FrequencyScroll, 26, 325, 188, 91);
        Place(EmptyMessage, 32, 331, 176, 79);
        Place(FeedbackPanel, 22, 420, 196, 44);
        EmptyMessage.MaxWidth = 176 * _deviceScale;
        Feedback.MaxWidth = 186 * _deviceScale;
        Feedback.Margin = new Thickness(5 * _deviceScale, 3 * _deviceScale);
    }

    private void LayoutReadoutHeader()
    {
        Place(CurrentLabel, 40, 142, _emagSkin ? 108 : 146, 21);
        Place(EmagIndicator, 151, 142, 51, 21);
    }

    private int ScaleFont(int original) => Math.Max(6, (int) MathF.Round(original * _deviceScale));

    private void UpdateDeviceFonts()
    {
        _rowNumberFont = _fonts.GetFont(ScaleFont(15), FontKind.Bold);
        _compactRowNumberFont = _fonts.GetFont(ScaleFont(11), FontKind.Bold);
        _rowSecondaryFont = _fonts.GetFont(ScaleFont(13));
        TitleLabel.FontOverride = _fonts.GetFont(ScaleFont(13), FontKind.Bold);
        CurrentLabel.FontOverride = _fonts.GetFont(ScaleFont(10));
        EmagIndicator.FontOverride = _fonts.GetFont(ScaleFont(9), FontKind.Bold);
        InputLabel.FontOverride = _fonts.GetFont(ScaleFont(13), FontKind.Bold);
        OccupiedLabel.FontOverride = _fonts.GetFont(ScaleFont(15), FontKind.Bold);
        CloseButton.Label.FontOverride = _fonts.GetFont(ScaleFont(14), FontKind.Bold);
        PowerButton.Label.FontOverride = _fonts.GetFont(ScaleFont(13), FontKind.Bold);
        ApplyButton.Label.FontOverride = _fonts.GetFont(ScaleFont(13), FontKind.Bold);
        UpdateInputStyle();
        Feedback.Stylesheet = new Stylesheet([
            new StyleRule(new SelectorElement(typeof(RichTextLabel), null, null, null), [
                new StyleProperty("font", _fonts.GetFont(ScaleFont(11)))
            ])
        ]);
        EmptyMessage.Stylesheet = new Stylesheet([
            new StyleRule(new SelectorElement(typeof(RichTextLabel), null, null, null), [
                new StyleProperty("font", _rowSecondaryFont)
            ])
        ]);
        foreach (var row in _rows)
            LayoutRow(row);
    }

    private void UpdateInputStyle()
    {
        FrequencyInput.Stylesheet = new Stylesheet([
            new StyleRule(new SelectorElement(typeof(LineEdit), null, null, null), [
                new StyleProperty("font", _fonts.GetFont(ScaleFont(15), FontKind.Bold)),
                new StyleProperty("font-color", ActiveFrequencyColor),
                new StyleProperty(LineEdit.StylePropertyCursorColor, ActiveFrequencyColor),
                new StyleProperty(LineEdit.StylePropertySelectionColor, Color.FromHex(_emagSkin ? "#6D4D27" : "#315E66"))
            ]),
            new StyleRule(new SelectorElement(typeof(LineEdit), [LineEdit.StyleClassLineEditNotEditable], null, null), [
                new StyleProperty("font-color", IdleFrequencyColor)
            ])
        ]);
    }

    private void LayoutRow(FrequencyRow row)
    {
        row.Button.MinHeight = 29 * _deviceScale;
        row.Marker.SetWidth = 3 * _deviceScale;
        ((BoxContainer) row.Button.GetChild(0)).SeparationOverride = Math.Max(1, (int) MathF.Round(4 * _deviceScale));
        row.Frequency.MinWidth = 40 * _deviceScale;
        row.Frequency.FontOverride = (row.Frequency.Text?.Length ?? 0) > 6 ? _compactRowNumberFont : _rowNumberFont;
        row.Reservation.FontOverride = _rowSecondaryFont;
        row.Count.FontOverride = _rowSecondaryFont;
    }

    /// <summary>
    /// Fits only the receiver to the viewport after the engine has applied queued layout.
    /// </summary>
    internal void FitToViewport()
    {
        if (Parent == null || _viewportFitQueued)
            return;

        // BaseWindow also repositions on parent resize, which can run inside Arrange.
        // Defer until both that callback and the parent/child layout have completed.
        _viewportFitQueued = true;
        UserInterfaceManager.DeferAction(ApplyViewportFit);
    }

    private static Vector2 ViewportSize(Control parent) =>
        Vector2.Min(parent.Size, (Vector2) parent.PixelSize / parent.UIScale);

    private void ApplyViewportFit()
    {
        _viewportFitQueued = false;
        if (Parent is not { } parent)
            return;

        var viewport = ViewportSize(parent);
        if (viewport.X <= 0 || viewport.Y <= 0)
            return;

        var fit = Math.Clamp(MathF.Min((viewport.X - 8) / 240f, (viewport.Y - 8) / 486f), 0.1f, 1f);
        if (MathF.Abs(fit - _deviceScale) > 0.0001f)
        {
            _deviceScale = fit;
            var size = new Vector2(240, 486) * fit;
            MinSize = size;
            MaxSize = size;
            SetSize = size;
            LayoutDevice();
            UpdateDeviceFonts();
        }

        CurrentFrequency.FontOverride = FitReadout(CurrentFrequency.Text ?? "-");
        SetWindowBounds(ClampToViewport(Position, SetSize, viewport), SetSize);
        // The size/anchor changes above are arranged on a subsequent frame. Verify
        // actual bounds then, with a small finite budget, rather than pinning a dragged window.
        _viewportVerifyPasses = 2;
    }

    private void VerifyViewportBounds()
    {
        if (_viewportFitQueued || Parent is not { } parent)
            return;

        var viewport = ViewportSize(parent);
        if (viewport.X <= 0 || viewport.Y <= 0)
            return;

        var clamped = ClampToViewport(Position, Size, viewport);
        if (clamped == Position && Vector2.DistanceSquared(Size, SetSize) < 0.0001f)
        {
            _viewportVerifyPasses = 0;
            return;
        }

        SetWindowBounds(ClampToViewport(Position, SetSize, viewport), SetSize);
        parent.InvalidateArrange();
    }

    private static Vector2 ClampToViewport(Vector2 position, Vector2 size, Vector2 viewport) =>
        Vector2.Clamp(position, Vector2.Zero, Vector2.Max(viewport - size, Vector2.Zero));

    private void SetWindowBounds(Vector2 position, Vector2 size)
    {
        // SetPosition alone only translates the old anchor rectangle. After shrinking,
        // ArrangeCore can center our new SetSize inside that stale rectangle and clip the shell.
        if (Position != position)
            LayoutContainer.SetPosition(this, position);
        LayoutContainer.SetAnchorPreset(this, LayoutContainer.LayoutPreset.TopLeft);
        LayoutContainer.SetMarginLeft(this, position.X);
        LayoutContainer.SetMarginTop(this, position.Y);
        LayoutContainer.SetMarginRight(this, position.X + size.X);
        LayoutContainer.SetMarginBottom(this, position.Y + size.Y);
        LayoutContainer.SetGrowHorizontal(this, LayoutContainer.GrowDirection.Constrain);
        LayoutContainer.SetGrowVertical(this, LayoutContainer.GrowDirection.Constrain);
    }

    private void ClampPosition()
    {
        if (Parent is not { } parent)
            return;

        var viewport = ViewportSize(parent);
        if (viewport.X <= 0 || viewport.Y <= 0)
            return;

        var clamped = ClampToViewport(Position, SetSize, viewport);
        if (clamped != Position)
            SetWindowBounds(clamped, SetSize);
    }

    protected override void UIScaleChanged()
    {
        base.UIScaleChanged();
        if (Parent != null)
            FitToViewport();
    }

    protected override void MouseMove(GUIMouseMoveEventArgs args)
    {
        base.MouseMove(args);
        ClampPosition();
    }

    // Absolute anchors register native interactive controls to the illustrated device bezel.
    private void Place(Control control, int x, int y, int width, int height)
    {
        LayoutContainer.SetAnchorPreset(control, LayoutContainer.LayoutPreset.TopLeft);
        LayoutContainer.SetMarginLeft(control, x * _deviceScale);
        LayoutContainer.SetMarginTop(control, y * _deviceScale);
        LayoutContainer.SetMarginRight(control, (x + width) * _deviceScale);
        LayoutContainer.SetMarginBottom(control, (y + height) * _deviceScale);
        LayoutContainer.SetGrowHorizontal(control, LayoutContainer.GrowDirection.Constrain);
        LayoutContainer.SetGrowVertical(control, LayoutContainer.GrowDirection.Constrain);
        control.SetSize = new Vector2(width, height) * _deviceScale;
    }

    private static StyleBoxTexture MakeKey(IResourceCache cache, string name)
    {
        var box = new StyleBoxTexture
        {
            Texture = cache.GetResource<TextureResource>($"/Textures/_OpenSpace/Interface/Radio/{name}.png").Texture,
            ContentMarginLeftOverride = 3,
            ContentMarginRightOverride = 3,
            ContentMarginTopOverride = 2,
            ContentMarginBottomOverride = 2
        };
        box.SetPatchMargin(StyleBox.Margin.All, 5);
        return box;
    }

    private static void ConfigureKey(Button button, StyleBoxTexture box, Font font)
    {
        button.StyleBoxOverride = box;
        button.ModulateSelfOverride = Color.White;
        button.Label.FontOverride = font;
        button.Label.FontColorOverride = ReadoutColor;
        button.OnMouseEntered += _ => button.ModulateSelfOverride = Color.FromHex("#E8E8E8");
        button.OnMouseExited += _ => button.ModulateSelfOverride = Color.White;
    }

    protected override DragMode GetDragModeFor(Vector2 relativeMousePos) =>
        relativeMousePos.Y / _deviceScale is >= 84 and < 137 ? DragMode.Move : DragMode.None;

    protected override bool HasPoint(Vector2 point)
    {
        if (!base.HasPoint(point))
            return false;

        var local = point / _deviceScale;
        return (local.X is >= 5 and <= 235 && local.Y is >= 84 and <= 476)
            || (local.X is >= 173 and <= 202 && local.Y < 84)
            || (local.X is >= 44 and <= 63 && local.Y is >= 64 and < 84);
    }

    private static StyleBoxFlat MakeRowBox(Color color) => new(color)
    {
        BorderColor = Color.FromHex("#30313D"),
        BorderThickness = new Thickness(0, 0, 0, 1),
        ContentMarginLeftOverride = 0,
        ContentMarginRightOverride = 6,
        ContentMarginTopOverride = 1,
        ContentMarginBottomOverride = 1
    };

    private static StyleBoxFlat RowBox(bool current, bool hovered) =>
        current ? (hovered ? SelectedHoveredRow : SelectedRow) : (hovered ? HoveredRow : NormalRow);

    private void DraftChanged()
    {
        if (!_awaitingResync)
            _feedbackKey = null;

        RefreshForm();
    }

    private void RefreshForm()
    {
        if (_state is not { } state)
            return;

        var valid = TryGetDraft(out var frequency);
        PowerButton.Disabled = !CanMutate;
        ApplyButton.Disabled = !CanMutate || !state.Powered || !valid || frequency == state.Frequency;
        ApplyButton.StyleBoxOverride = ApplyButton.Disabled ? _grayKey : _greenKey;
        ApplyButton.Label.FontColorOverride = ApplyButton.Disabled ? MutedTextColor : ReadoutColor;
        var noRanges = state.AllowedRanges.Length == 0;
        Feedback.Visible = _feedbackKey != null || state.Powered && (noRanges || !valid && FrequencyInput.Text.Length != 0);
        FeedbackPanel.Visible = Feedback.Visible;
        if (Feedback.Visible)
        {
            var error = Loc.GetString(_feedbackKey ?? (noRanges ? "os-handheld-radio-no-available-frequencies" : "os-handheld-radio-invalid"));
            Feedback.SetMessage(error, _feedbackKey == LoadingKey ? MutedTextColor : ReservedTextColor);
            FeedbackPanel.ToolTip = error;
        }
    }

    private bool TryGetDraft(out int frequency)
    {
        if (!int.TryParse(FrequencyInput.Text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out frequency)
            || _state is not { } state)
            return false;

        foreach (var range in state.AllowedRanges)
        {
            if (frequency >= range.Start && frequency <= range.End)
                return true;
        }

        return false;
    }

    private void UpdateRangeHint(HandheldRadioFrequencyRange[] ranges)
    {
        // This is the viewer-filtered plan, including free frequencies. Do not infer hidden
        // ranges from occupied rows, or display the server's overall configured bounds.
        if (ranges.Length == 0)
        {
            FrequencyInput.PlaceHolder = string.Empty;
            FrequencyInput.ToolTip = Loc.GetString("os-handheld-radio-no-available-frequencies");
            return;
        }

        var formatted = new string[ranges.Length];
        for (var i = 0; i < ranges.Length; i++)
            formatted[i] = FormatRange(ranges[i]);
        FrequencyInput.ToolTip = Loc.GetString("os-handheld-radio-range", ("ranges", string.Join(", ", formatted)));
        FrequencyInput.PlaceHolder = formatted.Length == 1 && formatted[0].Length <= 7
            ? formatted[0]
            : Loc.GetString("os-handheld-radio-frequency-placeholder");
    }

    private static string FormatRange(HandheldRadioFrequencyRange range) => range.Start == range.End
        ? Number(range.Start)
        : Number(range.Start) + "\u2013" + Number(range.End);

    private static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);
}
