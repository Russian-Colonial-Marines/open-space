using System.Threading.Tasks;
using Robust.Shared.Network;

namespace Content.Server.Polls;

/// <summary>
/// Server-only boundary for publishing a persistent community poll.
/// </summary>
public interface IGlobalPollPublisher
{
    /// <summary>
    /// Calls <paramref name="onCommitted"/> with the stored ID before read-back or player notifications.
    /// A subsequent failure does not undo that publication.
    /// </summary>
    Task PublishAsync(string title, string description, List<string> options, DateTime? endsAtUtc,
        bool allowMultiple, NetUserId creator, Action<int> onCommitted);
}
