namespace Content.Arcane.Shared.EnvironmentThemes;

/// <summary>
/// Presentation policy and selected theme pair for a round generation.
/// </summary>
[Serializable, NetSerializable]
public sealed class EnvironmentThemeStateEvent(
    ProtoId<EnvironmentThemePrototype> environmentTheme,
    ProtoId<AirlockThemePrototype> airlockTheme,
    EnvironmentThemePolicy policy,
    int roundGeneration) : EntityEventArgs
{
    public readonly ProtoId<EnvironmentThemePrototype> EnvironmentTheme = environmentTheme;
    public readonly ProtoId<AirlockThemePrototype> AirlockTheme = airlockTheme;
    public readonly EnvironmentThemePolicy Policy = policy;
    public readonly int RoundGeneration = roundGeneration;
}
