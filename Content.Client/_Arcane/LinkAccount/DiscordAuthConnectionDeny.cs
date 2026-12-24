using Robust.Shared.Network;

namespace Content.Client._Arcane.LinkAccount;

public readonly record struct DiscordAuthConnectionDenyInfo(
    bool LinkRequired,
    bool PlayerRoleRequired,
    string? Code,
    string? InviteLink)
{
    public bool Visible => LinkRequired || PlayerRoleRequired || !string.IsNullOrEmpty(Code);
}

public static class DiscordAuthConnectionDeny
{
    private const string DiscordLinkRequiredKey = "discord_link_required";
    private const string DiscordPlayerRoleRequiredKey = "discord_player_role_required";
    private const string DiscordLinkCodeKey = "discord_link_code";
    private const string DiscordInviteLinkKey = "discord_invite_link";

    public static DiscordAuthConnectionDenyInfo FromReason(INetStructuredReason? reason, string? fallbackReason = null)
    {
        var linkRequired = reason?.Message.BoolOf(DiscordLinkRequiredKey, false) == true;
        var playerRoleRequired = reason?.Message.BoolOf(DiscordPlayerRoleRequiredKey, false) == true;
        var structuredAuthDeny = linkRequired || playerRoleRequired;

        var code = structuredAuthDeny ? reason?.Message.StringOf(DiscordLinkCodeKey) : null;
        var inviteLink = structuredAuthDeny ? NormalizeHttpUri(reason?.Message.StringOf(DiscordInviteLinkKey)) : null;

        fallbackReason ??= reason?.Reason;
        var fallbackIsDiscordLink = structuredAuthDeny || IsDiscordLinkFallbackReason(fallbackReason);

        if (fallbackIsDiscordLink)
        {
            if (string.IsNullOrEmpty(code))
                code = ExtractCode(fallbackReason);

            if (string.IsNullOrEmpty(inviteLink))
                inviteLink = ExtractInviteLink(fallbackReason);
        }

        return new DiscordAuthConnectionDenyInfo(
            linkRequired,
            playerRoleRequired,
            code,
            inviteLink);
    }

    /// <summary>
    /// Validates an absolute HTTP/HTTPS URI using sandbox-safe string checks (without <see cref="System.UriKind"/>)
    /// so <c>IUriOpener.OpenUri</c> will not throw on relative or malformed values.
    /// </summary>
    public static string? NormalizeHttpUri(string? rawUri)
    {
        if (string.IsNullOrWhiteSpace(rawUri))
            return null;

        var trimmed = rawUri.Trim();
        int schemeLength;
        if (trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            schemeLength = 8;
        else if (trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
            schemeLength = 7;
        else
            return null;

        if (trimmed.Length <= schemeLength)
            return null;

        var authorityEnd = trimmed.IndexOfAny(['/', '?', '#'], schemeLength);
        var authority = authorityEnd < 0
            ? trimmed[schemeLength..]
            : trimmed[schemeLength..authorityEnd];

        if (!IsValidHostAndOptionalPort(authority))
            return null;

        if (authorityEnd >= 0 && !IsValidUriTail(trimmed.AsSpan(authorityEnd)))
            return null;

        return trimmed;
    }

    private static bool IsValidHostAndOptionalPort(string authority)
    {
        if (authority.Length == 0 || authority.Contains('@'))
            return false;

        var host = authority;
        var colonIndex = authority.IndexOf(':');
        if (colonIndex >= 0)
        {
            // Only host:port (no unbracketed IPv6 or extra colons).
            if (authority.IndexOf(':', colonIndex + 1) >= 0)
                return false;

            var portSpan = authority.AsSpan(colonIndex + 1);
            if (portSpan.Length == 0 || !int.TryParse(portSpan, out var port) || port < 1 || port > 65535)
                return false;

            host = authority[..colonIndex];
        }

        if (host.Length == 0 || host[0] == '.' || host[^1] == '.' || host[0] == '-' || host[^1] == '-')
            return false;

        var prevDot = false;
        foreach (var ch in host)
        {
            if (ch == '.')
            {
                if (prevDot)
                    return false;
                prevDot = true;
                continue;
            }

            prevDot = false;
            var isHostChar = (ch >= 'a' && ch <= 'z')
                             || (ch >= 'A' && ch <= 'Z')
                             || (ch >= '0' && ch <= '9')
                             || ch == '-';
            if (!isHostChar)
                return false;
        }

        return true;
    }

    private static bool IsValidUriTail(ReadOnlySpan<char> tail)
    {
        for (var i = 0; i < tail.Length; i++)
        {
            var ch = tail[i];
            if (ch == '%')
            {
                if (i + 2 >= tail.Length || !IsHexDigit(tail[i + 1]) || !IsHexDigit(tail[i + 2]))
                    return false;
                i += 2;
                continue;
            }

            if (!IsAllowedUriChar(ch))
                return false;
        }

        return true;
    }

    private static bool IsHexDigit(char ch)
    {
        return (ch >= '0' && ch <= '9')
               || (ch >= 'a' && ch <= 'f')
               || (ch >= 'A' && ch <= 'F');
    }

    private static bool IsAllowedUriChar(char ch)
    {
        if ((ch >= 'a' && ch <= 'z') || (ch >= 'A' && ch <= 'Z') || (ch >= '0' && ch <= '9'))
            return true;

        return ch is '-' or '.' or '_' or '~' or ':' or '/' or '?' or '#' or '@'
            or '!' or '$' or '&' or '\'' or '(' or ')' or '*' or '+' or ',' or ';' or '=';
    }

    private static bool IsDiscordLinkFallbackReason(string? reason)
    {
        if (string.IsNullOrWhiteSpace(reason))
            return false;

        return reason.Contains("/link", StringComparison.OrdinalIgnoreCase)
               || reason.Contains("Link code:", StringComparison.OrdinalIgnoreCase)
               || reason.Contains("Код привязки:", StringComparison.OrdinalIgnoreCase)
               || reason.Contains("Link your Discord", StringComparison.OrdinalIgnoreCase)
               || reason.Contains("Привяжите Discord", StringComparison.OrdinalIgnoreCase);
    }

    private static string? ExtractCode(string? reason)
    {
        if (string.IsNullOrEmpty(reason))
            return null;

        var parts = reason.Split(
            [' ', '\r', '\n', '\t', ':', ';', ',', '.', '(', ')', '[', ']', '{', '}', '"', '\''],
            StringSplitOptions.RemoveEmptyEntries);

        foreach (var part in parts)
        {
            if (Guid.TryParse(part, out var code))
                return code.ToString();
        }

        return null;
    }

    private static string? ExtractInviteLink(string? reason)
    {
        if (string.IsNullOrEmpty(reason))
            return null;

        var parts = reason.Split(
            [' ', '\r', '\n', '\t', '<', '>', '"', '\''],
            StringSplitOptions.RemoveEmptyEntries);

        foreach (var part in parts)
        {
            var link = part.TrimEnd('.', ',', ';', ')', ']');
            if (link.StartsWith("https://discord.gg/", StringComparison.OrdinalIgnoreCase)
                || link.StartsWith("http://discord.gg/", StringComparison.OrdinalIgnoreCase)
                || link.StartsWith("https://discord.com/invite/", StringComparison.OrdinalIgnoreCase)
                || link.StartsWith("http://discord.com/invite/", StringComparison.OrdinalIgnoreCase))
            {
                if (NormalizeHttpUri(link) is { } normalized)
                    return normalized;
            }
        }

        return null;
    }
}
