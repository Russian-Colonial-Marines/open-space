namespace Content.Arcane.Shared.EnvironmentThemes;

/// <summary>
/// Whether clients must use the shift's theme or may choose their own presentation.
/// </summary>
[Serializable, NetSerializable]
public enum EnvironmentThemePolicy : byte
{
    Force = 0,
    Personal = 1,
}
