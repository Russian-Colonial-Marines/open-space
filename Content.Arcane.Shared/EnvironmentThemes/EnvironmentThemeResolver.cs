namespace Content.Arcane.Shared.EnvironmentThemes;

/// <summary>
/// Resolves a valid theme pair using prototype policy without client or server state.
/// </summary>
public static class EnvironmentThemeResolver
{
    /// <summary>
    /// Unknown environments fall back to the native theme; invalid alternates fall back to the environment's default.
    /// </summary>
    public static (ProtoId<EnvironmentThemePrototype> Environment, ProtoId<AirlockThemePrototype> Airlock)
        ResolveEffectivePair(IPrototypeManager prototypes, string? requestedEnv, string? requestedAirlock)
    {
        EnvironmentThemePrototype? environment = null;
        if (requestedEnv == null || !prototypes.TryIndex(requestedEnv, out environment))
        {
            environment = null;
            foreach (var candidate in prototypes.EnumeratePrototypes<EnvironmentThemePrototype>())
            {
                if (!candidate.IsDefault)
                    continue;

                if (environment != null)
                    throw new InvalidOperationException("Environment themes must have exactly one native default.");
                environment = candidate;
            }

            if (environment == null)
                throw new InvalidOperationException("Environment themes have no native default.");
        }

        var airlock = environment.DefaultAirlockTheme;
        if (environment.AllowsAlternateAirlockThemes
            && requestedAirlock != null
            && prototypes.TryIndex<AirlockThemePrototype>(requestedAirlock, out var alternate)
            && (alternate.SelectableAsAlternate || alternate.ID == airlock.Id))
            airlock = alternate.ID;

        // A broken prototype contract must fail during validation instead of producing an unusable pair.
        prototypes.Index(airlock);
        return (environment.ID, airlock);
    }
}
