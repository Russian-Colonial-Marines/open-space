using Content.Client.Administration.Managers;
using Content.Client.Popups;
using Content.OpenSpace.Shared.Polls;

namespace Content.OpenSpace.Client.Polls;

/// <summary>Owns the single editor for this session and its typed request/reply channel.</summary>
public sealed partial class PollEditorSystem : EntitySystem
{
    [Dependency] private IClientAdminManager _admins = default!;
    [Dependency] private IClientNetManager _net = default!;
    [Dependency] private PopupSystem _popups = default!;

    private PollEditorWindow? _window;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeNetworkEvent<PollEditorOpenEvent>(OnOpen);
        SubscribeNetworkEvent<PollEditorResultEvent>(OnResult);
        _admins.AdminStatusUpdated += RefreshAccess;
        _net.Disconnect += OnDisconnect;
    }

    public override void Shutdown()
    {
        _net.Disconnect -= OnDisconnect;
        _admins.AdminStatusUpdated -= RefreshAccess;
        _window?.CloseSession();
        _window = null;
        base.Shutdown();
    }

    private void OnOpen(PollEditorOpenEvent ev)
    {
        if (!_admins.CanCommand("createpoll"))
            return;

        if (_window is { IsOpen: true } existing)
        {
            existing.BindToken(ev.RequestId);
            existing.MoveToFront();
            return;
        }

        var window = new PollEditorWindow();
        _window = window;
        window.BindToken(ev.RequestId);
        window.CreateRequested += Send;
        window.OnClose += () =>
        {
            window.CreateRequested -= Send;
            if (_window == window)
                _window = null;
        };
        window.OpenCentered();
        window.MoveToFront();
    }

    private void Send(PollEditorCreateEvent ev) => RaiseNetworkEvent(ev);

    private void OnResult(PollEditorResultEvent ev)
    {
        if (_window?.AcceptResult(ev) != true)
            return;

        if (ev.ErrorKey == null)
            _popups.PopupCursor(Loc.GetString("os-poll-editor-success", ("id", ev.PollId ?? 0)));
    }

    private void OnDisconnect(object? sender, NetDisconnectedArgs args) => _window?.CloseSession();

    private void RefreshAccess() => _window?.SetAccess(_admins.CanCommand("createpoll"));
}
