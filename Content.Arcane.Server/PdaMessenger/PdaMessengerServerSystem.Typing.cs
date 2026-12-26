using Content.Arcane.Shared.PdaMessenger;
using Content.Shared.DeviceNetwork.Components;

namespace Content.Arcane.Server.PdaMessenger;

public sealed partial class PdaMessengerServerSystem
{
    // The relay runs on simulation ticks; clients also have a real-time expiry if paused or disconnected.
    private static readonly TimeSpan TypingDuration = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan TypingInterval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan TypingPoll = TimeSpan.FromMilliseconds(250);
    private const int MaxTypingSources = 256;

    private readonly Dictionary<EntityUid, TypingLease> _typing = new();
    private readonly List<EntityUid> _expiredTyping = new();
    private readonly HashSet<TypingViewer> _nextTypingViewers = new();
    private TimeSpan _nextTypingPoll;

    private readonly record struct TypingViewer(EntityUid Loader, EntityUid Actor, string User);

    private sealed class TypingLease
    {
        public EntityUid Relay;
        public EntityUid Actor;
        public PdaMessengerTypingSource Source;
        public TimeSpan Expires;
        public TimeSpan NextPulse;
        public bool Refresh;
        public bool ResumePending;
        public readonly HashSet<TypingViewer> Viewers = new();
    }

    private void OnTypingRelay(ref PdaMessengerTypingRelayEvent ev)
    {
        var now = _timing.CurTime;
        _typing.TryGetValue(ev.Program, out var lease);
        if (ev.Source is not { } source)
        {
            if (lease != null && lease.Actor == ev.Actor)
            {
                lease.Expires = now;
                lease.ResumePending = false;
                PublishTyping(lease, null, null);
            }
            return;
        }

        if (lease != null && now < lease.NextPulse)
        {
            if (now >= lease.Expires && lease.Actor == ev.Actor && lease.Source == source)
                lease.ResumePending = true;
            return;
        }

        if ((lease == null && _typing.Count >= MaxTypingSources) ||
            FindTypingRelay(source) is not { } relay ||
            !TryComp<PdaMessengerServerComponent>(relay, out var server) ||
            !server.Directory.TryGetValue(source.User, out var author) || author.Loader != source.Loader || !author.Listed ||
            !TryTypingMembers(server, source, out _))
            return;

        if (lease == null)
        {
            lease = new TypingLease();
            _typing.Add(ev.Program, lease);
        }
        else if (lease.Source != source || lease.Actor != ev.Actor || lease.Relay != relay)
        {
            PublishTyping(lease, null, null);
        }

        lease.Source = source;
        lease.Actor = ev.Actor;
        lease.Relay = relay;
        RenewTypingLease(lease, now);
    }

    private static void RenewTypingLease(TypingLease lease, TimeSpan now)
    {
        lease.Expires = now + TypingDuration;
        lease.NextPulse = now + TypingInterval;
        lease.Refresh = true;
        lease.ResumePending = false;
    }

    private EntityUid? FindTypingRelay(PdaMessengerTypingSource source)
    {
        if (_station.GetOwningStation(source.Loader) is not { } station)
            return null;

        var servers = EntityQueryEnumerator<PdaMessengerServerComponent, DeviceNetworkComponent>();
        while (servers.MoveNext(out var uid, out var component, out var device))
        {
            if (device.Address == source.Address && _station.GetOwningStation(uid) == station &&
                TryPreparePacketHandling((uid, component)))
                return uid;
        }

        return null;
    }

    private static bool TryTypingMembers(PdaMessengerServerComponent server, PdaMessengerTypingSource source,
        out PdaMessengerConversation? thread)
    {
        thread = null;
        if (!source.Conversation.StartsWith(PdaMessengerConversation.GroupPrefix, StringComparison.Ordinal))
        {
            // Direct chats may be newly opened, before either party has sent a message.
            return source.Peer != source.User &&
                   PdaMessengerConversation.GetId(source.User, source.Peer) == source.Conversation &&
                   server.Directory.TryGetValue(source.Peer, out var peer) &&
                   (peer.Listed || server.Conversations.ContainsKey(source.Conversation));
        }

        return source.Peer == source.Conversation && server.Conversations.TryGetValue(source.Conversation, out thread)
               && thread.IsGroup && thread.Participants.Exists(member => member.UserId == source.User);
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);
        if (_typing.Count == 0 || _timing.CurTime < _nextTypingPoll)
            return;

        var now = _timing.CurTime;
        _nextTypingPoll = now + TypingPoll;
        _expiredTyping.Clear();
        foreach (var (program, lease) in _typing)
        {
            var source = lease.Source;
            if (!_cartridges.CanTypeFrom(source.Loader, source.User, source.Conversation, source.Address, program, lease.Actor) ||
                !TryComp<PdaMessengerServerComponent>(lease.Relay, out var server) || !TryPreparePacketHandling((lease.Relay, server)) ||
                _station.GetOwningStation(lease.Relay) != _station.GetOwningStation(source.Loader) ||
                !server.Directory.TryGetValue(source.User, out var author) || author.Loader != source.Loader || !author.Listed ||
                !TryTypingMembers(server, source, out var thread))
            {
                PublishTyping(lease, null, null);
                lease.Expires = now;
                lease.ResumePending = false;
                if (now >= lease.NextPulse)
                    _expiredTyping.Add(program);
                continue;
            }

            if (now >= lease.Expires)
            {
                if (!lease.ResumePending || now < lease.NextPulse)
                {
                    PublishTyping(lease, null, null);
                    if (now >= lease.NextPulse)
                        _expiredTyping.Add(program);
                    continue;
                }

                RenewTypingLease(lease, now);
            }

            PublishTyping(lease, server, thread);
        }

        foreach (var program in _expiredTyping)
            _typing.Remove(program);
        _expiredTyping.Clear();
    }

    private void PublishTyping(TypingLease lease, PdaMessengerServerComponent? server, PdaMessengerConversation? thread)
    {
        var source = lease.Source;
        var next = _nextTypingViewers;
        next.Clear();
        if (server != null)
        {
            if (thread == null)
                AddViewer(source.Peer, direct: true);
            else
                foreach (var member in thread.Participants)
                    AddViewer(member.UserId, direct: false);
        }

        var name = server?.Directory[source.User].Contact.Name;
        foreach (var viewer in next)
        {
            if (lease.Refresh || !lease.Viewers.Contains(viewer))
                _cartridges.DeliverTyping(viewer.Loader, viewer.Actor,
                    new PdaMessengerTypingUiMessage(viewer.User, source.Conversation, source.User, name));
        }

        foreach (var viewer in lease.Viewers)
        {
            if (!next.Contains(viewer) &&
                _cartridges.GetTypingViewer(viewer.Loader, viewer.User, source.Conversation, source.Address) == viewer.Actor)
            {
                _cartridges.DeliverTyping(viewer.Loader, viewer.Actor,
                    new PdaMessengerTypingUiMessage(viewer.User, source.Conversation, source.User, null));
            }
        }

        lease.Viewers.Clear();
        lease.Viewers.UnionWith(next);
        lease.Refresh = false;
        next.Clear();

        void AddViewer(string user, bool direct)
        {
            if (user == source.User || server == null || !server.Directory.TryGetValue(user, out var viewer) ||
                _cartridges.Blocks(viewer.Loader, user, source.User) ||
                direct && _cartridges.Blocks(source.Loader, source.User, user) ||
                _station.GetOwningStation(viewer.Loader) != _station.GetOwningStation(source.Loader) ||
                _cartridges.GetTypingViewer(viewer.Loader, user, source.Conversation, source.Address) is not { } actor)
                return;

            next.Add(new TypingViewer(viewer.Loader, actor, user));
        }
    }
}
