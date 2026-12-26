using System.Globalization;
using System.Linq;
using Content.Client.Localizations;
using Content.Client.Stylesheets.Palette;
using Content.Goobstation.Shared.Polls;

namespace Content.Goobstation.Client.Polls.UI;

public sealed partial class PollVotingWindow
{
    [Dependency] private DynamicLocalizationManager _localization = default!;

    private string _statusKey = "poll-voting-window-loading";
    private (string, object)[] _statusArgs = [];

    protected override void EnteredTree()
    {
        base.EnteredTree();
        _localization.CultureChanged += OnCultureChanged;
        TranslateWindow();
    }

    protected override void ExitedTree()
    {
        _localization.CultureChanged -= OnCultureChanged;
        base.ExitedTree();
    }

    private void OnCultureChanged(CultureInfo before, CultureInfo after) => TranslateWindow();

    private void TranslateWindow()
    {
        Title = Loc.GetString("poll-voting-window-title");
        PollHeader.Text = Loc.GetString("os-community-poll-list");
        RefreshButton.Text = Loc.GetString("poll-voting-window-refresh");
        foreach (var card in PollsList.Children.OfType<PollControl>())
            card.TranslateCard();
        if (!RefreshVisibleSummary())
            StatusLabel.SetMessage(Loc.GetString(_statusKey, _statusArgs));
    }

    private bool RefreshVisibleSummary()
    {
        // Refresh the counts from the live cards, while preserving loading and error messages.
        if (_statusKey != "os-community-poll-counts")
            return false;

        SetSummary();
        return true;
    }

    private void SetSummary()
    {
        var now = DateTime.UtcNow;
        var activeCount = 0;
        var closedCount = 0;
        foreach (var card in PollsList.Children.OfType<PollControl>())
        {
            if (card.IsClosedAt(now))
                closedCount++;
            else
                activeCount++;
        }

        SetStatus("os-community-poll-counts", ("active", activeCount), ("closed", closedCount));
    }

    private void SetStatus(string key, params (string, object)[] args)
    {
        _statusKey = key;
        _statusArgs = args;
        StatusLabel.SetMessage(Loc.GetString(key, args));
    }
}

public sealed partial class PollControl
{
    internal bool IsClosedAt(DateTime now) => !_poll.Active || _poll.EndTime <= now;

    private bool CanSubmitVote()
    {
        if (_isVoting)
            return false;
        if (!IsClosedAt(DateTime.UtcNow))
            return true;

        // The deadline may have passed since this card was drawn. Do not send a vote
        // from the stale control; refresh the card immediately and ask for authoritative details.
        TranslateCard();
        _pollManager.RequestPollDetails(PollId);
        return false;
    }

    internal void TranslateCard()
    {
        RemoveAllChildren();
        _optionButtons.Clear();
        _optionCheckBoxes.Clear();
        BuildUI();
        if (_isVoting)
            DisableAllControls();
    }

    private BoxContainer CreateCard()
    {
        var card = new PanelContainer { StyleClasses = { "ArcaneDetailSurface" } };
        AddChild(card);
        var column = new BoxContainer { Orientation = LayoutOrientation.Vertical, SeparationOverride = 5 };
        card.AddChild(column);

        var header = new PanelContainer { StyleClasses = { "BackgroundDark" } };
        var line = new BoxContainer { Margin = new Thickness(9, 5), SeparationOverride = 8 };
        header.AddChild(line);
        column.AddChild(header);

        var title = new RichTextLabel { HorizontalExpand = true, VerticalAlignment = VAlignment.Center };
        var message = new FormattedMessage();
        message.PushTag(new MarkupNode("bold", null, null));
        message.AddText(_poll.Title);
        message.Pop();
        title.SetMessage(message);
        line.AddChild(title);

        var closed = IsClosedAt(DateTime.UtcNow);
        var status = Loc.GetString(closed ? "os-community-poll-closed" : "os-community-poll-active");
        var badge = new BoxContainer
        {
            SeparationOverride = 4,
            VerticalAlignment = VAlignment.Center,
            MouseFilter = MouseFilterMode.Stop,
            ToolTip = Loc.GetString(closed ? "os-community-poll-closed-tip" : "os-community-poll-active-tip")
        };
        badge.AddChild(new Label { Text = "●", FontColorOverride = closed ? Palettes.Neutral.Base : Palettes.Green.Base });
        badge.AddChild(new Label { Text = status, StyleClasses = { "LabelSubText" } });
        line.AddChild(badge);

        var body = new BoxContainer
        {
            Orientation = LayoutOrientation.Vertical,
            Margin = new Thickness(9, 0, 9, 6),
            SeparationOverride = 5
        };
        column.AddChild(body);

        if (!string.IsNullOrWhiteSpace(_poll.Description))
        {
            var description = new RichTextLabel { HorizontalExpand = true };
            description.SetMessage(_poll.Description);
            body.AddChild(description);
        }

        var meta = new WrapContainer { SeparationOverride = 12, CrossSeparationOverride = 0 };
        body.AddChild(meta);
        if (!string.IsNullOrWhiteSpace(_poll.CreatedByName))
        {
            var by = new RichTextLabel { HorizontalExpand = true };
            by.SetMessage(Loc.GetString("os-community-poll-by", ("name", _poll.CreatedByName)));
            // A long author name must not force a wider card.
            by.MaxWidth = 210;
            meta.AddChild(by);
        }

        var deadline = _poll.EndTime is { } end
            ? Loc.GetString("os-community-poll-deadline", ("time", end.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)))
            : Loc.GetString("os-community-poll-no-deadline");
        meta.AddChild(MetaLabel(deadline));
        if (_poll.AllowMultipleChoices)
            meta.AddChild(MetaLabel(Loc.GetString("os-community-poll-multiple")));

        _seenLabel = MetaLabel(Loc.GetString("os-community-poll-views", ("count", _poll.SeenCount)));
        meta.AddChild(_seenLabel);
        return body;
    }

    private static Label MetaLabel(string text) => new() { Text = text, StyleClasses = { "LabelSubText" } };

    private static BoxContainer CreateResultRow(PollOptionData option, float percentage, out PanelContainer panel)
    {
        panel = new PanelContainer { StyleClasses = { "PanelDark" } };
        var row = new BoxContainer { Margin = new Thickness(7, 3), SeparationOverride = 8 };
        panel.AddChild(row);

        var results = new BoxContainer
        {
            Orientation = LayoutOrientation.Vertical,
            HorizontalExpand = true,
            VerticalAlignment = VAlignment.Center,
            SeparationOverride = 2
        };
        row.AddChild(results);

        var caption = new BoxContainer { SeparationOverride = 6 };
        results.AddChild(caption);
        var text = new RichTextLabel { HorizontalExpand = true };
        text.SetMessage(option.OptionText);
        caption.AddChild(text);
        caption.AddChild(MetaLabel(Loc.GetString("os-community-poll-results",
            ("votes", option.VoteCount), ("percent", (int) Math.Round(percentage)))));

        results.AddChild(new ProgressBar { MaxValue = 100, Value = percentage, SetHeight = 5 });
        return row;
    }
}
