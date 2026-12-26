using Content.Shared.Forensics.Components;

namespace Content.Shared._Arcane.Forensics;

/// <summary>
/// Requests a server-side trace for the hand involved in a contact.
/// </summary>
[ByRefEvent]
public record struct HandFingerprintContactEvent(EntityUid Target, ForensicsComponent Evidence);

public static class HandFingerprint
{
    public const int CodeLength = 32;

    /// <summary>
    /// Derives a stable game trace, not a cryptographic credential.
    /// </summary>
    public static string OrganicCode(string identity, string hand)
    {
        var seed = ContinueHash(14695981039346656037UL, hand);
        seed = ContinueHash(seed, ":");
        var first = ContinueHash(seed, identity);
        var second = ContinueHash(seed ^ 0x9E3779B97F4A7C15UL, identity);
        return $"{Mix(first):X16}{Mix(second):X16}";
    }

    private static ulong ContinueHash(ulong value, string text)
    {
        foreach (var character in text)
            value = unchecked((value ^ character) * 1099511628211UL);

        return value;
    }

    private static ulong Mix(ulong value)
    {
        unchecked
        {
            value ^= value >> 30;
            value *= 0xBF58476D1CE4E5B9UL;
            value ^= value >> 27;
            value *= 0x94D049BB133111EBUL;
            return value ^ (value >> 31);
        }
    }

    public static string Mask(string code, int visible) =>
        code[..visible] + new string('?', code.Length - visible);

    public static bool IsValid(string value)
    {
        if (value.Length != CodeLength)
            return false;

        var visible = 0;
        foreach (var character in value)
        {
            if (character == '?')
                continue;

            if (!Uri.IsHexDigit(character))
                return false;

            visible++;
        }

        return visible > 0;
    }

    public static bool Matches(string pattern, string code)
    {
        if (pattern.Length != code.Length)
            return false;

        for (var index = 0; index < code.Length; index++)
        {
            if (pattern[index] != '?' &&
                char.ToUpperInvariant(pattern[index]) != char.ToUpperInvariant(code[index]))
                return false;
        }

        return true;
    }
}
