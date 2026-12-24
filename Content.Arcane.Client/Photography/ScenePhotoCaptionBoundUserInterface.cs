using System.Globalization;
using Content.Arcane.Shared.Photography;
using Content.Client.Localizations;
using Content.Client.UserInterface.Controls;
using JetBrains.Annotations;

namespace Content.Arcane.Client.Photography;

[UsedImplicitly]
public sealed partial class ScenePhotoCaptionBoundUserInterface(EntityUid owner, Enum uiKey) : BoundUserInterface(owner, uiKey)
{
    [Dependency] private DynamicLocalizationManager _localization = default!;

    private Action<CultureInfo, CultureInfo>? _refreshCulture;

    protected override void Open()
    {
        base.Open();

        var window = this.CreateWindow<FancyWindow>();
        window.MinSize = new Vector2(340, 140);

        var contents = new BoxContainer { Orientation = BoxContainer.LayoutOrientation.Vertical, Margin = new Thickness(10) };
        var hint = new RichTextLabel { MaxWidth = 316 };
        contents.AddChild(hint);

        var input = new LineEdit();
        contents.AddChild(input);

        var actions = new BoxContainer { Orientation = BoxContainer.LayoutOrientation.Horizontal };
        var confirm = new Button { Disabled = true };
        var cancel = new Button();
        actions.AddChild(confirm);
        actions.AddChild(cancel);
        contents.AddChild(actions);

        void RefreshText(CultureInfo before, CultureInfo after)
        {
            window.Title = Loc.GetString("scene-photo-caption-title");
            var text = new FormattedMessage();
            text.AddText(Loc.GetString("scene-photo-caption-hint"));
            hint.SetMessage(text, tagsAllowed: Array.Empty<Type>());
            input.PlaceHolder = Loc.GetString("scene-photo-caption-placeholder");
            confirm.Text = Loc.GetString("scene-photo-caption-confirm");
            cancel.Text = Loc.GetString("scene-photo-caption-cancel");
        }

        RefreshText(CultureInfo.CurrentCulture, CultureInfo.CurrentCulture);
        _refreshCulture = RefreshText;
        _localization.CultureChanged += _refreshCulture;

        bool CanSubmit() => input.Text.Length <= ScenePhotoInscriptionComponent.MaxCaptionLength &&
                            !string.IsNullOrWhiteSpace(input.Text);

        void Submit()
        {
            if (CanSubmit())
                SendMessage(new ScenePhotoSaveCaptionMessage(input.Text.Trim()));
        }

        input.OnTextChanged += _ => confirm.Disabled = !CanSubmit();
        input.OnTextEntered += _ => Submit();
        confirm.OnPressed += _ => Submit();
        cancel.OnPressed += _ => Close();
        window.ContentsContainer.AddChild(contents);
        input.GrabKeyboardFocus();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && _refreshCulture != null)
        {
            _localization.CultureChanged -= _refreshCulture;
            _refreshCulture = null;
        }

        base.Dispose(disposing);
    }
}
