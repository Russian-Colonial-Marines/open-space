using Content.Shared.CartridgeLoader;

namespace Content.Arcane.Shared.CrewPoll;

/// <summary>
/// Requests a single choice on a specific ballot.
/// </summary>
[Serializable, NetSerializable]
public sealed class CrewPollVoteMessage(Guid pollId, int option) : CartridgeMessageEvent
{
    public readonly Guid PollId = pollId;
    public readonly int Option = option;
}
