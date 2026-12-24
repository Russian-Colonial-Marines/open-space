using System.Net;
using System.Threading;
using System.Threading.Tasks;
using Content.Shared.Database;
using Robust.Shared.Network;

namespace Content.Server.Database;

public partial interface IServerDbManager
{
    /// <summary>
    /// Returns the player's current non-expired Discord linking code from the database, atomically creating or rotating one (and inserting a missing Player row when connection metadata is supplied) if absent or expired.
    /// </summary>
    Task<Guid> GetOrCreateLinkingCodeAsync(
        NetUserId userId,
        string? createPlayerName = null,
        IPAddress? createPlayerAddress = null,
        ImmutableTypedHwid? createPlayerHwid = null,
        TimeSpan? maxAge = null,
        CancellationToken cancel = default);
}

public sealed partial class ServerDbManager
{
    public Task<Guid> GetOrCreateLinkingCodeAsync(
        NetUserId userId,
        string? createPlayerName = null,
        IPAddress? createPlayerAddress = null,
        ImmutableTypedHwid? createPlayerHwid = null,
        TimeSpan? maxAge = null,
        CancellationToken cancel = default)
    {
        DbReadOpsMetric.Inc();
        return RunDbCommand(() => _db.GetOrCreateLinkingCodeAsync(
            userId,
            createPlayerName,
            createPlayerAddress,
            createPlayerHwid,
            maxAge,
            cancel));
    }
}
