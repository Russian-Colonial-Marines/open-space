using System.Linq;
using Content.Arcane.Shared.DetectiveBoard;
using Robust.Shared.Input;

namespace Content.Arcane.Client.DetectiveBoard;

/// <summary>
/// A single modal for the active board operation. It emits an intent, never a speculative card or tab.
/// </summary>
[GenerateTypedNameReferences]
internal sealed partial class BoardPrompt : Popup
{
    internal readonly DetectiveCommand Operation;
    private readonly Action<string> _submit;
    private string? _blocked;

    internal BoardPrompt(DetectiveCommand operation, string name, Action<string> submit)
    {
        RobustXamlLoader.Load(this);
        Operation = operation;
        _submit = submit;
        CaseName.Visible = operation is DetectiveCommand.NewCase or DetectiveCommand.Rename;
        NotePanel.Visible = operation == DetectiveCommand.Note;
        Warning.Visible = operation == DetectiveCommand.DeleteCase;
        if (operation == DetectiveCommand.Rename)
        {
            CaseName.Text = name;
            CaseName.CursorPosition = name.Length;
        }

        CaseName.OnKeyBindDown += CancelOnEscape;
        Note.OnKeyBindDown += CancelOnEscape;
        CaseName.OnTextChanged += _ => Validate();
        CaseName.OnTextEntered += _ => Submit();
        Note.OnTextChanged += _ => Validate();
        Confirm.OnPressed += _ => Submit();
        Cancel.OnPressed += _ => Close();
    }

    private void CancelOnEscape(GUIBoundKeyEventArgs args)
    {
        if (args.Function != EngineKeyFunctions.TextReleaseFocus)
            return;

        args.Handle();
        Close();
    }

    internal void FocusInput()
    {
        if (CaseName.Visible)
            CaseName.GrabKeyboardFocus();
        else if (NotePanel.Visible)
            Note.GrabKeyboardFocus();
    }

    internal void Refresh(int count, string? blocked)
    {
        Heading.Text = Loc.GetString(Operation switch
        {
            DetectiveCommand.NewCase => "detective-new",
            DetectiveCommand.Rename => "detective-rename-case",
            DetectiveCommand.Note => "detective-note",
            _ => "detective-delete-case",
        });
        Confirm.Text = Loc.GetString(Operation switch
        {
            DetectiveCommand.NewCase => "detective-create",
            DetectiveCommand.Rename => "detective-card-name-save",
            DetectiveCommand.Note => "detective-note-add",
            _ => "detective-delete-confirm",
        });
        Cancel.Text = Loc.GetString("detective-cancel");
        CaseName.PlaceHolder = Loc.GetString("detective-input");
        Note.Placeholder = new Rope.Leaf(Loc.GetString("detective-note-placeholder"));
        Warning.SetMessage(Loc.GetString("detective-delete-warning"));
        Stock.Text = NotePanel.Visible ? Loc.GetString("detective-paper-stock", ("count", count)) : "";
        _blocked = blocked;
        Validate();
    }

    private string Input => (NotePanel.Visible ? Rope.Collapse(Note.TextRope) : CaseName.Text).Trim();

    private void Validate()
    {
        var limit = NotePanel.Visible ? DetectiveBoardRules.NoteLimit : DetectiveBoardRules.TitleLimit;
        var length = NotePanel.Visible ? Note.TextLength : CaseName.Text.Length;
        var text = length <= limit ? Input : "";
        var error = _blocked;
        if (length > limit)
            error = Loc.GetString("detective-input-too-long", ("limit", limit));
        else if (text.Any(c => char.IsControl(c) && !(NotePanel.Visible && c is '\t' or '\n' or '\r')))
            error = Loc.GetString("detective-invalid-input");

        Validation.Text = error;
        Validation.Visible = error != null;
        Confirm.Disabled = error != null || NotePanel.Visible && text.Length == 0;
    }

    private void Submit()
    {
        if (!Visible || Confirm.Disabled)
            return;

        var text = Input;
        Close();
        _submit(text);
    }
}
