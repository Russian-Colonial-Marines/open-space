using System.Linq;
using Content.Arcane.Shared.EnvironmentThemes;
using Content.Shared.SprayPainter.Prototypes;

namespace Content.Arcane.Client.EnvironmentThemes;

public sealed partial class EnvironmentThemeSystem
{
    private EntProtoId? GetVisualPrototype(EntityUid uid)
    {
        // Painting changes the requested skin even when several skins share the same native atlas.
        if (TryComp<AppearanceComponent>(uid, out var appearance)
            && _appearance.TryGetData<string>(uid, PaintableVisuals.Prototype, out var painted, appearance)
            && _prototypes.HasIndex<EntityPrototype>(painted))
            return new EntProtoId(painted);

        if (MetaData(uid).EntityPrototype is { } prototype)
            return new EntProtoId(prototype.ID);
        return null;
    }

    private EnvironmentThemeRule? GetEnvironmentRule(ResPath? path, EntProtoId? prototype = null)
    {
        return path is { } source && _envRulesBySource[EnvironmentTheme].TryGetValue(source, out var rules)
            ? SelectRule(rules, prototype, static rule => rule.Prototypes)
            : null;
    }

    private AirlockThemeRule? GetAirlockRule(ResPath? path, EntProtoId? prototype = null)
    {
        return path is { } source && _airlockRulesBySource[AirlockTheme].TryGetValue(source, out var rules)
            ? SelectRule(rules, prototype, static rule => rule.Prototypes)
            : null;
    }

    private T? SelectRule<T>(List<T> rules, EntProtoId? prototype, Func<T, HashSet<EntProtoId>> filter) where T : class
    {
        if (prototype is { } id && rules.Any(rule => filter(rule).Count > 0))
        {
            if (!_prototypeLineages.TryGetValue(id, out var lineage))
            {
                lineage = _prototypes.EnumerateAllParents<EntityPrototype>(id.Id, includeSelf: true)
                    .Select(parent => new EntProtoId(parent.id)).ToList();
                _prototypeLineages.Add(id, lineage);
            }
            foreach (var ancestor in lineage)
            {
                foreach (var rule in rules)
                {
                    if (filter(rule).Contains(ancestor))
                        return rule;
                }
            }
        }
        return rules.FirstOrDefault(rule => filter(rule).Count == 0);
    }
}
