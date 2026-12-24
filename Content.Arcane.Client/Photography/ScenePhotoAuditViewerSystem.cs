using System.Globalization;
using System.Linq;
using Content.Arcane.Shared.Photography;
using Content.Client.Administration.UI.CustomControls;
using Content.Client.Administration.UI.Logs;
using Content.Client.Localizations;
using Content.Client.UserInterface.Controls;
using Content.Shared.Database;
using Content.Shared.Guidebook;
using Robust.Shared.Timing;

namespace Content.Arcane.Client.Photography;

public sealed partial class ScenePhotoAuditViewerSystem : EntitySystem
{
    private const int WindowLimit = 4;
    private const int PendingLimit = 16;
    private const int MaxRetries = 4;
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan QueueTimeout = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan MinRetryDelay = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan MaxRetryDelay = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan RetryCushion = TimeSpan.FromMilliseconds(50);

    [Dependency] private DynamicLocalizationManager _localization = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private IUserInterfaceManager _ui = default!;

    private readonly Dictionary<Guid, AuditWindow> _windows = new();
    private readonly Dictionary<Guid, PendingRequest> _pending = new();
    private readonly HashSet<AuditLogButton> _buttons = new();
    private readonly List<Guid> _expired = new();
    private TimeSpan _nextRequestAt;
    private long _nextOrder;
    private long _nextAttempt;

    internal int ActiveButtonCount => _buttons.Count;
    internal bool HasOpenWindow(Guid id) => _windows.ContainsKey(id);
    internal bool HasLoadedImage(Guid id) => _windows.TryGetValue(id, out var entry) && entry.Texture != null;
    internal bool HasPending(Guid id) => _pending.ContainsKey(id);
    internal long ActiveAttempt(Guid id) => _pending.TryGetValue(id, out var request) && request.InFlight ? request.Attempt : 0;

    internal void CloseWindow(Guid id)
    {
        if (_windows.TryGetValue(id, out var entry))
            entry.Window.Close();
    }

    public override void Initialize()
    {
        base.Initialize();
        _localization.CultureChanged += OnCultureChanged;
        SubscribeNetworkEvent<ScenePhotoAuditResponse>(OnImage);
        AdminLogsControl.LogControlsAdded += AddControl;
    }

    public override void Shutdown()
    {
        AdminLogsControl.LogControlsAdded -= AddControl;
        _localization.CultureChanged -= OnCultureChanged;
        _buttons.Clear();
        _pending.Clear();
        _expired.Clear();
        _nextRequestAt = TimeSpan.Zero;
        foreach (var entry in _windows.Values.ToArray())
            entry.Window.Close();
        base.Shutdown();
    }

    public override void Update(float frameTime)
    {
        if (_pending.Count == 0)
            return;

        PumpQueue(_timing.RealTime);
    }

    private void OnCultureChanged(CultureInfo before, CultureInfo after)
    {
        foreach (var button in _buttons)
            button.Text = Loc.GetString("scene-photo-log-view");

        foreach (var entry in _windows.Values)
        {
            entry.Window.Title = Loc.GetString("scene-photo-log-title");
            if (entry.Error is { } error)
                error.Text = Loc.GetString(entry.ErrorKey);
            if (entry.Retry is { } retry)
                retry.Text = Loc.GetString("scene-photo-log-retry");
            if (entry.Disclaimer is { } disclaimer)
                ScenePhotoTexture.SetDisclaimer(disclaimer);
        }
    }

    private void AddControl(AdminLogLabel label, Control parent, int round)
    {
        if (!ReferenceEquals(parent.UserInterfaceManager, _ui) ||
            label.Log.Type != LogType.Action ||
            !ScenePhotoAuditReference.TryFind(label.Log.Message, out var capturedRound, out var id))
            return;

        var button = new AuditLogButton(_buttons, Loc)
        {
            Text = Loc.GetString("scene-photo-log-view"),
            HorizontalAlignment = Control.HAlignment.Left,
            Visible = label.Visible,
        };
        button.OnPressed += _ =>
        {
            if (_windows.TryGetValue(id, out var existing))
            {
                existing.Window.MoveToFront();
                if (existing.Texture != null)
                    return;
            }

            RequestImage(capturedRound, id);
        };
        label.OnVisibilityChanged += control => button.Visible = control.Visible;
        parent.AddChild(button);
    }

    internal void RequestImage(int round, Guid id)
    {
        if (id == Guid.Empty || round < 0)
            return;

        var now = _timing.RealTime;
        PruneExpired(now);

        if (_pending.ContainsKey(id) || _pending.Count >= PendingLimit)
            return;

        _pending.Add(id, new PendingRequest(round, id, ++_nextOrder, now, now + QueueTimeout));
        PumpQueue(now);
    }

    private void PruneExpired(TimeSpan now)
    {
        _expired.Clear();
        foreach (var (pendingId, entry) in _pending)
        {
            if (entry.Deadline <= now)
                _expired.Add(pendingId);
        }

        foreach (var pendingId in _expired)
        {
            if (_pending.TryGetValue(pendingId, out var request))
                Timeout(request);
        }

        _expired.Clear();
    }

    private void PumpQueue(TimeSpan now)
    {
        PruneExpired(now);
        if (_pending.Count == 0 || now < _nextRequestAt)
            return;

        PendingRequest? next = null;
        foreach (var entry in _pending.Values)
        {
            if (entry.InFlight)
                return;

            if (entry.NextAttempt <= now && (next == null || entry.Order < next.Order))
                next = entry;
        }

        if (next == null)
            return;

        next.InFlight = true;
        next.Attempt = ++_nextAttempt;
        next.Deadline = now + RequestTimeout;
        RaiseNetworkEvent(new ScenePhotoAuditRequest(next.Round, next.Id, next.Attempt));
    }

    private void OnImage(ScenePhotoAuditResponse ev)
    {
        var now = _timing.RealTime;
        // A late response cannot satisfy a new attempt for the same photograph.
        if (!_pending.TryGetValue(ev.Id, out var request) || !request.InFlight || request.Attempt != ev.Attempt)
            return;

        if (request.Deadline <= now)
        {
            Timeout(request);
            PumpQueue(now);
            return;
        }

        if (ev.Status == ScenePhotoAuditStatus.RetryLater)
        {
            if (request.Retries >= MaxRetries)
            {
                Timeout(request);
                PumpQueue(now);
                return;
            }

            var delay = ev.RetryAfter + RetryCushion;
            if (delay < MinRetryDelay)
                delay = MinRetryDelay;
            else if (delay > MaxRetryDelay)
                delay = MaxRetryDelay;

            request.Retries++;
            request.InFlight = false;
            request.Order = ++_nextOrder;
            request.NextAttempt = now + delay;
            request.Deadline = request.NextAttempt + QueueTimeout;
            if (request.NextAttempt > _nextRequestAt)
                _nextRequestAt = request.NextAttempt;
            return;
        }

        _pending.Remove(ev.Id);
        var pixels = ev.Status == ScenePhotoAuditStatus.Ok && ev.Pixels is { Length: ScenePhotoRules.PixelBytes } image
            ? image
            : null;
        ShowOrUpdateWindow(ev.Id, pixels);
        PumpQueue(now);
    }

    private void Timeout(PendingRequest request)
    {
        _pending.Remove(request.Id);
        ShowOrUpdateWindow(request.Id, null, request.Round);
    }

    private void ShowOrUpdateWindow(Guid id, byte[]? pixels, int? retryRound = null)
    {
        if (_windows.TryGetValue(id, out var existing))
        {
            if (pixels != null)
            {
                if (existing.Texture == null)
                    ShowImage(existing, pixels);
            }
            else if (existing.Texture == null)
            {
                ShowError(existing, id, retryRound);
            }
            existing.Window.MoveToFront();
            return;
        }

        if (_windows.Count >= WindowLimit)
            _windows.First().Value.Window.Close();

        var window = new FancyWindow
        {
            Title = Loc.GetString("scene-photo-log-title"),
            MinSize = new Vector2(322, 340),
            HelpGuidebookIds = new List<ProtoId<GuideEntryPrototype>> { new("ArcaneScenePhotography") },
        };
        var body = new BoxContainer
        {
            Orientation = BoxContainer.LayoutOrientation.Vertical,
            SeparationOverride = 6,
            Margin = new Thickness(8),
        };
        window.ContentsContainer.AddChild(body);
        var entry = new AuditWindow(window, body);
        if (pixels != null)
            ShowImage(entry, pixels);
        else
            ShowError(entry, id, retryRound);

        _windows.Add(id, entry);
        window.OnClose += () =>
        {
            _windows.Remove(id);
            _pending.Remove(id);
            window.Dispose();
            entry.Texture?.Dispose();
        };
        window.OpenCentered();
    }

    private void ShowError(AuditWindow entry, Guid id, int? retryRound)
    {
        entry.Body.RemoveAllChildren();
        entry.ErrorKey = retryRound == null ? "scene-photo-log-missing" : "scene-photo-log-timeout";
        var error = new Label { Text = Loc.GetString(entry.ErrorKey) };
        entry.Error = error;
        entry.Body.AddChild(error);
        entry.Retry = null;
        if (retryRound is not { } round)
            return;

        var retry = new Button { Text = Loc.GetString("scene-photo-log-retry") };
        retry.OnPressed += _ => RequestImage(round, id);
        entry.Retry = retry;
        entry.Body.AddChild(retry);
    }

    private static void ShowImage(AuditWindow entry, byte[] pixels)
    {
        var texture = ScenePhotoTexture.Create(pixels);
        entry.Texture = texture;
        entry.Error = null;
        entry.Retry = null;
        entry.Body.RemoveAllChildren();
        entry.Body.AddChild(new TextureRect
        {
            Texture = texture,
            MinSize = new Vector2(288, 288),
            Stretch = TextureRect.StretchMode.KeepAspectCentered,
            HorizontalExpand = true,
            VerticalExpand = true,
        });
        var disclaimer = ScenePhotoTexture.Disclaimer();
        entry.Disclaimer = disclaimer;
        entry.Body.AddChild(disclaimer);
    }

    private sealed class AuditLogButton(HashSet<AuditLogButton> active, ILocalizationManager loc) : Button
    {
        protected override void EnteredTree()
        {
            base.EnteredTree();
            active.Add(this);
            Text = loc.GetString("scene-photo-log-view");
        }

        protected override void ExitedTree()
        {
            active.Remove(this);
            base.ExitedTree();
        }
    }

    private sealed class PendingRequest(int round, Guid id, long order, TimeSpan nextAttempt, TimeSpan deadline)
    {
        public readonly int Round = round;
        public readonly Guid Id = id;
        public long Order = order;
        public TimeSpan NextAttempt = nextAttempt;
        public TimeSpan Deadline = deadline;
        public bool InFlight;
        public long Attempt;
        public int Retries;
    }

    private sealed class AuditWindow(FancyWindow window, BoxContainer body)
    {
        public readonly FancyWindow Window = window;
        public readonly BoxContainer Body = body;
        public OwnedTexture? Texture;
        public Label? Error;
        public string ErrorKey = "scene-photo-log-missing";
        public Button? Retry;
        public RichTextLabel? Disclaimer;
    }
}
