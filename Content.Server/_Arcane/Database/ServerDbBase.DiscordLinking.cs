using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using Content.Shared.Database;
using Microsoft.EntityFrameworkCore;
using Robust.Shared.Network;

namespace Content.Server.Database;

public abstract partial class ServerDbBase
{
    public static readonly TimeSpan DefaultLinkingCodeLifetime = TimeSpan.FromMinutes(15);

    public async Task<Guid> GetOrCreateLinkingCodeAsync(
        NetUserId userId,
        string? createPlayerName = null,
        IPAddress? createPlayerAddress = null,
        ImmutableTypedHwid? createPlayerHwid = null,
        TimeSpan? maxAge = null,
        CancellationToken cancel = default)
    {
        await using var db = await GetDb(cancel);
        var context = db.DbContext;
        var playerId = userId.UserId;
        var now = DateTime.UtcNow;
        var lifetime = maxAge ?? DefaultLinkingCodeLifetime;

        var existing = await context.RMCLinkingCodes
            .AsNoTracking()
            .Where(l => l.PlayerId == playerId)
            .Select(l => new { l.Code, l.CreationTime })
            .FirstOrDefaultAsync(cancel);

        if (existing != null)
        {
            if (existing.CreationTime >= now - lifetime)
                return existing.Code;

            // Rotate expired code with compare-and-swap on CreationTime so concurrent servers converge on one code.
            var rotatedCode = Guid.NewGuid();
            var updated = await context.RMCLinkingCodes
                .Where(l => l.PlayerId == playerId && l.CreationTime == existing.CreationTime)
                .ExecuteUpdateAsync(
                    setters => setters
                        .SetProperty(l => l.Code, rotatedCode)
                        .SetProperty(l => l.CreationTime, now),
                    cancel);

            if (updated > 0)
                return rotatedCode;

            var winningAfterRotate = await context.RMCLinkingCodes
                .AsNoTracking()
                .Where(l => l.PlayerId == playerId)
                .Select(l => (Guid?) l.Code)
                .FirstOrDefaultAsync(cancel);

            if (winningAfterRotate != null)
                return winningAfterRotate.Value;
        }

        if (createPlayerName != null &&
            createPlayerAddress != null &&
            !await context.Player.AsNoTracking().AnyAsync(p => p.UserId == playerId, cancel))
        {
            context.Player.Add(new Player
            {
                UserId = playerId,
                FirstSeenTime = now,
                LastSeenTime = now,
                LastSeenUserName = createPlayerName,
                LastSeenAddress = createPlayerAddress,
                LastSeenHWId = createPlayerHwid,
            });

            try
            {
                await context.SaveChangesAsync(cancel);
            }
            catch (DbUpdateException)
            {
                context.ChangeTracker.Clear();
                if (!await context.Player.AsNoTracking().AnyAsync(p => p.UserId == playerId, cancel))
                    throw;
            }
        }

        var newCode = Guid.NewGuid();
        context.RMCLinkingCodes.Add(new RMCLinkingCodes
        {
            PlayerId = playerId,
            Code = newCode,
            CreationTime = now,
        });

        try
        {
            await context.SaveChangesAsync(cancel);
            return newCode;
        }
        catch (DbUpdateException)
        {
            context.ChangeTracker.Clear();
            var winningCode = await context.RMCLinkingCodes
                .AsNoTracking()
                .Where(l => l.PlayerId == playerId)
                .Select(l => (Guid?) l.Code)
                .FirstOrDefaultAsync(cancel);

            if (winningCode != null)
                return winningCode.Value;

            throw;
        }
    }
}
