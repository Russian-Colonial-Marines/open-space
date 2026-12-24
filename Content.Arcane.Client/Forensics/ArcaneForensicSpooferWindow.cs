using System.Globalization;
using System.Linq;
using Content.Arcane.Shared.Forensics;
using Content.Client.Localizations;
using Content.Client.Stylesheets;
using Content.Client.UserInterface.Controls;

namespace Content.Arcane.Client.Forensics;

public sealed class ArcaneForensicSpooferWindow : FancyWindow
{
    private readonly DynamicLocalizationManager _localization = IoCManager.Resolve<DynamicLocalizationManager>();
    private readonly BoxContainer _entries = new() { Orientation = BoxContainer.LayoutOrientation.Vertical, SeparationOverride = 3 };
    private readonly Button _read = new() { ToggleMode = true, HorizontalExpand = true };
    private readonly Button _apply = new() { ToggleMode = true, HorizontalExpand = true };
    private readonly Label _capacity = new();
    private readonly LineEdit _note = new() { HorizontalExpand = true };
    private readonly Button _confirm = new();
    private readonly Button _cancel = new();
    private readonly Label _question = new() { ClipText = true };
    private readonly Label _empty = new();
    private readonly BoxContainer _editor = new() { SeparationOverride = 4, Visible = false };
    private ForensicSpooferState _state = new(false, 0, []);
    private int _editing;
    private bool _deleting;

    public event Action<ForensicSpooferCommand>? Command;

    public ArcaneForensicSpooferWindow()
    {
        SetSize = new Vector2(510, 375);
        MinSize = new Vector2(410, 245);

        var root = new BoxContainer { Margin = new Thickness(8), Orientation = BoxContainer.LayoutOrientation.Vertical, SeparationOverride = 6 };
        ContentsContainer.AddChild(root);

        var modes = new BoxContainer { SeparationOverride = 0 };
        _read.AddStyleClass(StyleClass.ButtonOpenRight);
        _apply.AddStyleClass(StyleClass.ButtonOpenLeft);
        _read.OnPressed += _ => RequestMode(false);
        _apply.OnPressed += _ => RequestMode(true);
        modes.AddChild(_read);
        modes.AddChild(_apply);
        root.AddChild(modes);
        root.AddChild(_capacity);
        root.AddChild(_empty);

        var scroll = new ScrollContainer { VerticalExpand = true, HScrollEnabled = false };
        scroll.AddChild(_entries);
        root.AddChild(scroll);

        _confirm.OnPressed += _ => Confirm();
        _cancel.OnPressed += _ => CloseEditor();
        _note.OnTextEntered += _ => Confirm();
        _note.OnTextChanged += _ => UpdateEditor();
        _editor.AddChild(_note);
        _editor.AddChild(_question);
        _editor.AddChild(_confirm);
        _editor.AddChild(_cancel);
        root.AddChild(_editor);
        UpdateText();
    }

    protected override void EnteredTree()
    {
        base.EnteredTree();
        _localization.CultureChanged += OnCultureChanged;
        UpdateText();
    }

    protected override void ExitedTree()
    {
        _localization.CultureChanged -= OnCultureChanged;
        base.ExitedTree();
    }

    private void OnCultureChanged(CultureInfo before, CultureInfo after) => UpdateText();

    private void UpdateText()
    {
        Title = Loc.GetString("arcane-forensic-spoof-title");
        _read.Text = Loc.GetString("arcane-forensic-spoof-read");
        _apply.Text = Loc.GetString("arcane-forensic-spoof-apply");
        _note.PlaceHolder = Loc.GetString("arcane-forensic-spoof-note");
        _empty.Text = Loc.GetString("arcane-forensic-spoof-empty");
        _cancel.Text = Loc.GetString("arcane-forensic-spoof-cancel");
        UpdateRows();
        UpdateEditor();
    }

    private void RequestMode(bool applying)
    {
        _read.Pressed = !_state.Applying;
        _apply.Pressed = _state.Applying;
        if (_state.Applying != applying)
            Command?.Invoke(new ForensicSpooferCommand(applying ? ForensicSpooferAction.Apply : ForensicSpooferAction.Read));
    }

    private static string SlotText(ForensicSpooferSlot slot)
        => slot.Note is { Length: > 0 } note
            ? Loc.GetString("arcane-forensic-spoof-named-slot", ("note", note), ("slot", slot.Number))
            : Loc.GetString(slot.Fiber ? "arcane-forensic-spoof-fiber" : "arcane-forensic-spoof-print", ("slot", slot.Number));

    private void OpenEditor(ForensicSpooferSlot slot, bool deleting)
    {
        _editing = slot.Id;
        _deleting = deleting;
        _note.Text = slot.Note ?? string.Empty;
        UpdateEditor();
        if (!deleting)
            _note.GrabKeyboardFocus();
    }

    private void CloseEditor()
    {
        _editing = 0;
        UpdateEditor();
    }

    private void Confirm()
    {
        if (_editing == 0 || _confirm.Disabled)
            return;

        Command?.Invoke(_deleting
            ? new ForensicSpooferCommand(ForensicSpooferAction.Delete, _editing)
            : new ForensicSpooferCommand(ForensicSpooferAction.Rename, _editing, _note.Text));
        CloseEditor();
    }

    private void UpdateEditor()
    {
        var slot = Array.Find(_state.Slots, slot => slot.Id == _editing);
        _editor.Visible = slot != null;
        if (slot == null)
            return;

        _note.Visible = !_deleting;
        _question.Visible = _deleting;
        _question.HorizontalExpand = true;
        _question.Text = _deleting ? Loc.GetString("arcane-forensic-spoof-confirm-delete", ("slot", SlotText(slot))) : string.Empty;
        _question.ToolTip = _question.Text;
        _confirm.Text = Loc.GetString(_deleting ? "arcane-forensic-spoof-delete" : "arcane-forensic-spoof-save");
        _confirm.Disabled = !_deleting && _note.Text.Length > ForensicSpooferCommand.MaxNoteLength;
    }

    public void Refresh(ForensicSpooferState state)
    {
        _state = state;
        _read.Pressed = !state.Applying;
        _apply.Pressed = state.Applying;
        if (_editing != 0 && !Array.Exists(state.Slots, slot => slot.Id == _editing))
            _editing = 0;

        UpdateRows();
        UpdateEditor();
    }

    private void UpdateRows()
    {
        var fiberCount = _state.Slots.Count(slot => slot.Fiber);
        _capacity.Text = Loc.GetString("arcane-forensic-spoof-capacity",
            ("prints", _state.Slots.Length - fiberCount), ("fibers", fiberCount), ("limit", ForensicSpooferState.LimitPerType));
        _empty.Visible = _state.Slots.Length == 0;
        _entries.RemoveAllChildren();

        foreach (var slot in _state.Slots)
        {
            var row = new BoxContainer { SeparationOverride = 4 };
            var title = SlotText(slot);
            var select = new Button
            {
                Text = title,
                ToolTip = title,
                ClipText = true,
                ToggleMode = true,
                Pressed = slot.Id == _state.Selected,
                HorizontalExpand = true,
            };
            select.OnPressed += _ =>
            {
                select.Pressed = slot.Id == _state.Selected;
                if (!select.Pressed)
                    Command?.Invoke(new ForensicSpooferCommand(ForensicSpooferAction.Select, slot.Id));
            };

            var rename = new Button { Text = Loc.GetString("arcane-forensic-spoof-rename") };
            var delete = new Button { Text = Loc.GetString("arcane-forensic-spoof-delete") };
            rename.OnPressed += _ => OpenEditor(slot, false);
            delete.OnPressed += _ => OpenEditor(slot, true);
            row.AddChild(select);
            row.AddChild(rename);
            row.AddChild(delete);
            _entries.AddChild(row);
        }
    }
}
