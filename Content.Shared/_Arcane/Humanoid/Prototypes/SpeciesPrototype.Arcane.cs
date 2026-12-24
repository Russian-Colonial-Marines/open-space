using Robust.Shared.Serialization;

namespace Content.Shared.Humanoid.Prototypes;

public sealed partial class SpeciesPrototype : ISerializationHooks
{
    /// <summary>
    /// Characters of this species can set a custom species name in the character editor.
    /// </summary>
    [DataField]
    public bool CustomName { get; private set; }

    /// <summary>Appearance-preserving replacements for profile values no longer offered by this species.</summary>
    [DataField("legacySexFallbacks")]
    private Dictionary<Sex, Sex>? _legacySexFallbacks;

    public Sex MapLegacyProfileSex(Sex sex)
    {
        if (Sexes.Contains(sex))
            return sex;
        if (_legacySexFallbacks != null && _legacySexFallbacks.TryGetValue(sex, out var mapped) && Sexes.Contains(mapped))
            return mapped;
        return sex;
    }

    /* // Open-Space-Edit-Start
    void ISerializationHooks.AfterDeserialization()
    {
        // DefaultSoundsBySex is indexed by (int) Sex. Futanari sounds like the female voice unless a species lists one.
        if (DefaultSoundsBySex.Length == (int) Sex.Futanari)
            DefaultSoundsBySex = [.. DefaultSoundsBySex, DefaultSoundsBySex[(int) Sex.Female]];
    }
    */ // Open-Space-Edit-End
}