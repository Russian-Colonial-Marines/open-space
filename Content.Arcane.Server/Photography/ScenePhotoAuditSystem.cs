using System.Text.Json;
using Content.Arcane.Shared.Photography;
using Content.Server.Administration.Logs;
using Content.Server.Administration.Managers;
using Content.Server.GameTicking;
using Content.Shared.Administration;
using Content.Shared.Administration.Logs;
using Content.Shared.Database;
using Content.Shared.GameTicking;
using Content.Shared.Hands;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Interaction.Events;
using Robust.Shared.Timing;

namespace Content.Arcane.Server.Photography;

/// <summary>
/// One persistent image per shutter; handling rows reference the same image.
/// </summary>
public sealed partial class ScenePhotoAuditSystem : EntitySystem
{
    private static readonly TimeSpan HandlingInterval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan RequestInterval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan BusyReplyInterval = TimeSpan.FromMilliseconds(150);
    private static readonly TimeSpan BusyRetryDelay = TimeSpan.FromMilliseconds(250);
    private const int CacheLimit = 64;
    private const int ParallelReads = 4;
    private const int EncodedLength = ScenePhotoRules.PixelBytes / 3 * 4;

    private readonly Dictionary<Guid, byte[]> _cache = new();
    private readonly Queue<Guid> _ordered = new();
    private readonly Dictionary<NetUserId, TimeSpan> _nextRead = new();
    private readonly Dictionary<NetUserId, TimeSpan> _nextBusyReply = new();
    private readonly HashSet<NetUserId> _pending = new();

    [Dependency] private IAdminLogManager _logs = default!;
    [Dependency] private IAdminManager _admin = default!;
    [Dependency] private IEntitySystemManager _systems = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private SharedHandsSystem _hands = default!;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<ScenePhotoComponent, GotEquippedHandEvent>(OnPickup);
        SubscribeLocalEvent<ScenePhotoComponent, GotUnequippedHandEvent>(OnUnequip);
        SubscribeLocalEvent<ScenePhotoComponent, DroppedEvent>(OnDrop);
        SubscribeLocalEvent<RoundRestartCleanupEvent>(OnRoundRestart);
        SubscribeNetworkEvent<ScenePhotoAuditRequest>(OnRead);
    }

    private void OnRoundRestart(RoundRestartCleanupEvent ev)
    {
        _cache.Clear();
        _ordered.Clear();
        _nextRead.Clear();
        _nextBusyReply.Clear();
    }

    internal void ClearCache()
    {
        _cache.Clear();
        _ordered.Clear();
    }

    public void LogCapture(Entity<ScenePhotoComponent> photo, EntityUid actor, EntityUid camera)
    {
        if (photo.Comp.AuditId != null || photo.Comp.Pixels is not { Length: ScenePhotoRules.PixelBytes } pixels)
            return;

        var handler = new LogStringHandler(105, 3, _logs, out var enabled);
        if (!enabled)
            return;

        var id = Guid.NewGuid();
        photo.Comp.AuditId = id;
        photo.Comp.AuditRound = ServerGameTicker.GetRoundId(_systems);
        Remember(id, pixels);

        handler.AppendFormatted(ToPrettyString(actor), "user");
        handler.AppendLiteral(" photographed a scene with ");
        handler.AppendFormatted(ToPrettyString(camera), "camera");
        handler.AppendLiteral(" and printed ");
        handler.AppendFormatted(ToPrettyString(photo.Owner), "photo");
        handler.AppendLiteral(" " + ScenePhotoAuditReference.Search(id));
        handler.Values[ScenePhotoAuditReference.IdKey] = id.ToString("N");
        handler.Values[ScenePhotoAuditReference.PixelsKey] = Convert.ToBase64String(pixels);
        Commit(ref handler, id, photo.Comp.AuditRound);

        // The printer can put the result directly in a free hand before the image arrives.
        if (_hands.IsHolding(actor, photo.Owner))
            Pickup(photo, actor);
    }

    private void OnPickup(Entity<ScenePhotoComponent> photo, ref GotEquippedHandEvent ev)
        => Pickup(photo, ev.User);

    private void OnUnequip(Entity<ScenePhotoComponent> photo, ref GotUnequippedHandEvent ev)
    {
        // Moving a photo into storage ends the hold without necessarily dropping it.
        if (photo.Comp.LastHolder == ev.User)
            photo.Comp.LastHolder = null;
    }

    private void Pickup(Entity<ScenePhotoComponent> photo, EntityUid actor)
    {
        if (photo.Comp.LastHolder == actor)
            return;

        photo.Comp.LastHolder = actor;
        if (photo.Comp.LastLoggedPickup == actor && photo.Comp.NextPickupLog > _timing.RealTime)
            return;

        photo.Comp.LastLoggedPickup = actor;
        photo.Comp.NextPickupLog = _timing.RealTime + HandlingInterval;
        LogHandling(photo, actor, " picked up ");
    }

    private void OnDrop(Entity<ScenePhotoComponent> photo, ref DroppedEvent ev)
    {
        photo.Comp.LastHolder = null;
        if (photo.Comp.LastLoggedDrop == ev.User && photo.Comp.NextDropLog > _timing.RealTime)
            return;

        photo.Comp.LastLoggedDrop = ev.User;
        photo.Comp.NextDropLog = _timing.RealTime + HandlingInterval;
        LogHandling(photo, ev.User, " dropped ");
    }

    private void LogHandling(Entity<ScenePhotoComponent> photo, EntityUid actor, string action)
    {
        if (photo.Comp.AuditId is not { } id)
            return;

        var handler = new LogStringHandler(60, 2, _logs, out var enabled);
        if (!enabled)
            return;

        handler.AppendFormatted(ToPrettyString(actor), "user");
        handler.AppendLiteral(action);
        handler.AppendFormatted(ToPrettyString(photo.Owner), "photo");
        Commit(ref handler, id, photo.Comp.AuditRound);
    }

    private void Commit(ref LogStringHandler handler, Guid id, int round)
    {
        handler.AppendLiteral($" [photo {round}:{id:N}]");
        _logs.Add(LogType.Action, LogImpact.Low, ref handler);
    }

    private void Remember(Guid id, byte[] image)
    {
        if (!_cache.TryAdd(id, image))
            return;

        _ordered.Enqueue(id);
        if (_ordered.Count > CacheLimit)
            _cache.Remove(_ordered.Dequeue());
    }

    private async void OnRead(ScenePhotoAuditRequest ev, EntitySessionEventArgs args)
    {
        var session = args.SenderSession;
        var user = session.UserId;
        if (!_admin.HasAdminFlag(session, AdminFlags.Logs) || ev.Id == Guid.Empty || ev.Round < 0)
            return;

        var now = _timing.RealTime;
        var nextRead = _nextRead.GetValueOrDefault(user);
        if (nextRead > now || _pending.Contains(user))
        {
            var retryAfter = nextRead > now ? nextRead - now : BusyRetryDelay;
            if (_pending.Contains(user) && retryAfter < BusyRetryDelay)
                retryAfter = BusyRetryDelay;

            if (now >= _nextBusyReply.GetValueOrDefault(user))
            {
                _nextBusyReply[user] = now + BusyReplyInterval;
                RaiseNetworkEvent(new ScenePhotoAuditResponse(ev.Id, ev.Attempt, null, ScenePhotoAuditStatus.RetryLater, retryAfter), session);
            }
            return;
        }

        _nextRead[user] = now + RequestInterval;
        if (_cache.TryGetValue(ev.Id, out var cached))
        {
            RaiseNetworkEvent(new ScenePhotoAuditResponse(ev.Id, ev.Attempt, cached), session);
            return;
        }

        if (_pending.Count >= ParallelReads)
        {
            RaiseNetworkEvent(new ScenePhotoAuditResponse(ev.Id, ev.Attempt, null, ScenePhotoAuditStatus.RetryLater, RequestInterval), session);
            return;
        }

        var filter = new LogFilter
        {
            Round = ev.Round > 0 ? ev.Round : null,
            Types = [LogType.Action],
            Search = ScenePhotoAuditReference.Search(ev.Id),
            Limit = 1,
        };

        byte[]? result = null;
        _pending.Add(user);
        try
        {
            await foreach (var json in _logs.AllJson(filter))
            {
                using (json)
                    result = Decode(json.RootElement, ev.Id);
                break;
            }
        }
        catch (Exception e)
        {
            Log.Error($"Failed to read scene photograph {ev.Id:N}: {e}");
        }
        finally
        {
            _pending.Remove(user);
        }

        if (!_admin.HasAdminFlag(session, AdminFlags.Logs))
            return;

        if (result != null)
            Remember(ev.Id, result);

        RaiseNetworkEvent(
            new ScenePhotoAuditResponse(ev.Id, ev.Attempt, result,
                result != null ? ScenePhotoAuditStatus.Ok : ScenePhotoAuditStatus.Missing),
            session);
    }

    private static byte[]? Decode(JsonElement json, Guid id)
    {
        if (!json.TryGetProperty(ScenePhotoAuditReference.IdKey, out var stored) ||
            stored.ValueKind != JsonValueKind.String || stored.GetString() != id.ToString("N") ||
            !json.TryGetProperty(ScenePhotoAuditReference.PixelsKey, out var property) ||
            property.ValueKind != JsonValueKind.String || property.GetString() is not { Length: EncodedLength } encoded)
            return null;

        var pixels = new byte[ScenePhotoRules.PixelBytes];
        return Convert.TryFromBase64String(encoded, pixels, out var written) && written == pixels.Length ? pixels : null;
    }
}
