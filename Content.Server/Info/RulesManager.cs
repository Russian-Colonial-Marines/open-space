using System.Net;
using Content.Server.Administration.Logs;
using Content.Server.Database;
using Content.Shared.CCVar;
using Content.Shared.Database;
using Content.Shared.Info;
using Robust.Server.Player;
using Robust.Shared.Configuration;
using Robust.Shared.Network;

namespace Content.Server.Info;

public sealed partial class RulesManager
{
    [Dependency] private IServerDbManager _dbManager = default!;
    [Dependency] private INetManager _netManager = default!;
    [Dependency] private IConfigurationManager _cfg = default!;
    [Dependency] private IAdminLogManager _adminLog = default!;
    [Dependency] private IPlayerManager _player = default!;
    // Arcane-Start
    [Dependency] private ILogManager _logManager = default!;
    private readonly HashSet<NetUserId> _acceptedThisSession = new();
    private ISawmill _sawmill = default!;
    // Arcane-End

    private static DateTime LastValidReadTime => DateTime.UtcNow - TimeSpan.FromDays(60);

    public void Initialize()
    {
        // Arcane-Start
        _sawmill = _logManager.GetSawmill("rules");
        _netManager.Disconnect += OnDisconnected;
        // Arcane-End
        _netManager.Connected += OnConnected;
        _netManager.RegisterNetMessage<SendRulesInformationMessage>();
        _netManager.RegisterNetMessage<RulesAcceptedMessage>(OnRulesAccepted);
    }

    // Arcane-Start
    private void OnDisconnected(object? sender, NetDisconnectedArgs e)
    {
        _acceptedThisSession.Remove(e.Channel.UserId);
    }
    // Arcane-End

    private async void OnConnected(object? sender, NetChannelArgs e)
    {
        // Arcane-Start: guard async void against DB errors
        try
        {
        // Arcane-End
        var isLocalhost = IPAddress.IsLoopback(e.Channel.RemoteEndPoint.Address) &&
                            _cfg.GetCVar(CCVars.RulesExemptLocal);

        var lastRead = await _dbManager.GetLastReadRules(e.Channel.UserId);
        var hasCooldown = lastRead > LastValidReadTime;

        var showRulesMessage = new SendRulesInformationMessage
        {
            PopupTime = _cfg.GetCVar(CCVars.RulesWaitTime),
            CoreRules = _cfg.GetCVar(CCVars.RulesFile),
            ShouldShowRules = !isLocalhost && !hasCooldown,
        };
        if (e.Channel.IsConnected) // Arcane
            _netManager.ServerSendMessage(showRulesMessage, e.Channel);
        // Arcane-Start
        }
        catch (Exception ex)
        {
            _sawmill.Error($"Error loading rules status for {e.Channel.UserId}: {ex}");
        }
        // Arcane-End
    }

    private async void OnRulesAccepted(RulesAcceptedMessage message)
    {
        // Arcane-Edit-Start: Deduplicate per connection and guard async void against DB errors
        var userId = message.MsgChannel.UserId;
        if (!_acceptedThisSession.Add(userId))
            return;

        try
        {
            var date = DateTime.UtcNow;
            await _dbManager.SetLastReadRules(userId, date);
            if (message.FuckRules && _player.TryGetSessionById(userId, out var session))
                _adminLog.Add(LogType.Connection, LogImpact.Extreme, $"Player {session} used the fuckrules command.");
        }
        catch (Exception ex)
        {
            _acceptedThisSession.Remove(userId);
            _sawmill.Error($"Error saving rules acceptance for {userId}: {ex}");
        }
        // Arcane-Edit-End
    }
}
