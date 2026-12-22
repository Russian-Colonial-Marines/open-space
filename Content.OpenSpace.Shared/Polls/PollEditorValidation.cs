using System.Linq;

namespace Content.OpenSpace.Shared.Polls;

public static class PollEditorValidation
{
    // Match the existing Poll and PollOption database models.
    public const int MaxTitleLength = 200;
    public const int MaxDescriptionLength = 2000;
    public const int MaxOptionLength = 500;
    public const int MinOptions = 2;
    // The booth has no upper bound. Bound a single editor creation/broadcast.
    public const int MaxOptions = 16;

    /// <summary>
    /// Returns null for a valid draft. The server supplies its own UTC clock.
    /// </summary>
    public static string? Validate(string? title, string? description, string[]? options,
        DateTime? endsAtUtc, DateTime nowUtc)
    {
        if (!ValidSingleLine(title, MaxTitleLength))
            return "os-poll-editor-error-title";
        if (description == null || description.Length > MaxDescriptionLength ||
            description.Any(c => char.IsControl(c) && c is not ('\r' or '\n' or '\t')))
            return "os-poll-editor-error-description";
        if (options is not { Length: >= MinOptions and <= MaxOptions })
            return "os-poll-editor-error-options-count";

        var unique = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var option in options)
        {
            if (!ValidSingleLine(option, MaxOptionLength))
                return "os-poll-editor-error-option";

            // Normalize Unicode whitespace for comparison; preserve authored spacing for display.
            if (!unique.Add(string.Join(" ", option.Split((char[]?) null, StringSplitOptions.RemoveEmptyEntries))))
                return "os-poll-editor-error-duplicate";
        }

        if (endsAtUtc is { } end && (end.Kind != DateTimeKind.Utc || end <= nowUtc))
            return "os-poll-editor-error-expiry";

        return null;
    }

    private static bool ValidSingleLine(string? value, int limit)
    {
        return !string.IsNullOrWhiteSpace(value) && value.Length <= limit &&
            !value.Any(c => char.IsControl(c) || c is '\u2028' or '\u2029');
    }
}
