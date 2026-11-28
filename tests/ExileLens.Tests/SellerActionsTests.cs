using System.Net;
using System.Text;
using System.Text.Json;
using ExileLens.Application.Market;
using ExileLens.Core.Trade;
using ExileLens.Infrastructure.Http;
using ExileLens.Infrastructure.Trade;
using Microsoft.Extensions.Logging.Abstractions;

namespace ExileLens.Tests;

/// <summary>Seller profile links and the trade site's "Travel to Hideout" for Instant Buyout listings.</summary>
[TestClass]
public sealed class SellerActionsTests
{
    private const string SessionId = "0123456789abcdef0123456789abcdef";

    [TestMethod]
    [DataRow("Seller#1234", "https://www.pathofexile.com/account/view-profile/Seller-1234")]
    [DataRow("  Plain  ", "https://www.pathofexile.com/account/view-profile/Plain")]
    [DataRow("Name With Space#1", "https://www.pathofexile.com/account/view-profile/Name%20With%20Space-1")]
    [DataRow("a/b?c#9", "https://www.pathofexile.com/account/view-profile/a%2Fb%3Fc-9")]
    public void SellerProfileUrlUsesTheSiteDiscriminatorForm(string account, string expected) =>
        Assert.AreEqual(expected, TradeAccounts.ProfileUrl(account));

    [TestMethod]
    [DataRow((string?)null)]
    [DataRow("")]
    [DataRow("   ")]
    public void MissingSellerHasNoProfileUrl(string? account) =>
        Assert.IsNull(TradeAccounts.ProfileUrl(account));

    [TestMethod]
    [DataRow("0123456789ABCDEF0123456789abcdef", "0123456789abcdef0123456789abcdef")]
    [DataRow("  POESESSID=0123456789abcdef0123456789abcdef;  ", "0123456789abcdef0123456789abcdef")]
    [DataRow("poesessid= 0123456789abcdef0123456789abcdef", "0123456789abcdef0123456789abcdef")]
    [DataRow("0123456789abcdef0123456789abcde", null)]
    [DataRow("0123456789abcdef0123456789abcdef0", null)]
    [DataRow("0123456789abcdef0123456789abcdeg", null)]
    [DataRow("0123456789abcdef\r\n23456789abcdef", null)]
    [DataRow("", null)]
    [DataRow(null, null)]
    public void SessionIdIsNormalizedAndValidated(string? input, string? expected) =>
        Assert.AreEqual(expected, TradeAccounts.NormalizeSessionId(input));

    [TestMethod]
    public void FetchKeepsHideoutTokenOfInstantBuyoutListingsOnly()
    {
        const string json = """
            {"result":[
              {"id":"b1","listing":{"account":{"name":"Merchant#1","online":null},"hideout_token":"jwt.token.value","price":{"amount":3,"currency":"divine"}},"item":{"typeLine":"Gold Ring"}},
              {"id":"b2","listing":{"account":{"name":"Person#2","online":{}},"whisper":"@Person hi","price":{"amount":2,"currency":"divine"}},"item":{"typeLine":"Gold Ring"}},
              {"id":"b3","listing":{"account":{"name":"Odd#3"},"hideout_token":"","price":{"amount":1,"currency":"divine"}},"item":{"typeLine":"Gold Ring"}},
              {"id":"b4","listing":{"account":{"name":"Odd#4"},"hideout_token":null,"price":{"amount":1,"currency":"divine"}},"item":{"typeLine":"Gold Ring"}}
            ]}
            """;
        using var doc = JsonDocument.Parse(json);
        var listings = OfficialTradeClient.ParseFetch(doc.RootElement);

        Assert.AreEqual(4, listings.Count);
        Assert.AreEqual("jwt.token.value", listings[0].HideoutToken);
        Assert.AreEqual("Merchant#1", listings[0].AccountName);
        Assert.IsNull(listings[1].HideoutToken, "in-person listings cannot be travelled to");
        Assert.IsNull(listings[2].HideoutToken, "an empty token is treated as missing");
        Assert.IsNull(listings[3].HideoutToken);
    }

    [TestMethod]
    public void WhisperBodyMatchesTheTradeSite()
    {
        using var doc = JsonDocument.Parse(OfficialTradeClient.WhisperBody("tok\"en"));
        Assert.AreEqual("tok\"en", doc.RootElement.GetProperty("token").GetString());
        Assert.IsTrue(doc.RootElement.GetProperty("continue").GetBoolean());
    }

    [TestMethod]
    public async Task TravelToHideoutPostsTheTokenWithTheSessionCookie()
    {
        using var handler = new RecordingHandler(HttpStatusCode.OK, """{"success":true}""");
        using var http = new HttpClient(handler);
        var client = new OfficialTradeClient(http, new RateLimiter(TimeProvider.System), NullLogger<OfficialTradeClient>.Instance);

        await client.TravelToHideoutAsync(Games.Poe2, "hideout-jwt", SessionId, CancellationToken.None);

        Assert.AreEqual(HttpMethod.Post, handler.Method);
        Assert.AreEqual("https://www.pathofexile.com/api/trade2/whisper", handler.Uri?.AbsoluteUri);
        Assert.AreEqual("POESESSID=" + SessionId, handler.Cookie);
        Assert.AreEqual("XMLHttpRequest", handler.RequestedWith);
        using var body = JsonDocument.Parse(handler.Body!);
        Assert.AreEqual("hideout-jwt", body.RootElement.GetProperty("token").GetString());

        await client.TravelToHideoutAsync(Games.Poe1, "t", SessionId, CancellationToken.None);
        Assert.AreEqual("https://www.pathofexile.com/api/trade/whisper", handler.Uri?.AbsoluteUri);
    }

    [TestMethod]
    [DataRow(HttpStatusCode.Unauthorized)]
    [DataRow(HttpStatusCode.Forbidden)]
    public async Task RejectedSessionAsksToUpdateIt(HttpStatusCode status)
    {
        using var handler = new RecordingHandler(status, """{"error":{"code":8,"message":"Unauthorized"}}""");
        using var http = new HttpClient(handler);
        var client = new OfficialTradeClient(http, new RateLimiter(TimeProvider.System), NullLogger<OfficialTradeClient>.Instance);

        var ex = await Assert.ThrowsExactlyAsync<MarketUnavailableException>(
            () => client.TravelToHideoutAsync(Games.Poe2, "t", SessionId, CancellationToken.None));
        Assert.AreEqual(OfficialTradeClient.SessionRejectedMessage, ex.Message);
    }

    [TestMethod]
    public async Task SiteErrorMessageIsPassedOn()
    {
        using var handler = new RecordingHandler(HttpStatusCode.BadRequest, """{"error":{"code":2,"message":"You must be logged in to the game"}}""");
        using var http = new HttpClient(handler);
        var client = new OfficialTradeClient(http, new RateLimiter(TimeProvider.System), NullLogger<OfficialTradeClient>.Instance);

        var ex = await Assert.ThrowsExactlyAsync<MarketUnavailableException>(
            () => client.TravelToHideoutAsync(Games.Poe2, "t", SessionId, CancellationToken.None));
        StringAssert.Contains(ex.Message, "logged in to the game");
    }

    private sealed class RecordingHandler(HttpStatusCode status, string response) : HttpMessageHandler
    {
        public HttpMethod? Method { get; private set; }
        public Uri? Uri { get; private set; }
        public string? Cookie { get; private set; }
        public string? RequestedWith { get; private set; }
        public string? Body { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Method = request.Method;
            Uri = request.RequestUri;
            Cookie = request.Headers.TryGetValues("Cookie", out var c) ? string.Join("; ", c) : null;
            RequestedWith = request.Headers.TryGetValues("X-Requested-With", out var x) ? string.Join(",", x) : null;
            Body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(status) { Content = new StringContent(response, Encoding.UTF8, "application/json") };
        }
    }
}
