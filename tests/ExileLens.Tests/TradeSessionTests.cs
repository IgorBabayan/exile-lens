using System.Net;
using System.Text;
using System.Text.Json;
using ExileLens.Application.Market;
using ExileLens.Application.Settings;
using ExileLens.Core.Trade;
using ExileLens.Infrastructure.Http;
using ExileLens.Infrastructure.Trade;
using Microsoft.Extensions.Logging.Abstractions;

namespace ExileLens.Tests;

/// <summary>"Sign in with pathofexile.com": finding, checking, storing and replacing the POESESSID.</summary>
[TestClass]
public sealed class TradeSessionTests
{
    private const string Visitor = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    private const string SignedIn = "0123456789abcdef0123456789abcdef";
    private static readonly DateTimeOffset Now = new(2026, 11, 28, 12, 0, 0, TimeSpan.Zero);

    // ---------- Core: pages and cookies ----------

    [TestMethod]
    [DataRow("https://www.pathofexile.com/my-account", true)]
    [DataRow("https://www.pathofexile.com/", true)]
    [DataRow("https://pathofexile.com/account/view-profile/Name-1", true)]
    [DataRow("https://www.pathofexile.com/login", false)]
    [DataRow("https://www.pathofexile.com/login/steam?openid=1", false)]
    [DataRow("https://www.pathofexile.com/LOGIN", false)]
    [DataRow("http://www.pathofexile.com/my-account", false)]
    [DataRow("https://steamcommunity.com/openid/login", false)]
    [DataRow("https://notpathofexile.com/my-account", false)]
    [DataRow("https://www.pathofexile.com.evil.example/my-account", false)]
    [DataRow("about:blank", false)]
    [DataRow(null, false)]
    public void OnlySitePagesOutsideTheSignInAreChecked(string? url, bool expected) =>
        Assert.AreEqual(expected, TradeAccounts.IsPageAfterSignIn(url is null ? null : new Uri(url)));

    [TestMethod]
    [DataRow("www.pathofexile.com", true)]
    [DataRow(".pathofexile.com", true)]
    [DataRow("pathofexile.com", true)]
    [DataRow("PathOfExile.com", true)]
    [DataRow("evilpathofexile.com", false)]
    [DataRow("web.poecdn.com", false)]
    [DataRow("pathofexile.com.example", false)]
    public void SiteCookiesAreRecognizedByDomain(string domain, bool expected) =>
        Assert.AreEqual(expected, TradeAccounts.IsSiteCookie(new Cookie("POESESSID", SignedIn, "/", domain)));

    [TestMethod]
    public void SessionIdsKeepValidUnexpiredSiteCookiesOnly()
    {
        Cookie[] cookies =
        [
            new("POESESSID", SignedIn.ToUpperInvariant(), "/", ".pathofexile.com"),
            new("POESESSID", SignedIn, "/", "www.pathofexile.com"), // duplicate after normalization
            new("POESESSID", Visitor, "/", "evil.example"),
            new("POESESSID", "not-a-session", "/", "www.pathofexile.com"),
            new("other", Visitor, "/", "www.pathofexile.com"),
            new("POESESSID", "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb", "/", "www.pathofexile.com") { Expires = Now.UtcDateTime.AddMinutes(-1) },
            new("POESESSID", "cccccccccccccccccccccccccccccccc", "/", "www.pathofexile.com") { Expires = Now.UtcDateTime.AddDays(30) },
        ];

        CollectionAssert.AreEqual(new[] { SignedIn, "cccccccccccccccccccccccccccccccc" }, TradeAccounts.SessionIds(cookies, Now).ToArray());
        Assert.AreEqual(0, TradeAccounts.SessionIds([], Now).Count);
    }

    // ---------- Infrastructure: account check ----------

    [TestMethod]
    public async Task AccountCheckSendsOnlyTheSessionCookieToTheSite()
    {
        using var handler = new AccountHandler(HttpStatusCode.OK, """{"accountName":"Exile#1234"}""");
        var client = CreateClient(handler, out var http);
        using (http)
        {
            Assert.AreEqual("Exile#1234", await client.GetAccountNameAsync("POESESSID=" + SignedIn.ToUpperInvariant(), CancellationToken.None));
            Assert.AreEqual(HttpMethod.Get, handler.Method);
            Assert.AreEqual(OfficialTradeClient.AccountNameUrl, handler.Uri?.AbsoluteUri);
            Assert.AreEqual("POESESSID=" + SignedIn, handler.Cookie, "the id is normalized before it reaches the header");
        }
    }

    [TestMethod]
    [DataRow(HttpStatusCode.Unauthorized, """{"error":{"code":8,"message":"Unauthorized"}}""")]
    [DataRow(HttpStatusCode.Forbidden, """{"error":{"code":6,"message":"Forbidden"}}""")]
    [DataRow(HttpStatusCode.OK, "<!DOCTYPE html><html><body>Login</body></html>")]
    [DataRow(HttpStatusCode.OK, """{"accountName":""}""")]
    [DataRow(HttpStatusCode.OK, """{"error":{"code":8}}""")]
    public async Task SignedOutSessionsHaveNoAccount(HttpStatusCode status, string body)
    {
        using var handler = new AccountHandler(status, body);
        var client = CreateClient(handler, out var http);
        using (http)
        {
            Assert.IsNull(await client.GetAccountNameAsync(SignedIn, CancellationToken.None));
        }
    }

    [TestMethod]
    public async Task RedirectToTheSignInPageMeansSignedOut()
    {
        using var handler = new AccountHandler(HttpStatusCode.OK, """{"accountName":"Exile#1234"}""")
        {
            FinalUri = new Uri("https://www.pathofexile.com/login"),
        };
        var client = CreateClient(handler, out var http);
        using (http)
        {
            Assert.IsNull(await client.GetAccountNameAsync(SignedIn, CancellationToken.None));
        }
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("short")]
    [DataRow("0123456789abcdef0123456789abcdef\r\nX-Evil: 1")]
    public async Task MalformedSessionIdIsNeverSent(string sessionId)
    {
        using var handler = new AccountHandler(HttpStatusCode.OK, """{"accountName":"Exile#1234"}""");
        var client = CreateClient(handler, out var http);
        using (http)
        {
            Assert.IsNull(await client.GetAccountNameAsync(sessionId, CancellationToken.None));
            Assert.AreEqual(0, handler.Requests);
        }
    }

    [TestMethod]
    public async Task AccountCheckRateLimitIsReported()
    {
        using var handler = new AccountHandler(HttpStatusCode.TooManyRequests, "{}");
        var client = CreateClient(handler, out var http);
        using (http)
        {
            await Assert.ThrowsExactlyAsync<TradeRateLimitedException>(() => client.GetAccountNameAsync(SignedIn, CancellationToken.None));
        }
    }

    [TestMethod]
    [DataRow("""{"accountName":" Exile#1234 "}""", "Exile#1234")]
    [DataRow("""{"accountName":null}""", null)]
    [DataRow("""{"accountName":5}""", null)]
    [DataRow("""[]""", null)]
    public void AccountNameIsParsedDefensively(string json, string? expected)
    {
        using var doc = JsonDocument.Parse(json);
        Assert.AreEqual(expected, OfficialTradeClient.ParseAccountName(doc.RootElement));
    }

    // ---------- Application: sign-in attempt ----------

    [TestMethod]
    public async Task SignInCompletesOnceTheSiteConfirmsTheSession()
    {
        var client = new FakeSessionClient { [SignedIn] = "Exile#1234" };
        var (service, _, paths) = await CreateServiceAsync(client);
        using (paths)
        {
            var signIn = service.BeginSignIn();
            var login = new Uri("https://www.pathofexile.com/login");
            var account = new Uri("https://www.pathofexile.com/my-account");

            Assert.IsNull(await signIn.TryCompleteAsync(login, [Site(Visitor)], CancellationToken.None));
            Assert.AreEqual(0, client.Calls.Count, "sign-in pages are never checked");

            Assert.IsNull(await signIn.TryCompleteAsync(account, [Site(Visitor)], CancellationToken.None));
            Assert.IsNull(await signIn.TryCompleteAsync(account, [Site(Visitor)], CancellationToken.None));
            Assert.AreEqual(1, client.Calls.Count, "the same id on the same page is checked once");

            var result = await signIn.TryCompleteAsync(account, [Site(Visitor), Site(SignedIn)], CancellationToken.None);
            Assert.AreEqual(new TradeSignIn(SignedIn, "Exile#1234"), result);
        }
    }

    [TestMethod]
    public async Task VisitorIdThatBecomesSignedInIsCheckedAgainOnTheNextPage()
    {
        var client = new FakeSessionClient();
        var (service, _, paths) = await CreateServiceAsync(client);
        using (paths)
        {
            var signIn = service.BeginSignIn();
            Assert.IsNull(await signIn.TryCompleteAsync(new Uri("https://www.pathofexile.com/"), [Site(Visitor)], CancellationToken.None));

            client[Visitor] = "Exile#1234"; // the site kept the id and signed it in
            var result = await signIn.TryCompleteAsync(new Uri("https://www.pathofexile.com/my-account"), [Site(Visitor)], CancellationToken.None);
            Assert.AreEqual(new TradeSignIn(Visitor, "Exile#1234"), result);
        }
    }

    [TestMethod]
    public async Task TransientFailureDuringSignInIsRetried()
    {
        var client = new FakeSessionClient { [SignedIn] = "Exile#1234" };
        client.Failure = new HttpRequestException("offline");
        var (service, _, paths) = await CreateServiceAsync(client);
        using (paths)
        {
            var signIn = service.BeginSignIn();
            var account = new Uri("https://www.pathofexile.com/my-account");
            Assert.IsNull(await signIn.TryCompleteAsync(account, [Site(SignedIn)], CancellationToken.None));

            client.Failure = null;
            Assert.IsNotNull(await signIn.TryCompleteAsync(account, [Site(SignedIn)], CancellationToken.None));
            Assert.AreEqual(2, client.Calls.Count);
        }
    }

    // ---------- Application: stored session ----------

    [TestMethod]
    public async Task SignInReplacesAndSignOutForgetsTheSession()
    {
        var (service, settings, paths) = await CreateServiceAsync(new FakeSessionClient());
        using (paths)
        {
            service.SetManual(Visitor);
            service.Apply(new TradeSignIn(SignedIn.ToUpperInvariant(), "Exile#1234"));
            Assert.AreEqual(SignedIn, settings.Current.Trade.SessionId);
            Assert.AreEqual("Exile#1234", service.AccountName);
            Assert.IsTrue(service.HasSession);

            service.SignOut();
            Assert.IsNull(settings.Current.Trade.SessionId);
            Assert.IsNull(settings.Current.Trade.AccountName);
            Assert.IsFalse(service.HasSession);
        }
    }

    [TestMethod]
    public async Task ManualSessionIsNormalizedAndForgetsTheOldAccount()
    {
        var (service, settings, paths) = await CreateServiceAsync(new FakeSessionClient());
        using (paths)
        {
            service.Apply(new TradeSignIn(Visitor, "Old#1"));
            Assert.AreEqual(SignedIn, service.SetManual(" POESESSID=" + SignedIn + "; "));
            Assert.IsNull(service.AccountName, "a new id belongs to an unknown account until it is checked");

            settings.Update(s => s.Trade.AccountName = "Exile#1234");
            service.SetManual(SignedIn);
            Assert.AreEqual("Exile#1234", service.AccountName, "re-entering the same id keeps its account");

            Assert.IsNull(service.SetManual("garbage"));
            Assert.IsNull(service.SessionId);
        }
    }

    [TestMethod]
    public async Task VerifyRecordsTheAccountOrReportsARejectedSession()
    {
        var client = new FakeSessionClient { [SignedIn] = "Exile#1234" };
        var (service, _, paths) = await CreateServiceAsync(client);
        using (paths)
        {
            Assert.AreEqual(TradeSessionCheck.Missing, await service.VerifyAsync(CancellationToken.None));
            Assert.AreEqual(0, client.Calls.Count);

            service.SetManual(SignedIn);
            Assert.AreEqual(TradeSessionCheck.SignedIn, await service.VerifyAsync(CancellationToken.None));
            Assert.AreEqual("Exile#1234", service.AccountName);

            client.Failure = new TimeoutException();
            Assert.AreEqual(TradeSessionCheck.Unavailable, await service.VerifyAsync(CancellationToken.None));
            Assert.AreEqual("Exile#1234", service.AccountName, "an unreachable site changes nothing");

            client.Failure = null;
            client.Remove(SignedIn); // the session expired on the site
            Assert.AreEqual(TradeSessionCheck.Rejected, await service.VerifyAsync(CancellationToken.None));
            Assert.IsNull(service.AccountName);
            Assert.AreEqual(SignedIn, service.SessionId, "kept until the user signs in again or signs out");
        }
    }

    [TestMethod]
    public async Task SessionReplacedDuringVerifyIsLeftAlone()
    {
        var client = new FakeSessionClient { [SignedIn] = "Exile#1234" };
        var (service, _, paths) = await CreateServiceAsync(client);
        using (paths)
        {
            service.SetManual(SignedIn);
            client.OnCall = () => service.Apply(new TradeSignIn(Visitor, "Other#2"));
            Assert.AreEqual(TradeSessionCheck.Unavailable, await service.VerifyAsync(CancellationToken.None));
            Assert.AreEqual(Visitor, service.SessionId);
            Assert.AreEqual("Other#2", service.AccountName);
        }
    }

    // ---------- Helpers ----------

    private static Cookie Site(string value) => new("POESESSID", value, "/", ".pathofexile.com");

    private static OfficialTradeClient CreateClient(HttpMessageHandler handler, out HttpClient http)
    {
        http = new HttpClient(handler, disposeHandler: false);
        return new OfficialTradeClient(http, new RateLimiter(TimeProvider.System), NullLogger<OfficialTradeClient>.Instance);
    }

    private static async Task<(TradeSessionService Service, SettingsService Settings, TempPaths Paths)> CreateServiceAsync(FakeSessionClient client)
    {
        var paths = new TempPaths();
        var settings = new SettingsService(paths, NullLogger<SettingsService>.Instance);
        await settings.LoadAsync();
        var service = new TradeSessionService(client, settings, new ManualTimeProvider(Now), NullLogger<TradeSessionService>.Instance);
        return (service, settings, paths);
    }

    private sealed class FakeSessionClient : Dictionary<string, string>, ITradeSessionClient
    {
        public List<string> Calls { get; } = [];

        public Exception? Failure { get; set; }

        public Action? OnCall { get; set; }

        public Task<string?> GetAccountNameAsync(string sessionId, CancellationToken cancellationToken)
        {
            Calls.Add(sessionId);
            OnCall?.Invoke();
            return Failure is { } failure
                ? Task.FromException<string?>(failure)
                : Task.FromResult<string?>(TryGetValue(sessionId, out var account) ? account : null);
        }
    }

    private sealed class AccountHandler(HttpStatusCode status, string body) : HttpMessageHandler
    {
        public int Requests { get; private set; }
        public HttpMethod? Method { get; private set; }
        public Uri? Uri { get; private set; }
        public string? Cookie { get; private set; }

        /// <summary>Where the request ended up (simulates a followed redirect); the request URI when null.</summary>
        public Uri? FinalUri { get; init; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            Method = request.Method;
            Uri = request.RequestUri;
            Cookie = request.Headers.TryGetValues("Cookie", out var c) ? string.Join("; ", c) : null;
            return Task.FromResult(new HttpResponseMessage(status)
            {
                Content = new StringContent(body, Encoding.UTF8, body.StartsWith('<') ? "text/html" : "application/json"),
                // A sent request can no longer be changed: a followed redirect is reported with a new message.
                RequestMessage = FinalUri is null ? request : new HttpRequestMessage(request.Method, FinalUri),
            });
        }
    }
}
