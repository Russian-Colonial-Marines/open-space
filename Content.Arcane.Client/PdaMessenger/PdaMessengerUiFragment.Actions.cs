using System.Globalization;
using System.Linq;
using Content.Arcane.Client.NanoGallery;
using Content.Arcane.Client.PDA;
using Content.Arcane.Shared.NanoGallery;
using Content.Arcane.Shared.PdaMessenger;
using Content.Client.Localizations;
using Robust.Shared.Input;
using Robust.Shared.Timing;

namespace Content.Arcane.Client.PdaMessenger;

public sealed partial class PdaMessengerUiFragment
{
    private readonly DynamicLocalizationManager _locale = IoCManager.Resolve<DynamicLocalizationManager>();
    private readonly Dictionary<string, string> _drafts = new();
    private readonly Dictionary<string, uint> _draftRevisions = new();
    private const int PortraitLoadsPerFrame = 3;
    private readonly Dictionary<(string, int, string), PdaMessengerPortraitControl> _portraits = new();
    private int _portraitLoadsRemaining;
    private readonly Dictionary<Guid, PdaMediaImage> _media = new();
    private readonly Dictionary<Guid, (float At, int Count)> _requests = new();
    private readonly List<(Guid Id, PdaMediaThumbnail Image)> _images = new();
    private readonly Dictionary<string, PdaMessengerContact> _members = new();
    private Guid? _groupCreateRequest;
    private bool _groupCreateFailed;
    private bool _isGroupCreatePane;
    private float _clock, _nextRequest;
    private Popup? _popup;
    private Action? _rebuildAux;
    private int _replyFocusVersion;
    private PdaMessengerUiState? _receiptState;
    private string? _receiptConversation;
    private string? _receiptSearch;
    private int _receiptCultureRevision;
    private const float ReceiptBatchInterval = 0.5f;
    private const float ReceiptRetryInterval = 6f;
    private const int ReceiptMaxPasses = 4;
    private int _receiptCap;
    private int _receiptPasses;
    private int? _receiptCursor;
    private int? _receiptOriginalDivider;
    private int _receiptOriginalUnreadCount;
    private bool _receiptEnteringPresentation;
    private bool _receiptIdle;
    private HashSet<int> _receiptVisibleIds = new();
    private float _nextReceiptBatch;
    private float _nextReceiptRetry;
    private int? _reply, _edit;
    private sealed record PendingMessageEdit(string Conversation, int Message, string Input, uint InputRevision)
    {
        public readonly HashSet<Guid> Attempts = new();
        public Guid LatestAttempt;
        public float? LockUntil;
    }

    private PendingMessageEdit? _pendingEdit;
    private uint _composerInputRevision;
    private string? _preEditText, _groupTitle, _lastServerConversation, _requestedConversation;
    internal event Action<IPdaMessengerUiMessagePayload>? OnAction;
    internal event Action<Guid>? OnMediaRequest;
    private PdaMessengerConversationSummary? Summary => _state?.Conversations.FirstOrDefault(c => c.Peer.UserId == _recipientId) is { ConversationId: not null } s ? s : null;
    private static string T(string key) => Loc.GetString("pda-messenger-ui-" + key);

    private void WireActions()
    {
        GroupButton.OnPressed += _ => ShowGroup();
        PresenceButton.OnPressed += _ => ShowPresence();
        FindButton.OnPressed += _ =>
        {
            ChatSearchInput.Visible = !ChatSearchInput.Visible;
            if (ChatSearchInput.Visible)
                ChatSearchInput.GrabKeyboardFocus();
            else
                ChatSearchInput.SetText(string.Empty, invokeEvent: true);
        };
        ChatSearchInput.OnTextChanged += _ => Redraw();
        WireToolbarIcons();
        SendButton.Label.Visible = false;
        SendButton.CanKeyboardFocus = true;
        SendButton.AddChild(_sendGlyph);
        ChatMenuButton.OnPressed += _ => ShowChatMenu();
        ChatProfileButton.OnPressed += _ => ShowProfile();
        AttachButton.AddChild(_attachmentGlyph);
        AttachButton.OnPressed += _ => ShowPicker();
        ComposerContext.OnPressed += _ => CancelComposerContext();
    }

    private void CultureChanged(CultureInfo previous, CultureInfo current)
    {
        ClosePopup();
        _cultureRevision++;
        SearchInput.PlaceHolder = T("search");
        MessageInput.PlaceHolder = T("input");
        SendButton.Text = SendButton.ToolTip = T("send");
        EmptyChatLabel.Text = T("select-chat");
        GroupButton.ToolTip = T("new-group");
        FindButton.ToolTip = ChatSearchInput.PlaceHolder = T("find-chat");
        ChatMenuButton.ToolTip = T("chat-menu");
        AttachButton.ToolTip = T("attach");
        BackToContactsButton.ToolTip = T("back");
        _rebuildAux?.Invoke();
        UpdateComposerContext();
        _drawnHistory = default;
        if (_state is { } state)
            UpdateState(state);
    }

    private void ResetAccountPresentation()
    {
        ClosePopup();
        CloseAux();
        _drafts.Clear();
        _draftRevisions.Clear();
        _pendingSends.Clear();
        ClearRetainedRows();
        _portraits.Clear();
        _media.Clear();
        _requests.Clear();
        _images.Clear();
        _members.Clear();
        _groupTitle = null;
        _groupCreateRequest = null;
        _groupCreateFailed = false;
        _requestedConversation = _lastServerConversation = null;
        ClearForward();
        ResetComposition(restore: false);
    }

    private void RememberDraft(bool textChanged = false)
    {
        if (GetConversationId() is not { } id)
            return;

        var text = MessageInput.Text;
        if (textChanged || text != _drafts.GetValueOrDefault(id, ""))
            _draftRevisions[id] = _draftRevisions.GetValueOrDefault(id) + 1;

        if (text.Length == 0)
            _drafts.Remove(id);
        else
            _drafts[id] = text;
    }

    private void RestoreDraft()
    {
        MessageInput.Text = GetConversationId() is { } id ? _drafts.GetValueOrDefault(id, "") : "";
        if (_state is { } state)
            ConfirmPendingSend(state);
    }

    private void RequestConversation(string? id)
    {
        StopLocalTyping();
        if (_messageSelectionScope is { } scope && id != scope.Conversation)
            EndMessageSelection();
        _requestedConversation = id;
        OnOpenConversation?.Invoke(id);
    }

    private void SyncConversation(PdaMessengerUiState state)
    {
        var server = state.ActiveConversationId;
        if (_replyFocusVersion != state.ReplyFocusVersion)
        {
            _replyFocusVersion = state.ReplyFocusVersion;
            if (server != null)
            {
                ClosePopup();
                CloseAux();
                ChatSearchInput.Visible = false;
                ChatSearchInput.Clear();
                _showCompactChat = true;
                _lastServerConversation = null;
                _requestedConversation = null;
            }
        }

        // The relay can open its new snapshot before the result message reaches the form.
        if (_groupCreateRequest != null && _isGroupCreatePane)
            return;

        if (_requestedConversation != null && server != _requestedConversation && server == _lastServerConversation)
            return;
        if (server != null && server != GetConversationId() && (_recipientId == null || server != _lastServerConversation))
        {
            var summary = state.Conversations.FirstOrDefault(thread => thread.ConversationId == server);
            var peer = summary.ConversationId != null ? summary.Peer : default;
            if (string.IsNullOrEmpty(peer.UserId) && state.Self is { } self)
            {
                // A listed direct contact can be open before a conversation summary exists.
                peer = state.Contacts.Find(contact => contact.UserId != self.UserId &&
                    PdaMessengerConversation.GetId(self.UserId, contact.UserId) == server);
            }

            if (!string.IsNullOrEmpty(peer.UserId))
            {
                ClosePopup();
                CloseAux();
                ResetComposition();
                RememberDraft();
                ChatSearchInput.Visible = false;
                ChatSearchInput.Clear();
                _recipientId = peer.UserId;
                _selectedFallbackPeer = peer;
                RestoreDraft();
                _showCompactChat = true;
            }
        }
        else if (server != null && server != _lastServerConversation)
            _showCompactChat = true;
        _lastServerConversation = server;
        _requestedConversation = null;
    }

    private static string PresenceText(PdaMessengerPresence value) => T(value switch
    {
        PdaMessengerPresence.Inactive => "presence-inactive",
        PdaMessengerPresence.DoNotDisturb => "presence-dnd",
        _ => "presence-active",
    });

    private StyleBoxFlat PresenceDot(PdaMessengerPresence value) => value switch
    {
        PdaMessengerPresence.Inactive => _warnDotBox,
        PdaMessengerPresence.DoNotDisturb => _dangerDotBox,
        _ => _onlineDotBox,
    };

    private PdaMessengerPortraitControl Portrait(PdaMessengerContact contact, int size, string slot)
    {
        var key = (contact.UserId, size, slot);
        if (!_portraits.TryGetValue(key, out var control))
        {
            if (_portraits.Count >= 256)
                foreach (var old in _portraits.Where(pair => !pair.Value.IsInsideTree).Select(pair => pair.Key).ToArray())
                    _portraits.Remove(old);
            control = new PdaMessengerPortraitControl(size, TryReservePortraitLoad);
            if (_portraits.Count < 256)
                _portraits[key] = control;
        }
        control.Orphan();
        control.SetPortrait(contact.Portrait, contact.Name);
        return control;
    }

    private bool TryReservePortraitLoad()
    {
        if (_portraitLoadsRemaining <= 0)
            return false;

        _portraitLoadsRemaining--;
        return true;
    }

    private Button ActionButton(string key, Action action, bool clipText = true)
    {
        var button = new Button { Text = T(key), StyleBoxOverride = _sendButtonBox, ClipText = clipText };
        button.Label.FontColorOverride = _palette.Fg;
        button.OnPressed += _ => action();
        return button;
    }

    private void BeginAux(string title, Action rebuild, Action? back = null, bool iconBack = false, bool showBack = true)
    {
        ClosePopup();
        _activeGroupEdit = null;
        _refreshAux = null;
        _isPersonalProfile = false;
        _commonGroupsLookup = null;
        EndMessageSelection();
        _isGroupCreatePane = false;
        _rebuildAux = rebuild;
        ResetReadReceipt();
        MainPane.Visible = false;
        AuxiliaryPane.Visible = true;
        AuxiliaryPane.RemoveAllChildren();
        var header = new BoxContainer { Orientation = LayoutOrientation.Horizontal, SeparationOverride = 6 };
        if (showBack)
        {
            header.AddChild(iconBack
                ? ProfileAction("back", ProfileGlyph("arrow_back"), back ?? CloseAux, iconOnly: true)
                : ActionButton("back", back ?? CloseAux, clipText: false));
        }
        header.AddChild(new Label { Text = title, HorizontalExpand = true, ClipText = true });
        AuxiliaryPane.AddChild(header);
    }

    private void CloseAux()
    {
        ClosePopup();
        _activeGroupEdit = null;
        _refreshAux = null;
        _isPersonalProfile = false;
        _commonGroupsLookup = null;
        _isGroupCreatePane = false;
        _rebuildAux = null;
        AuxiliaryPane.Visible = false;
        AuxiliaryPane.RemoveAllChildren();
        MainPane.Visible = true;
    }

    private BoxContainer ListArea()
    {
        var body = new BoxContainer { Orientation = LayoutOrientation.Vertical, SeparationOverride = 3, HorizontalExpand = true };
        var scroll = new ScrollContainer { HScrollEnabled = false, VerticalExpand = true, HorizontalExpand = true };
        scroll.AddChild(body);
        AuxiliaryPane.AddChild(scroll);
        return body;
    }

    private void ShowGroup()
    {
        BeginAux(T("new-group"), ShowGroup);
        _isGroupCreatePane = true;
        if (_state is not { } state)
            return;

        var title = new LineEdit { Text = _groupTitle ?? "", PlaceHolder = T("group-title"), IsValid = t => t.Length <= PdaMessengerConversation.MaxTitleLength };
        AuxiliaryPane.AddChild(title);
        var list = ListArea();
        var error = new Label { Text = T("group-create-failed"), FontColorOverride = DangerColor, ClipText = true };
        var buttons = new List<(string UserId, Button Button)>();
        var create = new Button { Text = T("create-group"), StyleBoxOverride = _sendButtonBox, ClipText = true };
        create.Label.FontColorOverride = _palette.Fg;
        create.OnPressed += _ =>
        {
            if (_groupCreateRequest != null || _state is not { Status: PdaMessengerStatus.Connected } latest ||
                !CanCreate(latest) || !PdaMessengerConversation.TryTitle(title.Text, out var normalized))
                return;

            var request = Guid.NewGuid();
            _groupCreateRequest = request;
            _groupCreateFailed = false;
            Refresh(latest);
            OnAction?.Invoke(new PdaMessengerCreateGroup(normalized, _members.Keys.ToList(), request));
        };

        bool CanCreate(PdaMessengerUiState latest) =>
            _members.Count is > 0 and < PdaMessengerConversation.MaxGroupSize &&
            _members.Keys.All(id => latest.Contacts.Exists(contact => contact.UserId == id));

        void Refresh(PdaMessengerUiState latest)
        {
            var pending = _groupCreateRequest != null;
            error.Visible = _groupCreateFailed;
            title.Editable = !pending;
            create.Disabled = pending || latest.Status != PdaMessengerStatus.Connected ||
                !PdaMessengerConversation.TryTitle(title.Text, out _) || !CanCreate(latest);

            var available = latest.Contacts.Select(contact => contact.UserId).ToHashSet();
            foreach (var (id, button) in buttons)
                button.Disabled = pending || !_members.ContainsKey(id) && !available.Contains(id);
        }

        // Keep selected contacts visible so a rejected request can be corrected even if an invitee went offline.
        foreach (var contact in state.Contacts.Concat(_members.Values).DistinctBy(contact => contact.UserId))
        {
            var row = new BoxContainer { Orientation = LayoutOrientation.Horizontal, SeparationOverride = 5 };
            row.AddChild(Portrait(contact, 28, "group-form"));
            var job = contact.FormatJobTitle();
            var select = new Button { Text = string.IsNullOrWhiteSpace(job) ? contact.Name : $"{contact.Name} ({job})", ClipText = true, HorizontalExpand = true, ToggleMode = true, Pressed = _members.ContainsKey(contact.UserId) };
            select.OnPressed += _ =>
            {
                if (_groupCreateRequest != null || _state is not { } latest)
                    return;

                if (!_members.Remove(contact.UserId) && _members.Count < PdaMessengerConversation.MaxGroupSize - 1 &&
                    latest.Contacts.Exists(available => available.UserId == contact.UserId))
                    _members.Add(contact.UserId, contact);

                _groupCreateFailed = false;
                select.Pressed = _members.ContainsKey(contact.UserId);
                Refresh(latest);
            };
            buttons.Add((contact.UserId, select));
            row.AddChild(select);
            list.AddChild(row);
        }

        title.OnTextChanged += _ =>
        {
            _groupTitle = title.Text;
            _groupCreateFailed = false;
            Refresh(_state ?? state);
        };
        _refreshAux = Refresh;
        Refresh(state);
        AuxiliaryPane.AddChild(error);
        AuxiliaryPane.AddChild(create);
    }

    internal void UpdateGroupCreate(PdaMessengerGroupCreateResult result)
    {
        if (Disposed || _groupCreateRequest != result.RequestId)
            return;

        _groupCreateRequest = null;
        _groupCreateFailed = !result.Accepted;
        if (result.Accepted)
        {
            _groupTitle = null;
            _members.Clear();
            if (_isGroupCreatePane)
            {
                _requestedConversation = null;
                CloseAux();
                if (_state is { } state)
                    UpdateState(state);
            }
        }
        else if (_isGroupCreatePane && _state is { } state)
        {
            _refreshAux?.Invoke(state);
        }
    }

    private void Command(PdaMessengerAction action, int message = -1, string text = "", byte reaction = 0)
    {
        if (GetConversationId() is { } id)
            OnAction?.Invoke(new PdaMessengerCommand(action, id, message, text, reaction));
    }

    private bool Muted => _state?.MutedConversationIds.Contains(GetConversationId() ?? "") == true;
    private void ToggleMute()
    {
        Command(Muted ? PdaMessengerAction.Unmute : PdaMessengerAction.Mute);
        CloseAux();
    }

    private BoxContainer CreatePopup(float minimumWidth = 230)
    {
        ClosePopup();
        var popup = new Popup();
        var panel = new PanelContainer { MinWidth = minimumWidth, PanelOverride = _rowNormalBox };
        var list = new BoxContainer { Orientation = LayoutOrientation.Vertical, SeparationOverride = 2 };
        panel.AddChild(list);
        popup.AddChild(panel);
        _popup = popup;
        popup.OnPopupHide += () => { if (_popup == popup) _popup = null; };
        return list;
    }

    private void ClosePopup()
    {
        var old = _popup;
        _popup = null;
        old?.Close();
    }

    private void ShowChatMenu()
    {
        var list = CreatePopup();
        list.AddChild(ActionButton(Muted ? "unmute" : "mute", () => { ClosePopup(); ToggleMute(); }));
        list.AddChild(ActionButton(Summary?.IsGroup == true ? "group-info" : "profile", ShowProfile));
        _popup?.OpenAtMouse();
    }

    private void ShowProfile()
    {
        if (Summary is { IsGroup: true } group)
        {
            ShowGroupInfo(group.ConversationId);
            return;
        }

        if ((_state?.Contacts.FirstOrDefault(c => c.UserId == _recipientId) is { UserId: not null } online
                ? online
                : _selectedFallbackPeer) is { } peer)
            ShowPersonalProfile(peer);
    }

    private void ShowPicker()
    {
        BeginAux(T("attach"), ShowPicker);
        var list = ListArea();
        var gallery = _state?.Gallery;
        _refreshAux = next =>
        {
            if (gallery == null ? next.Gallery.Count != 0 : !gallery.SequenceEqual(next.Gallery))
                ShowPicker();
        };
        if (gallery is not { Count: > 0 } entries)
        {
            var empty = new RichTextLabel { ModulateSelfOverride = _palette.FgMuted, HorizontalExpand = true };
            empty.SetMessage(T("gallery-empty"));
            list.AddChild(empty);
            return;
        }
        foreach (var entry in entries)
        {
            var button = new ContainerButton { StyleBoxOverride = _rowNormalBox, HorizontalExpand = true };
            var title = NanoGalleryFragment.DisplayTitle(entry);
            button.ToolTip = title;
            var row = new BoxContainer { Orientation = LayoutOrientation.Horizontal, SeparationOverride = 5 };
            row.AddChild(Thumbnail(entry.ImageId, 42, 52));
            row.AddChild(new Label { Text = title, ClipText = true, HorizontalExpand = true });
            button.AddChild(row);
            button.OnPressed += _ => PreviewAttachment(entry.ImageId);
            list.AddChild(button);
        }
    }

    private (int Post, Guid Image, RichTextLabel Caption)? _chatImage;

    private void ShowImage(int post, Guid id, PdaMediaZoomViewport? viewer = null)
    {
        var message = FindCurrentMessage(post);
        if (message.ImageId != id || IsBlockedMessage(message) && !IsBlockedMessageRevealed(message))
        {
            CloseAux();
            return;
        }

        if (viewer == null)
        {
            viewer = new PdaMediaZoomViewport(260);
            TrackThumbnail(id, viewer.Image);
        }

        viewer.RefreshLocalization();
        BeginAux(T("image-preview"), () => ShowImage(post, id, viewer));
        AuxiliaryPane.AddChild(viewer);
        var caption = new RichTextLabel { HorizontalExpand = true, ModulateSelfOverride = _palette.Fg };
        AuxiliaryPane.AddChild(caption);
        _chatImage = (post, id, caption);
        RefreshChatImage();
    }

    private void RefreshChatImage()
    {
        if (_chatImage is not { } viewer)
            return;
        if (!viewer.Caption.IsInsideTree)
        {
            _chatImage = null;
            return;
        }

        var message = FindCurrentMessage(viewer.Post);
        if (message.ImageId != viewer.Image || IsBlockedMessage(message) && !IsBlockedMessageRevealed(message))
        {
            _chatImage = null;
            CloseAux();
            return;
        }

        viewer.Caption.Visible = !string.IsNullOrEmpty(message.Text);
        var text = new FormattedMessage();
        text.AddText(message.Text);
        viewer.Caption.SetMessage(text);
    }

    private PdaMediaThumbnail Thumbnail(Guid id, int height, int width = 340)
    {
        var image = new PdaMediaThumbnail { SetHeight = height, MinWidth = Math.Min(112, width), MaxWidth = width, HorizontalExpand = true };
        TrackThumbnail(id, image);
        return image;
    }

    private void TrackThumbnail(Guid id, PdaMediaThumbnail image)
    {
        if (_media.TryGetValue(id, out var cached))
            image.SetImage(cached);
        _images.Add((id, image));
    }

    protected override void FrameUpdate(FrameEventArgs args)
    {
        base.FrameUpdate(args);
        _portraitLoadsRemaining = PortraitLoadsPerFrame;
        UpdateTypingFrame();
        UpdateReadReceipt();
        _clock += args.DeltaSeconds;
        UpdateGroupEditTimeout();
        if (_pendingEdit is { LockUntil: { } deadline } edit && _clock >= deadline)
        {
            // Unlock the editor but keep earlier attempts for the same unchanged input.
            edit.LockUntil = null;
            UpdateComposerState();
        }
        if (_clock < _nextRequest || !VisibleInTree)
            return;
        _images.RemoveAll(x => x.Image.Disposed || !x.Image.IsInsideTree);
        foreach (var (id, image) in _images)
        {
            var retry = _requests.GetValueOrDefault(id);
            if (!image.VisibleInTree || _media.ContainsKey(id) || retry.At > _clock || retry.Count >= 3)
                continue;
            if (_requests.Count >= 128 && !_requests.ContainsKey(id))
                _requests.Remove(_requests.Keys.First());
            _requests[id] = (_clock + 3, retry.Count + 1);
            _nextRequest = _clock + 0.18f;
            OnMediaRequest?.Invoke(id);
            break;
        }
    }

    private void UpdateReadReceipt()
    {
        if (_state is not { Status: PdaMessengerStatus.Connected, Self: { } self, ActiveConversationId: { } id } state ||
            id != GetConversationId() || _drawnHistory.ConvId != id || !ActiveChatPane.VisibleInTree)
        {
            ResetReadReceipt();
            return;
        }

        var search = ChatSearchInput.Text.Trim();
        var cap = Math.Max(1, _config.GetCVar(ArcanePdaMessengerCVars.HistoryCap));
        var enteredPresentation = _receiptConversation != id || _receiptSearch != search ||
            _receiptCultureRevision != _cultureRevision;
        var unreadCount = Summary.GetValueOrDefault().UnreadCount;
        if (enteredPresentation)
        {
            // A live arrival after opening an already-read chat is not a backlog.
            _receiptEnteringPresentation = unreadCount > 0;
            _receiptOriginalDivider = state.FirstUnreadMessageId;
            _receiptOriginalUnreadCount = unreadCount;
        }
        else if (state.FirstUnreadMessageId != _receiptOriginalDivider || unreadCount < _receiptOriginalUnreadCount)
            _receiptEnteringPresentation = false;

        var changedCap = _receiptCap != cap;
        if (enteredPresentation || changedCap || !ReferenceEquals(_receiptState, state))
        {
            var visibleIds = state.ActiveMessages.Where(post => _messageRows.ContainsKey(post.Id) &&
                post.SenderId != self.UserId && post.GroupMembersAdded == null && (unreadCount > 0 || !post.IsRead))
                .Select(post => post.Id).ToHashSet();
            // Unrelated snapshots can repeat the same receipt work. Only a new
            // presentation, batch size or newly eligible row should rearm the first pass.
            if (enteredPresentation || changedCap || !visibleIds.IsSubsetOf(_receiptVisibleIds))
            {
                _receiptPasses = 0;
                _receiptIdle = false;
                _receiptCursor = null;
            }
            _receiptVisibleIds = visibleIds;
        }
        _receiptState = state;
        _receiptConversation = id;
        _receiptSearch = search;
        _receiptCultureRevision = _cultureRevision;
        _receiptCap = cap;
        if (_receiptIdle || _clock < _nextReceiptBatch || _receiptPasses >= ReceiptMaxPasses ||
            (_receiptCursor is null && _receiptPasses > 0 && _clock < _nextReceiptRetry))
            return;

        // A cap change may leave more rows drawn than one current request can acknowledge.
        // Page the visible IDs oldest first so the first unread divider keeps its normal meaning.
        var displayed = state.ActiveMessages.Where(post => (_receiptCursor is not { } cursor || post.Id > cursor) &&
                _messageRows.ContainsKey(post.Id) && post.SenderId != self.UserId &&
                post.GroupMembersAdded == null && (!post.IsRead || _receiptPasses == 0 && unreadCount > 0))
            .OrderBy(post => post.Id)
            .Select(post => post.Id).Take(cap).ToArray();
        if (displayed.Length == 0)
        {
            // Nothing from this presentation is left to create an unread divider.
            _receiptEnteringPresentation = false;
            if (_receiptCursor is null)
                _receiptIdle = true;
            else
            {
                // A full final batch can be followed by an empty page.
                _receiptCursor = null;
                _receiptPasses++;
            }
            return;
        }

        // Briefly pace actual sends, even if a snapshot or presentation restarts the pass.
        // The longer deadline is only for retries, not newly displayed history.
        _nextReceiptBatch = _clock + ReceiptBatchInterval;
        _nextReceiptRetry = _clock + ReceiptRetryInterval;
        if (displayed.Length == cap)
            _receiptCursor = displayed[^1];
        else
        {
            _receiptCursor = null;
            // A locally cleared badge is not confirmation from the message server.
            _receiptPasses++;
        }

        OnAction?.Invoke(new PdaMessengerAcknowledgeConversation(id, displayed, _receiptEnteringPresentation));
    }

    private void ResetReadReceipt()
    {
        _receiptState = null;
        _receiptConversation = null;
        _receiptSearch = null;
        _receiptCursor = null;
        _receiptVisibleIds.Clear();
    }

    internal void UpdateMedia(PdaMediaImageMessage message)
    {
        if (!_requests.Remove(message.ImageId) || !message.Image.IsValid())
            return;
        if (_media.Count >= 128 && !_media.ContainsKey(message.ImageId))
            _media.Remove(_media.Keys.First());
        _media[message.ImageId] = message.Image;
        foreach (var (id, image) in _images)
            if (id == message.ImageId && image.IsInsideTree && !image.Disposed)
                image.SetImage(message.Image);
    }

    private void Redraw()
    {
        _drawnHistory = default;
        UpdateChatPane();
    }

    internal void UpdateEdit(PdaMessengerEditResult result)
    {
        if (_pendingEdit is not { } pending || !pending.Attempts.Remove(result.RequestId))
            return;

        if (result.Accepted)
        {
            _pendingEdit = null;
            if (GetConversationId() == pending.Conversation && _edit == pending.Message &&
                _composerInputRevision == pending.InputRevision && MessageInput.Text == pending.Input)
            {
                ResetComposition();
                return;
            }
        }
        else
        {
            if (pending.LatestAttempt == result.RequestId)
                pending.LockUntil = null;
            if (pending.Attempts.Count == 0)
                _pendingEdit = null;
        }

        UpdateComposerState();
    }

    private void ResetComposition(bool restore = true)
    {
        _pendingEdit = null;
        _reply = null;
        _edit = null;
        if (restore && _preEditText is { } old)
            MessageInput.Text = old;
        _preEditText = null;
        UpdateComposerContext();
    }

    // The bundled Exo2 and Noto fallback fonts lack the vertical ellipsis.
    private readonly MenuGlyph _menuGlyph = new()
    {
        MinSize = new Vector2(16),
        HorizontalAlignment = HAlignment.Center,
        VerticalAlignment = VAlignment.Center,
        MouseFilter = MouseFilterMode.Ignore,
    };

    private sealed class MenuGlyph : Control
    {
        public Color Ink { get; set; } = Color.White;
        public bool Horizontal { get; init; }

        protected override void Draw(DrawingHandleScreen handle)
        {
            base.Draw(handle);
            var center = PdaPixelGlyph.Center(this);
            for (var i = -1; i <= 1; i++)
                handle.DrawCircle(center + (Horizontal ? new Vector2(i * 5, 0) : new Vector2(0, i * 5)) * UIScale, 1.5f * UIScale, Ink);
        }
    }

    private readonly AttachmentGlyph _attachmentGlyph = new()
    {
        MinSize = new Vector2(16),
        HorizontalAlignment = HAlignment.Center,
        VerticalAlignment = VAlignment.Center,
        MouseFilter = MouseFilterMode.Ignore,
    };

    private sealed class AttachmentGlyph : Control
    {
        private static readonly Vector2[] Points =
        {
            new(11, 5), new(7, 9), new(7, 11), new(9, 11), new(13, 7), new(13, 4),
            new(12, 3), new(10, 3), new(4, 9), new(4, 12), new(6, 14), new(9, 14), new(14, 9),
        };

        public Color Ink { get; set; } = Color.White;

        protected override void Draw(DrawingHandleScreen handle)
        {
            base.Draw(handle);
            // The stroke spans x=4..14 and y=3..14, not the whole design box.
            var center = (Vector2) PixelSize / 2f;
            var inkCenter = new Vector2((4 + 14) / 2f, (3 + 14) / 2f);
            for (var i = 1; i < Points.Length; i++)
                handle.DrawLine(center + (Points[i - 1] - inkCenter) * UIScale,
                    center + (Points[i] - inkCenter) * UIScale, Ink);
        }
    }
}
