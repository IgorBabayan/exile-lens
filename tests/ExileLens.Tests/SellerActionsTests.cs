using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using ExileLens.Core.Trade;
using ExileLens.Infrastructure.Http;
using ExileLens.Infrastructure.Trade;
using Microsoft.Extensions.Logging.Abstractions;

namespace ExileLens.Tests;

/// <summary>
/// Seller profile links, and the removed pathofexile.com sign-in: trade requests stay anonymous and nothing in the
/// app asks for or sends a POESESSID.
/// </summary>
[TestClass]
public sealed class SellerActionsTests
{
    private static readonly XNamespace Avalonia = "https://github.com/avaloniaui";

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
    public void FetchKeepsTheSellerAccountOfEveryListing()
    {
        const string json = """
            {"result":[
              {"id":"b1","listing":{"account":{"name":"Merchant#1","online":null},"hideout_token":"jwt.token.value","price":{"amount":3,"currency":"divine"}},"item":{"typeLine":"Gold Ring"}},
              {"id":"b2","listing":{"account":{"name":"Person#2","online":{}},"whisper":"@Person hi","price":{"amount":2,"currency":"divine"}},"item":{"typeLine":"Gold Ring"}},
              {"id":"b3","listing":{"price":{"amount":1,"currency":"divine"}},"item":{"typeLine":"Gold Ring"}}
            ]}
            """;
        using var doc = JsonDocument.Parse(json);
        var listings = OfficialTradeClient.ParseFetch(doc.RootElement);

        Assert.AreEqual(3, listings.Count, "Instant Buyout listings parse like any other");
        Assert.AreEqual("Merchant#1", listings[0].AccountName);
        Assert.AreEqual("Person#2", listings[1].AccountName);
        Assert.IsTrue(listings[1].Online);
        Assert.IsNull(listings[2].AccountName);
    }

    [TestMethod]
    public async Task TradeRequestsSendNoCookies()
    {
        using var handler = new RecordingHandler();
        using var http = new HttpClient(handler);
        var client = new OfficialTradeClient(http, new RateLimiter(TimeProvider.System), NullLogger<OfficialTradeClient>.Instance);

        handler.Response = """{"id":"q1","total":1,"result":["b1"]}""";
        await client.SearchAsync(Games.Poe2, "Standard", new JsonObject(), CancellationToken.None);
        handler.Response = """{"result":[]}""";
        await client.FetchAsync(Games.Poe2, "q1", ["b1"], CancellationToken.None);

        Assert.AreEqual(2, handler.Requests);
        Assert.AreEqual(0, handler.CookieHeaders, "trade requests are anonymous");
    }

    [TestMethod]
    public void TradeClientHasNoSessionOrHideoutCalls()
    {
        var methods = typeof(OfficialTradeClient).GetMethods().Select(m => m.Name).ToHashSet(StringComparer.Ordinal);

        Assert.IsFalse(methods.Contains("TravelToHideoutAsync"));
        Assert.IsFalse(methods.Contains("GetAccountNameAsync"));
        Assert.IsNull(typeof(TradeAccounts).GetMethod("NormalizeSessionId"));
    }

    // ---------- Views ----------

    [TestMethod]
    public void SellerNameIsAnAlwaysUnderlinedLink()
    {
        var view = LoadXml("Views", "PriceCheckOverlayView.axaml");
        var link = view.Descendants(Avalonia + "Button")
            .Single(b => (string?)b.Attribute("Command") == "{Binding OpenProfileCommand}");
        Assert.AreEqual("link", (string?)link.Attribute("Classes"));
        Assert.AreEqual("{Binding Seller}", (string?)link.Element(Avalonia + "TextBlock")?.Attribute("Text"));

        var styles = LoadXml("Themes", "Controls.axaml").Descendants(Avalonia + "Style").ToList();
        Assert.AreEqual("Underline", Setter(styles, "Button.link TextBlock", "TextDecorations"), "underlined without hovering");
        Assert.AreEqual("Hand", Setter(styles, "Button.link", "Cursor"));
        Assert.IsNotNull(Setter(styles, "Button.link:pointerover TextBlock", "Foreground"), "hover still highlights the link");
    }

    [TestMethod]
    [DataRow("Views", "PriceCheckOverlayView.axaml")]
    [DataRow("Views", "SettingsView.axaml")]
    [DataRow("Themes", "Tokens.axaml")]
    public void NoSignInHideoutOrSessionIdLeftInTheUi(string folder, string file)
    {
        var text = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, folder, file));
        foreach (var removed in new[] { "POESESSID", "SessionId", "SignInCommand", "SignOutCommand", "VerifySessionCommand", "TravelToHideout", "IconHideout", "TradeLogin", "CanTravel" })
        {
            Assert.IsFalse(text.Contains(removed, StringComparison.OrdinalIgnoreCase), $"{file} still mentions {removed}");
        }
    }

    // ---------- Helpers ----------

    private static XDocument LoadXml(string folder, string file) =>
        XDocument.Load(Path.Combine(AppContext.BaseDirectory, folder, file));

    private static string? Setter(IEnumerable<XElement> styles, string selector, string property) =>
        (string?)styles.Where(s => (string?)s.Attribute("Selector") == selector)
            .SelectMany(s => s.Elements(Avalonia + "Setter"))
            .FirstOrDefault(s => (string?)s.Attribute("Property") == property)
            ?.Attribute("Value");

    private sealed class RecordingHandler : HttpMessageHandler
    {
        public string Response { get; set; } = "{}";
        public int Requests { get; private set; }
        public int CookieHeaders { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            if (request.Headers.Contains("Cookie"))
            {
                CookieHeaders++;
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(Response, Encoding.UTF8, "application/json"),
            });
        }
    }
}
