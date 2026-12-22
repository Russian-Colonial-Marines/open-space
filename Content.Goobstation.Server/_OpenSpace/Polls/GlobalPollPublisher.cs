using System.Threading.Tasks;
using Content.Server.Polls;

namespace Content.Goobstation.Server.Polls;

/// <summary>
/// Adapts the poll owner's existing creation path without exposing its cache or network model.
/// </summary>
internal sealed partial class GlobalPollPublisher : IGlobalPollPublisher
{
    [Dependency] private PollManager _polls = default!;

    public Task PublishAsync(string title, string description, List<string> options, DateTime? endsAtUtc,
        bool allowMultiple, NetUserId creator, Action<int> onCommitted)
        => _polls.CreatePoll(title, description, options, endsAtUtc, allowMultiple, creator, onCommitted);
}
