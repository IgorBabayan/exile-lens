using System.Diagnostics.CodeAnalysis;
using System.Net;

namespace ExileLens.Core.Trade;

/// <summary>Account links and session handling for the official Path of Exile site (shared by both games).</summary>
public static class TradeAccounts
{
    public const string ProfileBaseUrl = "https://www.pathofexile.com/account/view-profile/";

    /// <summary>Sign-in page opened by "Sign in with pathofexile.com" (both games share the account and its session).</summary>
    public const string LoginUrl = "https://www.pathofexile.com/login";

    public const string SessionCookieName = "POESESSID";

    /// <summary>Length of a POESESSID value: 32 hexadecimal characters.</summary>
    private const int SessionIdLength = 32;

    private const string SessionCookiePrefix = SessionCookieName + "=";

    private const string SiteDomain = "pathofexile.com";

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

    /// <summary>
    /// True for an https page of pathofexile.com outside its sign-in pages (/login, /login/steam...): where the site
    /// lands after a successful sign-in, so the session cookie is worth checking there. Never true for other hosts
    /// (Steam, Google...) visited during the sign-in.
    /// </summary>
    public static bool IsPageAfterSignIn([NotNullWhen(true)] Uri? page) =>
        page is { IsAbsoluteUri: true }
        && page.Scheme == Uri.UriSchemeHttps
        && IsSiteHost(page.Host)
        && !page.AbsolutePath.StartsWith("/login", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Normalized POESESSID values among the cookies of a browser session: pathofexile.com cookies only, expired ones
    /// skipped, duplicates removed. Usually zero or one value; the site sets the cookie before sign-in too, so a value
    /// found here still has to be checked with the site.
    /// </summary>
    public static IReadOnlyList<string> SessionIds(IEnumerable<Cookie> cookies, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(cookies);
        List<string>? found = null;
        foreach (var cookie in cookies)
        {
            if (!IsSiteCookie(cookie)
                || !cookie.Name.Equals(SessionCookieName, StringComparison.OrdinalIgnoreCase)
                || (cookie.Expires != DateTime.MinValue && cookie.Expires.ToUniversalTime() <= now.UtcDateTime)
                || NormalizeSessionId(cookie.Value) is not { } id)
            {
                continue;
            }

            found ??= new List<string>(1);
            if (!found.Contains(id))
            {
                found.Add(id);
            }
        }

        return found ?? (IReadOnlyList<string>)[];
    }

    /// <summary>True for a cookie of pathofexile.com or one of its subdomains (".pathofexile.com" included).</summary>
    public static bool IsSiteCookie([NotNullWhen(true)] Cookie? cookie) =>
        cookie is not null && IsSiteHost(cookie.Domain.AsSpan().TrimStart('.'));

    private static bool IsSiteHost(ReadOnlySpan<char> host) =>
        host.Equals(SiteDomain, StringComparison.OrdinalIgnoreCase)
        || (host.Length > SiteDomain.Length + 1
            && host.EndsWith(SiteDomain, StringComparison.OrdinalIgnoreCase)
            && host[^(SiteDomain.Length + 1)] == '.');
}
