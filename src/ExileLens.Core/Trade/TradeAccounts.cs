namespace ExileLens.Core.Trade;

/// <summary>Account links and session handling for the official Path of Exile site (shared by both games).</summary>
public static class TradeAccounts
{
    public const string ProfileBaseUrl = "https://www.pathofexile.com/account/view-profile/";

    /// <summary>Length of a POESESSID value: 32 hexadecimal characters.</summary>
    private const int SessionIdLength = 32;

    private const string SessionCookiePrefix = "POESESSID=";

    /// <summary>
    /// Profile page of a trade seller: "Name#1234" becomes ".../view-profile/Name-1234", the site's URL form of the
    /// account discriminator. Null for a missing or blank name.
    /// </summary>
    public static string? ProfileUrl(string? accountName)
    {
        if (string.IsNullOrWhiteSpace(accountName))
        {
            return null;
        }

        return ProfileBaseUrl + Uri.EscapeDataString(accountName.Trim().Replace('#', '-'));
    }

    /// <summary>
    /// Lower-case POESESSID from what the user pasted (the bare value or "POESESSID=value"); null when it is not a
    /// valid session id. Only these 32 hex characters are ever put in a request header.
    /// </summary>
    public static string? NormalizeSessionId(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var span = value.AsSpan().Trim();
        if (span.StartsWith(SessionCookiePrefix, StringComparison.OrdinalIgnoreCase))
        {
            span = span[SessionCookiePrefix.Length..].Trim();
        }

        span = span.TrimEnd(';');
        if (span.Length != SessionIdLength)
        {
            return null;
        }

        foreach (var c in span)
        {
            if (!char.IsAsciiHexDigit(c))
            {
                return null;
            }
        }

        return span.ToString().ToLowerInvariant();
    }
}
