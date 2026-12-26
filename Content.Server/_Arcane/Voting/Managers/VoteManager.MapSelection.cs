using System.Linq;
using Content.Shared.Maps;

namespace Content.Server.Voting.Managers;

public sealed partial class VoteManager
{
    private readonly Dictionary<string, long> _mapVoteCarryover = new(StringComparer.Ordinal);
    private int? _lastAppliedMapVoteRound;

    private static GameMapPrototype[] GetMapVoteCandidates(
        IEnumerable<GameMapPrototype> eligible,
        IReadOnlyCollection<string> recentMaps)
    {
        var maps = eligible.ToArray();
        if (recentMaps.Count == 0)
            return maps;

        var available = maps.Where(map => !recentMaps.Contains(map.ID)).ToArray();
        if (available.Length != 0)
            return available;

        // Only relax the exclusions when they would otherwise leave no ballot.
        var newest = recentMaps.Last();
        available = maps.Where(map => map.ID != newest).ToArray();
        return available.Length != 0 ? available : maps;
    }

    private static (GameMapPrototype Map, long Total)[] GetMapVoteScores(
        IReadOnlyList<GameMapPrototype> maps,
        IReadOnlyList<long> carryover,
        IReadOnlyList<int> freshVotes)
    {
        var scores = new (GameMapPrototype Map, long Total)[maps.Count];
        for (var i = 0; i < scores.Length; i++)
            scores[i] = (maps[i], carryover[i] + freshVotes[i]);

        return scores;
    }

    private void SaveMapVoteCarryover(
        IEnumerable<(GameMapPrototype Map, long Total)> scores,
        string winner,
        int roundId)
    {
        // Carry over losing votes for the duration of this server process (RMC-14 #5067).
        foreach (var (map, total) in scores)
        {
            if (map.ID == winner || total == 0)
                _mapVoteCarryover.Remove(map.ID);
            else
                _mapVoteCarryover[map.ID] = total;
        }

        _lastAppliedMapVoteRound = roundId;
    }
}
