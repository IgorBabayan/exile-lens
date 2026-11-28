using System.Net;
using ExileLens.Application.Settings;
using ExileLens.Core.Trade;
using Microsoft.Extensions.Logging;

namespace ExileLens.Application.Market;

/// <summary>The pathofexile.com account check behind "Sign in with pathofexile.com".</summary>
public interface ITradeSessionClient
{
    /// <summary>
    /// Account name ("Name#1234") of the pathofexile.com login behind <paramref name="sessionId"/>; null when the site
    /// does not treat it as a signed-in session. Throws for network errors and rate limits.
    /// </summary>
    Task<string?> GetAccountNameAsync(string sessionId, CancellationToken cancellationToken);
}

/// <summary>A signed-in pathofexile.com session: its POESESSID and the account it belongs to.</summary>
public sealed record TradeSignIn(string SessionId, string AccountName);

public enum TradeSessionCheck
{
    /// <summary>No POESESSID is stored.</summary>
    Missing,

    /// <summary>The site accepts the stored POESESSID; the account name is up to date.</summary>
    SignedIn,

    /// <summary>The site does not accept the stored POESESSID: the user has to sign in again.</summary>
    Rejected,

    /// <summary>The site could not be reached; nothing was changed.</summary>
    Unavailable,
}

/// <summary>
/// Stores, checks and replaces the POESESSID used for "Travel to Hideout". The value comes from the in-app sign-in
/// window (<see cref="BeginSignIn"/>) or is pasted by hand; it is sent to www.pathofexile.com and nowhere else.
/// </summary>
public sealed class TradeSessionService(
    ITradeSessionClient client,
    ISettingsService settings,
    TimeProvider time,
    ILogger<TradeSessionService> logger)
{
    public string? SessionId => settings.Current.Trade.SessionId;

    /// <summary>Account of the stored session; null until it has been checked with the site.</summary>
    public string? AccountName => settings.Current.Trade.AccountName;

    public bool HasSession => SessionId is not null;

    /// <summary>Starts a sign-in: the window reports each page it lands on with its cookies.</summary>
    public TradeSignInAttempt BeginSignIn() => new(client, time, logger);

    /// <summary>Saves the session found by a sign-in, replacing any earlier one.</summary>
    public void Apply(TradeSignIn signIn)
    {
        ArgumentNullException.ThrowIfNull(signIn);
        if (TradeAccounts.NormalizeSessionId(signIn.SessionId) is not { } id)
        {
            return;
        }

        settings.Update(s =>
        {
            s.Trade.SessionId = id;
            s.Trade.AccountName = signIn.AccountName;
        });
    }

    /// <summary>
    /// Stores a pasted POESESSID ("POESESSID=…" accepted); anything that is not a valid id clears it. The account name
    /// is forgotten until <see cref="VerifyAsync"/> confirms the new value. Returns the stored value.
    /// </summary>
    public string? SetManual(string? value)
    {
        var id = TradeAccounts.NormalizeSessionId(value);
        if (id == SessionId)
        {
            return id;
        }

        settings.Update(s =>
        {
            s.Trade.SessionId = id;
            s.Trade.AccountName = null;
        });
        return id;
    }

    /// <summary>Forgets the stored session (the site login itself is not touched).</summary>
    public void SignOut() => settings.Update(s =>
    {
        s.Trade.SessionId = null;
        s.Trade.AccountName = null;
    });

    /// <summary>
    /// Checks the stored POESESSID with the site and records its account name. A session replaced while the check was
    /// running is left alone. Never throws for network errors.
    /// </summary>
    public async Task<TradeSessionCheck> VerifyAsync(CancellationToken cancellationToken)
    {
        if (SessionId is not { } id)
        {
            return TradeSessionCheck.Missing;
        }

        string? account;
        try
        {
            account = await client.GetAccountNameAsync(id, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (IsTransient(ex, cancellationToken))
        {
            logger.LogWarning(ex, "Could not check the pathofexile.com session");
            return TradeSessionCheck.Unavailable;
        }

        if (SessionId != id)
        {
            return TradeSessionCheck.Unavailable;
        }

        if (account != AccountName)
        {
            settings.Update(s => s.Trade.AccountName = account);
        }

        return account is null ? TradeSessionCheck.Rejected : TradeSessionCheck.SignedIn;
    }

    internal static bool IsTransient(Exception ex, CancellationToken cancellationToken) =>
        ex is HttpRequestException or TimeoutException or TradeRateLimitedException or MarketUnavailableException
        || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested);
}

/// <summary>
/// One run of the sign-in window. The site sets POESESSID for visitors too, so a cookie only counts once the site
/// confirms it belongs to a signed-in account. Each session id is checked at most once per page, so the redirects of a
/// sign-in cost a single request to the site.
/// </summary>
public sealed class TradeSignInAttempt
{
    private readonly ITradeSessionClient _client;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly HashSet<string> _checked = new(StringComparer.Ordinal);

    internal TradeSignInAttempt(ITradeSessionClient client, TimeProvider time, ILogger logger)
    {
        _client = client;
        _time = time;
        _logger = logger;
    }

    /// <summary>
    /// Called after each page load of the sign-in window with the browser's cookies. Returns the signed-in session as
    /// soon as one is found, otherwise null (still on a sign-in page, not signed in yet, or the site unreachable).
    /// </summary>
    public async Task<TradeSignIn?> TryCompleteAsync(Uri? page, IEnumerable<Cookie> cookies, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(cookies);
        if (!TradeAccounts.IsPageAfterSignIn(page))
        {
            return null;
        }

        foreach (var id in TradeAccounts.SessionIds(cookies, _time.GetUtcNow()))
        {
            // Keyed by page: the site may keep the visitor's id after sign-in, so a new page re-checks the same id.
            var key = id + "|" + page.AbsolutePath;
            if (!_checked.Add(key))
            {
                continue;
            }

            try
            {
                if (await _client.GetAccountNameAsync(id, cancellationToken).ConfigureAwait(false) is { } account)
                {
                    return new TradeSignIn(id, account);
                }
            }
            catch (Exception ex) when (TradeSessionService.IsTransient(ex, cancellationToken))
            {
                _checked.Remove(key); // a later page load may retry
                _logger.LogWarning(ex, "Could not check the pathofexile.com session during sign-in");
            }
        }

        return null;
    }
}
