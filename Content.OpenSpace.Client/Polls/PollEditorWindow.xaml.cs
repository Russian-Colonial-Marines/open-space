using System.Globalization;
using System.Linq;
using System.Text;
using Content.Client.Localizations;
using Content.OpenSpace.Shared.Polls;
using Robust.Client.UserInterface.CustomControls;
using Robust.Shared.Timing;

namespace Content.OpenSpace.Client.Polls;

[GenerateTypedNameReferences]
public sealed partial class PollEditorWindow : DefaultWindow
{
    [Dependency] private DynamicLocalizationManager _localization = default!;

    private const int Never = 0;
    private const int Days = 1;
    private const int DateUtc = 2;
    private const string DateFormat = "yyyy-MM-dd HH:mm";

    private readonly List<LineEdit> _inputs = [];
    private BoxContainer? _dragRow;
    private PollOptionDragHandle? _dragHandle;
    private Guid _token;
    private Guid _attempt;
    private bool _requiresAcknowledgement;
    private bool _canCreate = true;
    private bool _pending;
    private bool _uncertain;
    private float _elapsed;
    private bool _updating;
    private string? _statusKey;
    // Keep a relative deadline fixed between preview and submission, until the draft changes.
    private Draft? _snapshot;

    public event Action<PollEditorCreateEvent>? CreateRequested;
    internal event Action<Guid>? FailureAcknowledged;

    private sealed record Draft(string Title, string Description, string[] Options, DateTime? Ends, bool Multiple);

    public PollEditorWindow()
    {
        RobustXamlLoader.Load(this);
        IoCManager.InjectDependencies(this);
        QuestionInput.IsValid = s => s.Length <= PollEditorValidation.MaxTitleLength;
        ExpiryInput.IsValid = s => s.Length <= 32;
        QuestionInput.OnTextChanged += _ => Changed();
        DescriptionInput.OnTextChanged += _ => Changed();
        ExpiryInput.OnTextChanged += _ => Changed();
        MultipleChoice.OnToggled += _ => Changed();
        ExpiryMode.OnItemSelected += args =>
        {
            ExpiryMode.SelectId(args.Id);
            ExpiryInput.Text = args.Id == Days ? "7" : string.Empty;
            UpdateExpiryInput();
            Changed();
        };
        AddOption.OnPressed += _ =>
        {
            var values = Values();
            if (values.Count >= PollEditorValidation.MaxOptions)
                return;
            values.Add(string.Empty);
            RebuildRows(values);
            Changed();
            _inputs[^1].GrabKeyboardFocus();
        };
        BackToForm.OnPressed += _ => ShowForm();
        ShowPreview.OnPressed += _ =>
        {
            if (TryRead(out var draft))
                ShowBallot(draft);
        };
        CreatePoll.OnPressed += _ => Submit();
        ResetForm.OnPressed += _ => Reset();
        AcknowledgeFailure.OnPressed += _ => ConfirmFailure();
        SetModeLabels(Never);
        Reset();
    }

    protected override void EnteredTree()
    {
        base.EnteredTree();
        _localization.CultureChanged += OnCultureChanged;
    }

    protected override void ExitedTree()
    {
        _localization.CultureChanged -= OnCultureChanged;
        base.ExitedTree();
    }

    internal void Bind(PollEditorOpenEvent ev)
    {
        if (ev.RequestId == Guid.Empty)
            return;

        if (ev.Publication is { } sent)
        {
            if (sent.RequestId != ev.RequestId || sent.AttemptId == Guid.Empty ||
                (_token != Guid.Empty && _token != ev.RequestId))
                return;

            // An F7 replay restores the canonical submission, never another editable POST.
            if (_attempt != sent.AttemptId || _snapshot == null)
                RestoreDraft(sent);

            _token = ev.RequestId;
            _attempt = sent.AttemptId;
            if (!_requiresAcknowledgement)
            {
                _pending = true;
                _uncertain = false;
                _elapsed = 0f;
                SetStatus("os-poll-editor-publishing");
            }
            ShowBallot(_snapshot!);
            return;
        }

        // A delayed blank open cannot interrupt a publication or discard an unsaved draft.
        if (_pending || _requiresAcknowledgement || (_token != Guid.Empty && _token != ev.RequestId))
            return;
        if (_token == ev.RequestId)
        {
            if (_uncertain && _attempt != Guid.Empty)
            {
                // A stale unused-ticket reply cannot settle the attempt we are still waiting for.
                SetStatus("os-poll-editor-timeout-unused");
                return;
            }

            if (!_uncertain)
                return;
        }

        _token = ev.RequestId;
        _attempt = Guid.Empty;
        _uncertain = false;
        SetStatus(null);
        ShowForm();
    }

    private void RestoreDraft(PollEditorCreateEvent sent)
    {
        _updating = true;
        QuestionInput.Text = sent.Title;
        DescriptionInput.TextRope = new Rope.Leaf(sent.Description);
        ExpiryMode.SelectId(sent.EndsAtUtc.HasValue ? DateUtc : Never);
        ExpiryInput.Text = sent.EndsAtUtc?.ToString(DateFormat, CultureInfo.InvariantCulture) ?? string.Empty;
        MultipleChoice.Pressed = sent.AllowMultiple;
        RebuildRows(sent.Options.ToList());
        UpdateExpiryInput();
        _updating = false;
        _snapshot = new Draft(sent.Title, sent.Description, sent.Options, sent.EndsAtUtc, sent.AllowMultiple);
    }

    private void ConfirmFailure()
    {
        if (!_requiresAcknowledgement || !_canCreate)
            return;

        var token = _token;
        _requiresAcknowledgement = false;
        _token = _attempt = Guid.Empty;
        // The form stays intact and locked until F7 returns a fresh server ticket.
        SetStatus("os-poll-editor-reopen");
        RefreshActions();
        FailureAcknowledged?.Invoke(token);
    }

    internal void SetAccess(bool allowed)
    {
        _canCreate = allowed;
        if (!allowed)
            SetStatus("os-poll-editor-error-permission");
        else if (_statusKey == "os-poll-editor-error-permission")
            SetStatus(null);
        RefreshActions();
    }

    internal bool AcceptResult(PollEditorResultEvent ev)
    {
        if (_token != ev.RequestId || _attempt != ev.AttemptId || _attempt == Guid.Empty || !(_pending || _uncertain))
            return false;

        _pending = false;
        _requiresAcknowledgement = ev.ErrorKey == "os-poll-editor-error-failed";
        _uncertain = _requiresAcknowledgement || ev.ErrorKey == "os-poll-editor-error-request";
        if (ev.ErrorKey == "os-poll-editor-error-request")
            _token = _attempt = Guid.Empty; // Only a subsequent F7 open can authorize another draft.
        if (ev.ErrorKey == null)
        {
            Close();
            return true;
        }

        if (!_uncertain)
            ShowForm();
        else
            RefreshActions();
        SetStatus(ev.ErrorKey);
        return true;
    }

    public override void Close()
    {
        _dragHandle?.CancelDrag();
        if (!_pending)
            base.Close();
    }

    internal void CloseSession()
    {
        _pending = false;
        Close();
    }

    protected override void FrameUpdate(FrameEventArgs args)
    {
        base.FrameUpdate(args);
        UpdateDragScroll(args.DeltaSeconds);
        if (!_pending || (_elapsed += args.DeltaSeconds) < 30f)
            return;

        // A missing reply does not mean the transaction failed. Never resubmit automatically.
        _pending = false;
        _uncertain = true;
        RefreshActions();
        SetStatus("os-poll-editor-timeout");
    }

    private void Submit()
    {
        if (_pending || _uncertain || _token == Guid.Empty || !_canCreate || !TryRead(out var draft))
            return;

        ShowBallot(draft);
        _pending = true;
        _elapsed = 0f;
        RefreshActions();
        SetStatus("os-poll-editor-publishing");
        var request = new PollEditorCreateEvent(_token, draft.Title, draft.Description,
            draft.Options, draft.Ends, draft.Multiple);
        _attempt = request.AttemptId;
        CreateRequested?.Invoke(request);
    }

    private bool TryRead(out Draft draft)
    {
        if (DescriptionInput.TextLength > PollEditorValidation.MaxDescriptionLength)
        {
            draft = default!;
            SetStatus("os-poll-editor-error-description");
            return false;
        }

        var now = DateTime.UtcNow;
        if (_snapshot == null)
        {
            var end = (DateTime?) null;
            var input = ExpiryInput.Text.Trim();
            if (ExpiryMode.SelectedId == Days)
            {
                if (!int.TryParse(input, NumberStyles.None, CultureInfo.InvariantCulture, out var days)
                    || days <= 0 || days > (DateTime.MaxValue - now).Days)
                    return InvalidExpiry(out draft);

                var day = now.AddDays(days);
                end = new DateTime(day.Year, day.Month, day.Day, day.Hour, day.Minute, 0, DateTimeKind.Utc);
            }
            else if (ExpiryMode.SelectedId == DateUtc)
            {
                if (!DateTime.TryParseExact(input, DateFormat, CultureInfo.InvariantCulture,
                        DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var parsed))
                    return InvalidExpiry(out draft);
                end = parsed;
            }

            _snapshot = new Draft(QuestionInput.Text.Trim(), Rope.Collapse(DescriptionInput.TextRope).Trim(),
                _inputs.Select(i => i.Text.Trim()).ToArray(), end, MultipleChoice.Pressed);
        }

        draft = _snapshot;
        var error = PollEditorValidation.Validate(draft.Title, draft.Description, draft.Options, draft.Ends, now);
        SetStatus(error);
        return error == null;
    }

    private bool InvalidExpiry(out Draft draft)
    {
        SetStatus("os-poll-editor-error-expiry");
        draft = default!;
        return false;
    }

    private List<string> Values() => _inputs.Select(i => i.Text).ToList();

    private void RebuildRows(List<string> values)
    {
        _dragHandle?.CancelDrag();
        OptionsList.RemoveAllChildren();
        _inputs.Clear();
        for (var index = 0; index < values.Count; index++)
        {
            var row = new BoxContainer { SeparationOverride = 3, HorizontalExpand = true };
            row.AddChild(new Label { Text = (index + 1).ToString(CultureInfo.CurrentCulture), MinWidth = 22 });
            var input = new LineEdit
            {
                Text = values[index],
                HorizontalExpand = true,
                IsValid = text => text.Length <= PollEditorValidation.MaxOptionLength,
            };
            input.OnTextChanged += _ => Changed();
            _inputs.Add(input);
            row.AddChild(input);

            var actions = new BoxContainer { SeparationOverride = 0 };
            row.AddChild(actions);

            var drag = new PollOptionDragHandle
            {
                Text = Loc.GetString("os-poll-editor-drag"),
                ToolTip = Loc.GetString("os-poll-editor-drag-tip"),
            };
            drag.DragStarted += () =>
            {
                _dragRow = row;
                _dragHandle = drag;
            };
            drag.DragMoved += y => MoveAtPointer(row, y);
            drag.DragEnded += () =>
            {
                if (_dragHandle == drag)
                {
                    _dragRow = null;
                    _dragHandle = null;
                }
            };
            drag.KeyboardMove += direction => MoveOption(row, row.GetPositionInParent() + direction);
            actions.AddChild(drag);

            var remove = new Button
            {
                Text = Loc.GetString("os-poll-editor-remove"),
                ToolTip = Loc.GetString("os-poll-editor-remove-tip"),
                Disabled = values.Count <= PollEditorValidation.MinOptions,
            };
            remove.MinWidth = 32;
            remove.MaxWidth = 32;
            remove.AddStyleClass("OpenLeft");
            remove.AddStyleClass("negative");
            remove.OnPressed += _ =>
            {
                var current = Values();
                if (current.Count <= PollEditorValidation.MinOptions)
                    return;
                current.RemoveAt(row.GetPositionInParent());
                RebuildRows(current);
                Changed();
            };
            actions.AddChild(remove);
            OptionsList.AddChild(row);
        }
        AddOption.Disabled = values.Count >= PollEditorValidation.MaxOptions;
    }

    private void MoveAtPointer(BoxContainer row, float y)
    {
        if (row.Parent != OptionsList || !FormPanel.Visible || _pending)
            return;

        var from = row.GetPositionInParent();
        var target = from;
        for (var i = 0; i < OptionsList.ChildCount; i++)
        {
            if (i == from)
                continue;
            var other = OptionsList.GetChild(i);
            var midpoint = other.GlobalPosition.Y + other.Size.Y / 2f;
            if (i < from && y < midpoint)
            {
                target = i;
                break;
            }
            if (i > from && y > midpoint)
                target = i;
        }
        MoveOption(row, target);
    }

    private void MoveOption(BoxContainer row, int target)
    {
        if (row.Parent != OptionsList || !FormPanel.Visible || _pending)
            return;

        var from = row.GetPositionInParent();
        if (target < 0 || target >= _inputs.Count || from == target)
            return;

        // Keep the row (and its focused drag handle and input) alive while reordering.
        row.SetPositionInParent(target);
        OptionsList.InvalidateArrange();
        var input = _inputs[from];
        _inputs.RemoveAt(from);
        _inputs.Insert(target, input);
        for (var i = 0; i < OptionsList.ChildCount; i++)
            OptionsList.GetChild(i).Children.OfType<Label>().Single().Text = (i + 1).ToString(CultureInfo.CurrentCulture);
        Changed();
    }

    private void UpdateDragScroll(float delta)
    {
        if (_dragRow is not { } row || _dragHandle is not { IsDragging: true } handle)
            return;
        if (!FormPanel.Visible || _pending)
        {
            handle.CancelDrag();
            return;
        }

        // Scroll the list while dragging a handle near the top or bottom of the viewport.
        var y = handle.PointerY;
        var top = EditorScroll.GlobalPosition.Y;
        var bottom = top + EditorScroll.Size.Y;
        const float edge = 24f;
        const float speed = 180f;
        if (y < top + edge)
            EditorScroll.VScroll -= delta * speed;
        else if (y > bottom - edge)
            EditorScroll.VScroll += delta * speed;
        else
            return;

        MoveAtPointer(row, y);
    }

    private void Reset()
    {
        _updating = true;
        QuestionInput.Text = ExpiryInput.Text = string.Empty;
        DescriptionInput.TextRope = new Rope.Leaf(string.Empty);
        ExpiryMode.SelectId(Never);
        MultipleChoice.Pressed = false;
        RebuildRows(Enumerable.Repeat(string.Empty, PollEditorValidation.MinOptions).ToList());
        UpdateExpiryInput();
        _updating = false;
        Changed();
        ShowForm();
    }

    private void Changed()
    {
        if (_updating)
            return;

        _snapshot = null;
        if (_canCreate && !_uncertain)
            SetStatus(null);
        RefreshActions();
    }

    private void RefreshActions()
    {
        var dirty = QuestionInput.Text.Length != 0 || DescriptionInput.TextLength != 0 ||
                    ExpiryMode.SelectedId != Never || MultipleChoice.Pressed ||
                    _inputs.Count != PollEditorValidation.MinOptions || _inputs.Any(i => i.Text.Length > 0);
        AcknowledgeFailure.Visible = _requiresAcknowledgement;
        AcknowledgeFailure.Disabled = !_canCreate;
        ResetForm.Visible = !_uncertain;
        ResetForm.Disabled = !dirty || _pending || _uncertain || PreviewPanel.Visible;
        ShowPreview.Visible = !PreviewPanel.Visible;
        ShowPreview.Disabled = _pending || _uncertain || !_canCreate;
        BackToForm.Visible = PreviewPanel.Visible && !_uncertain;
        BackToForm.Disabled = _pending;
        CreatePoll.Visible = !_uncertain;
        CreatePoll.Disabled = _pending || _uncertain || !_canCreate || _token == Guid.Empty;
    }

    private void ShowForm()
    {
        FormPanel.Visible = true;
        PreviewPanel.Visible = false;
        RefreshActions();
    }

    private void ShowBallot(Draft draft)
    {
        _dragHandle?.CancelDrag();
        var text = new StringBuilder().AppendLine(draft.Title);
        if (draft.Description.Length != 0)
            text.AppendLine(draft.Description);
        text.AppendLine();
        for (var i = 0; i < draft.Options.Length; i++)
            text.AppendLine(Loc.GetString("os-poll-editor-preview-option", ("number", i + 1), ("option", draft.Options[i])));
        var end = draft.Ends?.ToString(DateFormat + " 'UTC'", CultureInfo.InvariantCulture)
                  ?? Loc.GetString("os-poll-editor-expiry-never");
        text.AppendLine().AppendLine(Loc.GetString("os-poll-editor-preview-end", ("end", end)))
            .Append(Loc.GetString(draft.Multiple ? "os-poll-editor-preview-multiple" : "os-poll-editor-preview-single"));
        // Untrusted poll text is plain text, never rich-text markup.
        var message = new FormattedMessage();
        message.AddText(text.ToString());
        PreviewText.SetMessage(message);
        FormPanel.Visible = false;
        PreviewPanel.Visible = true;
        RefreshActions();
    }

    private void SetStatus(string? key)
    {
        _statusKey = key;
        StatusText.Visible = key != null;
        if (key != null)
            StatusText.SetMessage(Loc.GetString(key));
    }

    private void SetModeLabels(int mode)
    {
        ExpiryMode.Clear();
        ExpiryMode.AddItem(Loc.GetString("os-poll-editor-expiry-never"), Never);
        ExpiryMode.AddItem(Loc.GetString("os-poll-editor-expiry-days"), Days);
        ExpiryMode.AddItem(Loc.GetString("os-poll-editor-expiry-utc"), DateUtc);
        ExpiryMode.SelectId(mode);
        UpdateExpiryInput();
    }

    private void UpdateExpiryInput()
    {
        ExpiryInput.Visible = ExpiryMode.SelectedId != Never;
        ExpiryInput.PlaceHolder = Loc.GetString(ExpiryMode.SelectedId == Days
            ? "os-poll-editor-days-hint" : "os-poll-editor-date-hint");
    }

    private void OnCultureChanged(CultureInfo before, CultureInfo after)
    {
        Title = Loc.GetString("os-poll-editor-title");
        SettingsHeader.Text = Loc.GetString("os-poll-editor-settings");
        QuestionCaption.Text = Loc.GetString("os-poll-editor-question");
        DescriptionCaption.Text = Loc.GetString("os-poll-editor-description");
        ExpiryCaption.Text = Loc.GetString("os-poll-editor-expiry");
        OptionsHeader.Text = Loc.GetString("os-poll-editor-options");
        ModeCaption.Text = Loc.GetString("os-poll-editor-choice-mode");
        ActionsHeader.Text = Loc.GetString("os-poll-editor-actions");
        MultipleChoice.Text = Loc.GetString("os-poll-editor-multiple");
        AddOption.Text = Loc.GetString("os-poll-editor-add");
        PreviewHeader.Text = ShowPreview.Text = Loc.GetString("os-poll-editor-preview");
        BackToForm.Text = Loc.GetString("os-poll-editor-back");
        CreatePoll.Text = Loc.GetString("os-poll-editor-create");
        ResetForm.Text = Loc.GetString("os-poll-editor-reset");
        ResetForm.ConfirmationText = Loc.GetString("os-poll-editor-confirm-reset");
        AcknowledgeFailure.Text = Loc.GetString("os-poll-editor-reviewed");
        AcknowledgeFailure.ConfirmationText = Loc.GetString("os-poll-editor-confirm-reviewed");
        SetModeLabels(ExpiryMode.SelectedId);
        RebuildRows(Values());
        SetStatus(_statusKey);
        if (PreviewPanel.Visible && _snapshot != null)
            ShowBallot(_snapshot);
    }
}
