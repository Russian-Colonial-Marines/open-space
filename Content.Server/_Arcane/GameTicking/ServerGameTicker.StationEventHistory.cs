using Content.Shared.GameTicking.Components;
using Robust.Shared.Prototypes;

namespace Content.Server.GameTicking;

public sealed partial class ServerGameTicker
{
    /// <summary>
    /// Returns pending and started occurrences of the prototype in the current round.
    /// </summary>
    internal IEnumerable<GameRule> GetStationEventHistory(EntProtoId prototype)
    {
        foreach (var rule in AllRoundGameRules)
        {
            if (rule.StartedPrototype == prototype ||
                rule.LifeStage == GameRuleLifeStage.Added &&
                TryComp(rule.Uid, out MetaDataComponent? meta) && meta.EntityPrototype?.ID == prototype.Id)
                yield return rule;
        }
    }
}
