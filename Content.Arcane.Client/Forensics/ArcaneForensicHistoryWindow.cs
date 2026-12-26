using System.Globalization;
using System.Linq;
using System.Threading;
using Content.Arcane.Shared.Forensics;
using Content.Client.Localizations;
using Content.Client.Stylesheets;
using Content.Client.UserInterface.Controls;
using Content.Shared.Guidebook;
using Robust.Shared.Timing;

namespace Content.Arcane.Client.Forensics;

public sealed class ArcaneForensicHistoryWindow : FancyWindow
{
    private const float WideLayoutWidth = 625;
    private const float SelectionTimeout = 1.5f;

    private readonly DynamicLocalizationManager _localization = IoCManager.Resolve<DynamicLocalizationManager>();
    private readonly SpriteSystem _sprites = IoCManager.Resolve<IEntityManager>().System<SpriteSystem>();
    private readonly BoxContainer _entries = Column(2);
    private readonly BoxContainer _report = Column(7);
    private readonly BoxContainer _device = Column(4);
    private readonly BoxContainer _tray = Column(4);
    private readonly TextureRect _deviceIcon = Icon(44);
    private readonly Label _historyHeading = Heading();
    private readonly Label _reportHeading = Heading();
    private readonly RichTextLabel _selectionHint = new();
    private readonly Button _clear = new();
    private readonly Button _print = new();
    private readonly Button _analyze = new();
    private readonly Button _compare = new();
    private readonly BoxContainer _confirmation = new() { SeparationOverride = 5 };
    private readonly Control _confirmPanel;
    private readonly PanelContainer _trayPanel;
    private readonly RichTextLabel _warning = new() { HorizontalExpand = true };
    private readonly Button _cancel = new() { HorizontalExpand = true };
    private readonly Button _confirm = new() { HorizontalExpand = true };
    private readonly BoxContainer _body = Column(8);
    private readonly ScrollContainer _logScroll = Scroll();
    private readonly ScrollContainer _reportScroll = Scroll();
    private readonly PanelContainer _historyPanel;
    private readonly HashSet<string> _folded = [];
    private ForensicHistoryView? _history;
    private ForensicScanSummary[]? _renderedEntries;
    private bool _wide;
    private int _confirmationVersion;
    private static int _lastSelectionRequest;
    private int _pendingSelection;
    private float _selectionTimeLeft;
    private bool _resyncing;
    private bool _selectionUnconfirmed;

    private bool SelectionReady => _pendingSelection == 0 && !_selectionUnconfirmed;

    public event Action<ForensicHistoryCommand>? Command;

    public ArcaneForensicHistoryWindow()
    {
        SetSize = new Vector2(700, 555);
        MinSize = new Vector2(355, 410);
        HelpGuidebookIds = new List<ProtoId<GuideEntryPrototype>> { new("ArcaneForensicEquipmentGuide") };

        var root = Column(7);
        root.Margin = new Thickness(8);
        root.VerticalExpand = true;
        ContentsContainer.AddChild(root);

        var header = new BoxContainer { SeparationOverride = 10, HorizontalExpand = true, Margin = new Thickness(7) };
        header.AddChild(_deviceIcon);
        header.AddChild(_device);
        root.AddChild(Panel(header, StyleClass.PanelDark));

        var tray = Column(5);
        tray.Margin = new Thickness(7);
        tray.AddChild(_tray);
        tray.AddChild(_analyze);
        _trayPanel = Panel(tray, StyleClass.PanelLight);
        root.AddChild(_trayPanel);

        var confirmation = Column(4);
        confirmation.Margin = new Thickness(7);
        confirmation.AddChild(_warning);
        _confirmation.AddChild(_cancel);
        _confirmation.AddChild(_confirm);
        confirmation.AddChild(_confirmation);
        _confirmPanel = Panel(confirmation, StyleClass.PanelDark);
        root.AddChild(_confirmPanel);
        SetConfirmation(false);

        _clear.OnPressed += _ =>
        {
            if (_history == null)
                return;
            _confirmationVersion = _history.Version;
            SetConfirmation(true);
        };
        _cancel.OnPressed += _ => SetConfirmation(false);
        _confirm.OnPressed += _ =>
        {
            SetConfirmation(false);
            Command?.Invoke(new ForensicHistoryCommand(ForensicHistoryAction.Clear, version: _confirmationVersion));
        };
        _print.OnPressed += _ =>
        {
            if (SelectionReady && _history?.Detail is { Summary.Analyzed: true } detail)
                Command?.Invoke(new ForensicHistoryCommand(ForensicHistoryAction.Print, detail.Summary.Id));
        };
        _analyze.OnPressed += _ =>
        {
            if (_history is { CanAnalyze: true, Tray: { SampleId: > 0 } tray })
                Command?.Invoke(new ForensicHistoryCommand(ForensicHistoryAction.Analyze, expectedSampleId: tray.SampleId));
        };
        _compare.OnPressed += _ =>
        {
            if (SelectionReady && _history?.Detail is { Summary.Analyzed: true } detail)
                Command?.Invoke(new ForensicHistoryCommand(ForensicHistoryAction.CompareControl, detail.Summary.Id));
        };

        _logScroll.MinHeight = 65;
        _logScroll.MaxHeight = 110;
        _logScroll.AddChild(_entries);

        var history = Column(5);
        history.Margin = new Thickness(7);
        history.VerticalExpand = true;
        history.AddChild(_historyHeading);
        history.AddChild(_logScroll);
        history.AddChild(_clear);
        _historyPanel = Panel(history, StyleClass.PanelDark);
        _body.AddChild(_historyPanel);

        _report.Margin = new Thickness(0, 0, 5, 0);
        _reportScroll.VerticalExpand = true;
        _reportScroll.AddChild(_report);
        var details = Column(6);
        details.Margin = new Thickness(8);
        details.VerticalExpand = true;
        details.AddChild(_reportHeading);
        details.AddChild(_selectionHint);
        details.AddChild(_reportScroll);
        details.AddChild(_compare);
        details.AddChild(_print);
        var detailsPanel = Panel(details, StyleClass.PanelLight);
        detailsPanel.VerticalExpand = true;
        _body.AddChild(detailsPanel);
        _body.VerticalExpand = true;
        _body.OnResized += UpdateLayout;
        root.AddChild(_body);
        UpdateText(refreshEntries: true);
    }

    protected override void EnteredTree()
    {
        base.EnteredTree();
        _localization.CultureChanged += OnCultureChanged;
    }

    protected override void ExitedTree()
    {
        _localization.CultureChanged -= OnCultureChanged;
        _selectionUnconfirmed |= _pendingSelection != 0;
        StopSelection();
        base.ExitedTree();
    }

    private void OnCultureChanged(CultureInfo before, CultureInfo after) => UpdateText(refreshEntries: true);

    /// <summary>
    /// Applies a server snapshot. Only the matching selection response releases the pending action lock.
    /// </summary>
    internal void UpdateHistory(ForensicHistoryView history)
    {
        if (history.SelectionRequest != 0)
        {
            if (history.SelectionRequest != _pendingSelection)
                return;

            StopSelection();
            _selectionUnconfirmed = false;
        }

        if (_history?.Detail?.Summary.Id != history.Detail?.Summary.Id)
        {
            _folded.Clear();
            _reportScroll.VScroll = 0;
            _reportScroll.VScrollTarget = 0;
        }

        if (_confirmPanel.Visible && history.Version != _confirmationVersion)
            SetConfirmation(false);

        _history = history;
        UpdateText(refreshEntries: _renderedEntries == null || !_renderedEntries.SequenceEqual(history.Entries));
    }

    internal void SelectionRejected(int request)
    {
        if (_pendingSelection == 0 || request != _pendingSelection)
            return;

        StopSelection();
        UpdateText(refreshEntries: false);
    }

    protected override void FrameUpdate(FrameEventArgs args)
    {
        base.FrameUpdate(args);
        if (_pendingSelection == 0)
            return;

        _selectionTimeLeft -= args.DeltaSeconds;
        if (_selectionTimeLeft > 0)
            return;

        _selectionUnconfirmed = true;
        if (!_resyncing)
        {
            // Validate the server's current selection, not the old click.
            RequestSelection(entry: 0, resync: true);
            return;
        }

        // Even a lost resync response must let the player choose again.
        // Printing/comparison still require a matching authoritative response.
        StopSelection();
        UpdateText(refreshEntries: false);
    }

    private void StopSelection()
    {
        _pendingSelection = 0;
        _resyncing = false;
        _selectionTimeLeft = 0;
    }

    private void SelectEntry(int entry)
    {
        if (_pendingSelection != 0 || !_selectionUnconfirmed && _history?.Detail?.Summary.Id == entry)
            return;

        RequestSelection(entry, resync: false);
    }

    private void RequestSelection(int entry, bool resync)
    {
        if (Command == null)
            return;

        _resyncing = resync;
        _selectionTimeLeft = SelectionTimeout;
        _pendingSelection = Interlocked.Increment(ref _lastSelectionRequest);
        _selectionHint.Visible = false;
        _compare.Disabled = _print.Disabled = true;
        Command.Invoke(new ForensicHistoryCommand(ForensicHistoryAction.Select, entry, selectionRequest: _pendingSelection));
    }

    private void UpdateLayout()
    {
        var wide = _body.Width >= WideLayoutWidth;
        if (_wide == wide)
            return;

        _wide = wide;
        _body.Orientation = wide ? BoxContainer.LayoutOrientation.Horizontal : BoxContainer.LayoutOrientation.Vertical;
        _historyPanel.HorizontalExpand = !wide;
        _historyPanel.VerticalExpand = wide;
        _historyPanel.MinWidth = wide ? 208 : 0;
        _historyPanel.MaxWidth = wide ? 224 : float.PositiveInfinity;
        _logScroll.VerticalExpand = wide;
        _logScroll.MaxHeight = wide ? float.PositiveInfinity : 110;
    }

    private void SetConfirmation(bool visible) => _confirmPanel.Visible = visible;

    private void UpdateText(bool refreshEntries)
    {
        var microscope = _history?.Microscope == true;
        var advanced = _history?.Advanced == true;
        Title = Loc.GetString(microscope ? "arcane-forensic-microscope-title" : advanced
            ? "arcane-forensic-advanced-title" : "arcane-forensic-scanner-title");
        _historyHeading.Text = Loc.GetString("arcane-forensic-history-heading");
        _print.Text = Loc.GetString("arcane-forensic-print-selected");
        _clear.Text = Loc.GetString("arcane-forensic-clear");
        _analyze.Text = Loc.GetString("arcane-forensic-analyze");
        _compare.Text = Loc.GetString("arcane-forensic-control-compare");
        _compare.ToolTip = Loc.GetString("arcane-forensic-control-compare-hint");
        _cancel.Text = Loc.GetString("arcane-forensic-cancel");
        _confirm.Text = Loc.GetString("arcane-forensic-confirm");
        SetText(_warning, Loc.GetString("arcane-forensic-clear-warning"));

        _deviceIcon.Texture = Sprite(microscope ? "ArcaneForensicMicroscope" : advanced ? "ArcaneAdvancedForensicScanner" : "ForensicScanner");
        _device.DisposeAllChildren();
        _device.AddChild(Heading(Loc.GetString(microscope ? "arcane-forensic-mode-lab" : advanced
            ? "arcane-forensic-mode-advanced" : "arcane-forensic-mode-field")));
        AddText(_device, Loc.GetString(microscope ? "arcane-forensic-mode-lab-help" : advanced
            ? "arcane-forensic-mode-advanced-help" : "arcane-forensic-mode-field-help"));

        _trayPanel.Visible = microscope;
        _analyze.Disabled = _history?.CanAnalyze != true;
        if (microscope)
            ShowTray(_history?.Tray);

        if (refreshEntries)
            BuildEntries();

        foreach (var child in _entries.Children)
        {
            if (child is HistoryButton row)
                row.Pressed = row.Entry == _history?.Detail?.Summary.Id;
        }

        _clear.Disabled = _history is not { Entries.Length: > 0 };
        _compare.Visible = _history?.Detail is { Summary.Analyzed: true, Fingerprints.Length: > 0 };
        _compare.Disabled = !SelectionReady;
        _print.Disabled = !SelectionReady || _history?.Detail?.Summary.Analyzed != true || _history?.Tray is { Powered: false };
        _selectionHint.Visible = _pendingSelection == 0 && _selectionUnconfirmed;
        if (_selectionHint.Visible)
            SetText(_selectionHint, Loc.GetString("arcane-forensic-selection-retry"));
        _report.DisposeAllChildren();
        if (_history?.Detail is { } detail)
            ShowReport(detail);
        else
        {
            _reportHeading.Text = Loc.GetString("arcane-forensic-result-title");
            AddText(_report, Loc.GetString("arcane-forensic-result-empty"));
        }
    }

    private void ShowTray(ForensicTrayView? view)
    {
        _tray.DisposeAllChildren();
        var key = view switch
        {
            null => "arcane-forensic-tray-sync",
            { Powered: false } => "arcane-forensic-tray-unpowered",
            { Analyzing: true } => "arcane-forensic-tray-reading",
            { Collector: null } => "arcane-forensic-tray-empty",
            { SampleId: 0 } => "arcane-forensic-tray-unused",
            _ => "arcane-forensic-tray-ready",
        };
        _tray.AddChild(Heading(Loc.GetString(key)));
        if (view?.Collector is not { } collector)
            return;

        var subject = view.SampleId == 0 ? Loc.GetString(ForensicReportText.SourceKey(collector)) :
            Loc.GetString("arcane-forensic-sample-name", ("kind", Loc.GetString(ForensicReportText.SourceKey(collector))),
                ("id", view.SampleId));
        _tray.AddChild(IconLabel(subject, CollectorIcon(collector)));
    }

    private void BuildEntries()
    {
        _entries.DisposeAllChildren();
        _renderedEntries = _history?.Entries;
        if (_renderedEntries is not { Length: > 0 })
        {
            AddText(_entries, Loc.GetString("arcane-forensic-history-empty"));
            return;
        }

        foreach (var scan in _renderedEntries)
        {
            var button = new HistoryButton(scan.Id)
            {
                ToolTip = Loc.GetString(scan.Analyzed ? "arcane-forensic-history-analysis-tip" : "arcane-forensic-history-survey-tip",
                    ("name", scan.Subject)),
                HorizontalExpand = true,
            };
            var row = Column(0);
            row.Margin = new Thickness(7, 4);
            row.MouseFilter = MouseFilterMode.Ignore;
            row.AddChild(new Label
            {
                Text = scan.Subject,
                ClipText = true,
                MouseFilter = MouseFilterMode.Ignore,
            });
            row.AddChild(new Label
            {
                Text = Loc.GetString(scan.Analyzed ? "arcane-forensic-history-analysis-time" : "arcane-forensic-history-survey-time",
                    ("time", ForensicReportText.RoundTime(scan.Time))),
                ClipText = true,
                MouseFilter = MouseFilterMode.Ignore,
                StyleClasses = { StyleClass.FontSmall },
            });
            button.AddChild(row);
            button.OnPressed += _ => SelectEntry(scan.Id);
            _entries.AddChild(button);
        }
    }

    private void ShowReport(ForensicHistoryDetail detail)
    {
        var summary = detail.Summary;
        _reportHeading.Text = Loc.GetString(summary.Analyzed ? "arcane-forensic-report-title" : "arcane-forensic-survey-title");

        var metadata = Column(3);
        metadata.Margin = new Thickness(6);
        AddText(metadata, summary.Subject);
        var scannedAt = Loc.GetString("forensic-scanner-interface-scan-time", ("time", ForensicReportText.RoundTime(summary.Time)));
        if (summary.CollectedAt is { } collected)
            scannedAt += $" · {Loc.GetString("arcane-forensic-collected-at", ("time", ForensicReportText.RoundTime(collected)))}";
        AddText(metadata, scannedAt);
        var source = Loc.GetString(ForensicReportText.SourceKey(summary.Kind));
        if (summary.SampleId != 0)
            source = Loc.GetString("arcane-forensic-sample-name", ("kind", source), ("id", summary.SampleId));
        metadata.AddChild(IconLabel(source, CollectorIcon(summary.Kind)));
        if (summary.Package is { } package)
            AddText(metadata, Loc.GetString("arcane-forensic-in-package", ("package", package)));
        if (summary.OriginId != 0)
            AddText(metadata, Loc.GetString("arcane-forensic-origin-id", ("id", summary.OriginId)));
        _report.AddChild(Panel(metadata, StyleClass.PanelDark));

        if (!summary.Analyzed)
        {
            _report.AddChild(Heading(Loc.GetString("arcane-forensic-survey-heading")));
            AddSurveyType(summary.Present, ForensicTraceTypes.Fingerprints, "forensic-scanner-interface-fingerprints", "ArcaneFingerprintLift");
            AddSurveyType(summary.Present, ForensicTraceTypes.Fibers, "forensic-scanner-interface-fibers", "ArcaneFiberCollector");
            AddSurveyType(summary.Present, ForensicTraceTypes.Dna, "arcane-forensic-blood-dna", "ArcaneBloodSwab");
            AddSurveyType(summary.Present, ForensicTraceTypes.Residues, "forensic-scanner-interface-residues", "ArcaneFiberCollector");
            if (summary.Present == ForensicTraceTypes.None)
                AddText(_report, Loc.GetString("arcane-forensic-no-traces"));

            AddText(_report, Loc.GetString("arcane-forensic-survey-detail"));
            return;
        }

        if (summary.Truncated)
            AddText(_report, Loc.GetString("arcane-forensic-traces-truncated"));

        var prints = detail.Fingerprints.Select(entry => ForensicReportText.FormatFingerprint(entry, includeFullLookup: true)).ToArray();
        AddSection("forensic-scanner-interface-fingerprints", "ArcaneFingerprintLift", prints);
        AddSection("forensic-scanner-interface-fibers", "ArcaneFiberCollector", detail.Fibers);
        AddSection("arcane-forensic-blood-dna", "ArcaneBloodSwab", detail.Dna.Select(ForensicReportText.FormatDna).ToArray());
        var residues = ForensicReportText.ResidueLines(detail);
        AddSection("forensic-scanner-interface-residues", "ArcaneFiberCollector", residues);
        if (prints.Length + detail.Fibers.Length + detail.Dna.Length + residues.Length == 0)
            AddText(_report, Loc.GetString("arcane-forensic-no-traces"));
    }

    private void AddSurveyType(ForensicTraceTypes present, ForensicTraceTypes type, string key, string? icon = null)
    {
        if ((present & type) != 0)
            _report.AddChild(IconLabel(Loc.GetString(key), icon));
    }

    private void AddSection(string key, string? icon, string[] items)
    {
        if (items.Length == 0)
            return;

        var lines = Column(5);
        lines.Margin = new Thickness(6);
        foreach (var item in items)
            AddText(lines, item);

        var card = Column(3);
        var caption = new Button { HorizontalExpand = true };
        var label = IconLabel(string.Empty, icon, out var title);
        label.Margin = new Thickness(7, 3);
        caption.AddChild(label);
        card.AddChild(caption);
        card.AddChild(lines);

        void UpdateSection()
        {
            lines.Visible = !_folded.Contains(key);
            SetText(title, $"{(lines.Visible ? "▾" : "▸")} {Loc.GetString(key)} ({items.Length})");
        }
        caption.OnPressed += _ =>
        {
            if (!_folded.Remove(key))
                _folded.Add(key);
            UpdateSection();
        };
        UpdateSection();
        _report.AddChild(Panel(card, StyleClass.PanelDark));
    }

    private BoxContainer IconLabel(string text, string? prototype)
        => IconLabel(text, prototype, out _);

    private BoxContainer IconLabel(string text, string? prototype, out RichTextLabel caption)
    {
        var row = new BoxContainer { SeparationOverride = 6, HorizontalExpand = true, MouseFilter = MouseFilterMode.Ignore };
        if (prototype != null)
        {
            var icon = Icon(25);
            icon.Texture = Sprite(prototype);
            row.AddChild(icon);
        }

        caption = AddText(row, text);
        return row;
    }

    private Texture Sprite(string prototype) => _sprites.Frame0(new SpriteSpecifier.EntityPrototype(prototype));

    private static string? CollectorIcon(ForensicSourceKind kind) => kind switch
    {
        ForensicSourceKind.Package => "ArcaneEvidenceBag",
        ForensicSourceKind.FingerprintLift => "ArcaneFingerprintLift",
        ForensicSourceKind.FiberCollector => "ArcaneFiberCollector",
        ForensicSourceKind.BloodSwab => "ArcaneBloodSwab",
        _ => null,
    };

    private static TextureRect Icon(int size) => new()
    {
        SetSize = new Vector2(size),
        Stretch = TextureRect.StretchMode.KeepAspectCentered,
        VerticalAlignment = VAlignment.Center,
        MouseFilter = MouseFilterMode.Ignore,
    };

    private static BoxContainer Column(int spacing) => new()
    {
        Orientation = BoxContainer.LayoutOrientation.Vertical,
        HorizontalExpand = true,
        SeparationOverride = spacing,
    };

    private static PanelContainer Panel(Control child, string style)
    {
        var panel = new PanelContainer { HorizontalExpand = true };
        panel.StyleClasses.Add(style);
        panel.AddChild(child);
        return panel;
    }

    private static ScrollContainer Scroll() => new()
    {
        HScrollEnabled = false,
        HorizontalExpand = true,
        ReserveScrollbarSpace = true,
    };

    private static Label Heading(string text = "") => new()
    {
        Text = text,
        ClipText = true,
        HorizontalExpand = true,
        StyleClasses = { StyleClass.LabelHeading },
    };

    private static RichTextLabel AddText(Control container, string text)
    {
        var label = new RichTextLabel { HorizontalExpand = true, MouseFilter = MouseFilterMode.Ignore };
        SetText(label, text);
        container.AddChild(label);
        return label;
    }

    private static void SetText(RichTextLabel label, string text)
    {
        var message = new FormattedMessage();
        message.AddText(text);
        label.SetMessage(message, tagsAllowed: Array.Empty<Type>());
    }

    private sealed class HistoryButton(int entry) : Button
    {
        public readonly int Entry = entry;
    }
}
