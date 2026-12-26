// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.Goobstation.Shared.Administration;
using Content.Server.Administration;
using Content.Server.Administration.Logs;
using Content.Server.Chat.Managers;
using Content.Shared.Database;
// Arcane-Start
using Robust.Server.Player;
using Robust.Shared.Enums;
using Robust.Shared.Player;
// Arcane-End

namespace Content.Goobstation.Server.Administration.Systems;

public sealed partial class AdminInfoSystem : EntitySystem
{
    [Dependency] private IAdminLogManager _adminLog = default!;
    [Dependency] private IChatManager _chat = default!;
    [Dependency] private IPlayerLocator _locator = default!;
    // Arcane-Start
    [Dependency] private IPlayerManager _player = default!;
    private readonly HashSet<NetUserId> _checkedUsers = new();
    // Arcane-End

    public override void Initialize()
    {
        base.Initialize();

        SubscribeNetworkEvent<AdminInfoEvent>(OnAdminInfo);
        _player.PlayerStatusChanged += OnPlayerStatusChanged; // Arcane
    }

    // Arcane-Start
    public override void Shutdown()
    {
        base.Shutdown();
        _player.PlayerStatusChanged -= OnPlayerStatusChanged;
        _checkedUsers.Clear();
    }

    private void OnPlayerStatusChanged(object? sender, SessionStatusEventArgs args)
    {
        if (args.NewStatus == SessionStatus.Disconnected)
            _checkedUsers.Remove(args.Session.UserId);
    }
    // Arcane-End

    private async void OnAdminInfo(AdminInfoEvent ev, EntitySessionEventArgs args)
    {
        // Arcane-Edit-Start: Allow once per session and guard async void against lookup failures
        var senderId = args.SenderSession.UserId;
        if (!_checkedUsers.Add(senderId))
            return;

        var name = args.SenderSession.Name;
        if (ev.user == senderId)
            return;

        try
        {
            // Try to get original account for this session
            var main = await _locator.LookupIdAsync(ev.user);

            // We don't have a player like that, ignore.
            if (main == null || name == main.Username)
                return;

            _adminLog.Add(LogType.AdminMessage, LogImpact.High, $"{name} is attempting to connect with a userid from {main.Username}");
            _chat.SendAdminAlert($"{name} is attempting to connect with a userid from {main.Username}");
        }
        catch (Exception ex)
        {
            Log.Error($"Error handling AdminInfoEvent for {name}: {ex}");
        }
        // Arcane-Edit-End
    }
}
