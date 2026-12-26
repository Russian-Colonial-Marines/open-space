// Arcane-Start
using Content.Server.GameTicking.Events;
using Content.Shared.CCVar;
using System.Linq;
using System.Threading;
using Robust.Shared.Enums;

namespace Content.Server.GameTicking;

public sealed partial class ServerGameTicker
{
    private int _admittedPlayerCount;
    private int _reportedPlayerCount;
    private int _reportedNonAdminPlayerCount;
    private int _lastBroadcastPlayerCount;
    public int AdmittedPlayerCount => Volatile.Read(ref _admittedPlayerCount);
    public int ReportedPlayerCount => Volatile.Read(ref _reportedPlayerCount);
    public int ReportedNonAdminPlayerCount => Volatile.Read(ref _reportedNonAdminPlayerCount);

    private int PublicPlayerCount => Cfg.GetCVar(CCVars.AdminsCountInReportedPlayerCount)
        ? ReportedPlayerCount
        : ReportedNonAdminPlayerCount;

    public int GetAdmittedPlayerCount()
    {
        var count = new GetAdmittedPlayerCountEvent(_playerManager.PlayerCount);
        RaiseLocalEvent(ref count);
        var nonAdminCount = count.ReportedNonAdminCount ?? Math.Max(0,
            count.ReportedCount - _adminManager.ActiveAdmins.Count(s => s.Status == SessionStatus.InGame));
        Volatile.Write(ref _admittedPlayerCount, count.Count);
        Volatile.Write(ref _reportedPlayerCount, count.ReportedCount);
        Volatile.Write(ref _reportedNonAdminPlayerCount, nonAdminCount);
        return count.Count;
    }
}
// Arcane-End
