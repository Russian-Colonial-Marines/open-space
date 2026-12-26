using Content.Shared.Chat;
using Robust.Shared.Serialization;

namespace Content.Arcane.Shared.PdaMessenger;

/// <summary>
/// A registered messenger user: the messenger ID assigned to their ID card, plus current card name and job title.
/// </summary>
[DataRecord, Serializable, NetSerializable]
public partial record struct PdaMessengerContact(string UserId, string Name, LocId? JobTitle, string? CustomJobTitle = null,
    PdaMessengerPresence Presence = PdaMessengerPresence.Active,
    ArrivalPortraitSnapshot? Portrait = null)
{
    /// <summary>
    /// Resolves the job key unless the ID card supplied literal custom text.
    /// </summary>
    public string FormatJobTitle() => CustomJobTitle ?? (JobTitle is { } title ? Loc.GetString(title) : string.Empty);
}

/// <summary>
/// A delivered chat entry stamped with round duration. <c>GroupMembersAdded</c> is a localized-by-client
/// system entry parameter (plain crew names), never an editable or replyable player message.
/// </summary>
[DataRecord, Serializable, NetSerializable]
public partial record struct PdaMessengerMessage(int Id, string SenderId, string Text, TimeSpan SentAt,
    Guid? ImageId = null, int? ReplyToId = null, bool Edited = false, bool IsRead = false,
    Dictionary<string, byte>? Reactions = null, string? GroupMembersAdded = null);

/// <summary>
/// Compact sidebar summary for one conversation without sending its full message history.
/// </summary>
[DataRecord, Serializable, NetSerializable]
public partial record struct PdaMessengerConversationSummary(
    string ConversationId,
    PdaMessengerContact Peer,
    string LastMessagePreview,
    TimeSpan LastMessageAt,
    int LastMessageId,
    int UnreadCount,
    bool Online,
    bool IsGroup = false,
    int ParticipantCount = 0,
    bool LastOutgoing = false,
    bool LastRead = false,
    bool LastHasImage = false,
    PdaMessengerGroupIcon? GroupIcon = null,
    bool CanEditGroupIcon = false,
    bool LastMessageBlocked = false,
    string? GroupCreatorId = null);

/// <summary>
/// Direct or group conversation history cached on both the server and participating PDAs.
/// </summary>
[DataDefinition, Serializable, NetSerializable]
public sealed partial class PdaMessengerConversation
{
    /// <summary>
    /// Canonical conversation identifier returned by <see cref="GetId"/>.
    /// </summary>
    [DataField]
    public string Id = string.Empty;

    /// <summary>
    /// Cached participant contact metadata from the latest exchange.
    /// </summary>
    [DataField]
    public List<PdaMessengerContact> Participants = new();

    /// <summary>
    /// Chronologically ordered messages stored for this conversation.
    /// </summary>
    [DataField]
    public List<PdaMessengerMessage> Messages = new();

    /// <summary>
    /// Station whose revision this card has synchronized; group caches always belong to this station.
    /// </summary>
    public NetEntity? SyncStation;

    /// <summary>
    /// Applies a station delta or full snapshot without discarding other stations' direct messages.
    /// </summary>
    public void MergeStationHistory(PdaMessengerConversation snapshot, NetEntity station, int cap, bool authoritative = false)
    {
        if (authoritative || SyncStation != station || Revision != snapshot.Revision)
        {
            if (snapshot.IsGroup)
                Messages.Clear();
            else
            {
                // IDs are round-global. Legacy rows without provenance are only adopted when this station sends their IDs.
                var supplied = new HashSet<int>();
                foreach (var post in snapshot.Messages)
                    supplied.Add(post.Id);

                Messages.RemoveAll(post => post.SourceStation == station || supplied.Contains(post.Id));
            }
        }

        Participants.Clear();
        Participants.AddRange(snapshot.Participants);
        IsGroup = snapshot.IsGroup;
        CreatorId = snapshot.CreatorId;
        Title = snapshot.Title;
        PinnedMessageId = snapshot.PinnedMessageId;
        GroupIcon = snapshot.GroupIcon;
        Revision = snapshot.Revision;
        SyncStation = station;

        if (snapshot.IsGroup)
        {
            MergeMessages(snapshot.Messages, cap);
            return;
        }

        var messages = new List<PdaMessengerMessage>(snapshot.Messages.Count);
        foreach (var post in snapshot.Messages)
            messages.Add(post with { SourceStation = station });

        MergeMessages(messages, cap);
    }

    /// <summary>
    /// Appends a single message if it is not already stored and enforces <paramref name="cap"/>.
    /// </summary>
    public bool AddMessage(PdaMessengerMessage message, int cap)
    {
        if (cap <= 0)
        {
            Messages.Clear();
            PinnedMessageId = null;
            return false;
        }

        if (Messages.Count == 0 || message.Id > Messages[^1].Id)
        {
            Messages.Add(message);
            TrimTo(cap);
            return true;
        }

        // Reject duplicates or out-of-order replays using binary search on sorted IDs.
        if (ContainsId(message.Id))
            return false;

        Messages.Add(message);
        Messages.Sort(static (a, b) => a.Id.CompareTo(b.Id));
        TrimTo(cap);
        return true;
    }

    /// <summary>
    /// Merges a batch of incoming messages without duplicating existing entries and enforces <paramref name="cap"/>.
    /// </summary>
    public void MergeMessages(IReadOnlyList<PdaMessengerMessage> incoming, int cap)
    {
        if (incoming.Count == 0)
            return;

        if (cap <= 0)
        {
            Messages.Clear();
            PinnedMessageId = null;
            return;
        }

        var lastId = Messages.Count > 0 ? Messages[^1].Id : -1;
        var fastPath = true;
        var prevId = lastId;
        for (var i = 0; i < incoming.Count; i++)
        {
            var id = incoming[i].Id;
            if (id <= prevId)
            {
                fastPath = false;
                break;
            }

            prevId = id;
        }

        if (fastPath)
        {
            for (var i = 0; i < incoming.Count; i++)
                Messages.Add(incoming[i]);
            TrimTo(cap);
            return;
        }

        var known = new HashSet<int>(Messages.Count);
        for (var i = 0; i < Messages.Count; i++)
            known.Add(Messages[i].Id);

        var added = false;
        for (var i = 0; i < incoming.Count; i++)
        {
            var msg = incoming[i];
            if (known.Add(msg.Id))
            {
                Messages.Add(msg);
                added = true;
            }
        }

        if (added)
            Messages.Sort(static (a, b) => a.Id.CompareTo(b.Id));

        TrimTo(cap);
    }

    /// <summary>
    /// Drops the oldest messages when count exceeds <paramref name="cap"/>.
    /// </summary>
    public void TrimTo(int cap)
    {
        if (cap <= 0)
        {
            Messages.Clear();
            PinnedMessageId = null;
            return;
        }

        if (Messages.Count > cap)
        {
            Messages.RemoveRange(0, Messages.Count - cap);
            if (PinnedMessageId is { } id && !ContainsId(id))
                PinnedMessageId = null;
        }
    }

    /// <summary>
    /// Builds the deterministic conversation identifier shared by both participants.
    /// </summary>
    public static string GetId(string userA, string userB)
    {
        return string.CompareOrdinal(userA, userB) < 0 ? $"{userA}:{userB}" : $"{userB}:{userA}";
    }

    public bool ContainsId(int id)
    {
        var lo = 0;
        var hi = Messages.Count - 1;
        while (lo <= hi)
        {
            var mid = lo + ((hi - lo) >> 1);
            var cur = Messages[mid].Id;
            if (cur == id)
                return true;
            if (cur < id)
                lo = mid + 1;
            else
                hi = mid - 1;
        }

        return false;
    }
}
