using System.Net;
using System.Text;
using ExileLens.Application.Settings;
using ExileLens.Core.Items;
using ExileLens.Core.Trade;
using ExileLens.Infrastructure.Market;
using Microsoft.Extensions.Logging.Abstractions;

namespace ExileLens.Tests;

/// <summary>
/// Items that had no price source: invitations (poe.ninja prices them in a stash overview, not on the exchange),
/// maps copied in the "Map Area" format, and league items poe.ninja does not list at all (Enshrouding Crystals,
/// Threads, Inscribed Ultimatums, astrolabes this league), which fall back to the trade site.
/// </summary>
[TestClass]
public sealed class BulkCoverageTests
{
    [TestMethod]
    [DataRow("poe1/incandescent-invitation.txt", "Incandescent Invitation", ItemCategory.Fragment, null)]
    [DataRow("poe1/karui-enshrouding-crystal.txt", "Karui Enshrouding Crystal", ItemCategory.Currency, 1)]
    [DataRow("poe1/ultimatum-thread.txt", "Ultimatum Thread", ItemCategory.Fragment, 5530)]
    [DataRow("poe1/inscribed-ultimatum.txt", "Inscribed Ultimatum", ItemCategory.Fragment, null)]
    [DataRow("poe1/orb-of-remembrance.txt", "Orb of Remembrance", ItemCategory.Currency, 8)]
    [DataRow("poe1/gift-to-the-goddess.txt", "Gift to the Goddess", ItemCategory.Fragment, null)]
    public void LeagueItemsAreBulkPriced(string fixture, string baseType, ItemCategory category, int? stack)
    {
        var item = Fixture.Parse(fixture, GameId.Poe1);

        Assert.AreEqual(baseType, item.BaseType);
        Assert.AreEqual(category, item.Category);
        Assert.AreEqual(stack, item.StackSize);
        Assert.IsTrue(Games.Poe1.BulkPricedCategories.Contains(item.Category), "priced from poe.ninja first, trade listings when it has none");
    }

    [TestMethod]
    [DataRow("Incandescent Invitation", "Invitation")]
    [DataRow("Polaric Invitation", "Invitation")]
    [DataRow("Vial of Dominance", "Vial")]
    [DataRow("Diviner's Incubator", "Incubator")]
    [DataRow("Alva's Memory", "Memory")]
    [DataRow("Einhar's Memory of Harvest Beasts", "Memory")]
    [DataRow("Chaos Orb", null)]
    [DataRow("Ultimatum Thread", null)]
    public void StashPricedItemsAreRoutedByName(string name, string? stashType)
    {
        Assert.AreEqual(stashType, PoeNinjaMarketDataProvider.StashOverviewType(GameId.Poe1, Bulk(name)));
        Assert.IsNull(PoeNinjaMarketDataProvider.StashOverviewType(GameId.Poe2, Bulk(name)), "PoE 2 has no such overviews");
    }

    [TestMethod]
    public void EveryStashRouteIsAKnownStashType()
    {
        foreach (var name in (string[])["Polaric Invitation", "Vial of Summoning", "Gemcutter's Incubator", "Niko's Memory of Ancient Fossils"])
        {
            CollectionAssert.Contains(PoeNinjaMarketDataProvider.Poe1StashBulkTypes, PoeNinjaMarketDataProvider.StashOverviewType(GameId.Poe1, Bulk(name)));
        }
    }

    [TestMethod]
    public async Task InvitationIsPricedFromTheInvitationStashOverview()
    {
        var handler = new NinjaHandler();
        var (provider, http, paths) = await Provider(handler);
        using (http)
        using (paths)
        {
            var item = Fixture.Parse("poe1/incandescent-invitation.txt", GameId.Poe1);
            var estimate = await provider.GetBulkPriceAsync(Games.Poe1, "Test", item, "Chaos Orb", CancellationToken.None);

            Assert.IsNotNull(estimate);
            Assert.AreEqual(87.5m, estimate.Median);
            Assert.AreEqual("poe.ninja listings", estimate.Source, "no item level band to name");
            CollectionAssert.AreEqual(new[] { "Currency", "stash:Invitation" }, handler.Types, "rates and one stash overview; no exchange walk");
            Assert.AreEqual("https://web.poecdn.com/gen/inv.png", provider.GetCachedIconUrl(Games.Poe1, "Test", "Incandescent Invitation"));
        }
    }

    [TestMethod]
    public async Task InvitationMissingFromItsOverviewHasNoPoeNinjaPrice()
    {
        var handler = new NinjaHandler();
        var (provider, http, paths) = await Provider(handler);
        using (http)
        using (paths)
        {
            Assert.IsNull(await provider.GetBulkPriceAsync(Games.Poe1, "Test", Bulk("Writhing Invitation"), "Chaos Orb", CancellationToken.None));
        }
    }

    [TestMethod]
    public void MapAreaCopyIsSearchedByItsFullBase()
    {
        var item = Fixture.Parse("poe1/blight-ravaged-map-reef.txt", GameId.Poe1);

        Assert.AreEqual(ItemCategory.Map, item.Category);
        Assert.AreEqual("Blight-ravaged Reef Map", item.BaseType);
        Assert.AreEqual(14, item.MapTier, "tier is read from the copied base before it is rewritten");
        Assert.AreEqual("Reef", item.Properties["Map Area"]);

        var builder = new TradeQueryBuilder();
        var options = new TradeQueryOptions(Games.Poe1.FilterLayout);
        var query = builder.Build(item, builder.CreateDefaultFilters(item, null, options), options)["query"]!;
        Assert.AreEqual("Blight-ravaged Reef Map", query["type"]!.GetValue<string>());
        Assert.AreEqual(14d, query["filters"]!["map_filters"]!["filters"]!["map_tier"]!["min"]!.GetValue<double>());
    }

    [TestMethod]
    public void OlderMapCopyKeepsItsBase()
    {
        var item = Fixture.Parse("poe1/cemetery-map.txt", GameId.Poe1);

        Assert.AreEqual("Cemetery Map", item.BaseType);
        Assert.AreEqual(16, item.MapTier);
    }

    [TestMethod]
    [DataRow("Map", "Reef", "Reef Map")]
    [DataRow("Blight-ravaged Map", "Reef", "Blight-ravaged Reef Map")]
    [DataRow("Blighted Map", "Arid Lake", "Blighted Arid Lake Map")]
    [DataRow("Reef Map", "Reef", "Reef Map")]
    [DataRow("Waystone", "Reef", "Waystone")]
    [DataRow("Atlas Map", "", "Atlas Map")]
    [DataRow("Minimap", "Reef", "Minimap")]
    public void MapAreaIsInsertedBeforeMap(string baseType, string area, string expected) =>
        Assert.AreEqual(expected, ItemTextParser.WithMapArea(baseType, area));

    private static ParsedItem Bulk(string name) => new()
    {
        Game = GameId.Poe1,
        RawText = name,
        Rarity = ItemRarity.Currency,
        Category = ItemCategory.Currency,
        BaseType = name,
    };

    private static async Task<(PoeNinjaMarketDataProvider Provider, HttpClient Http, TempPaths Paths)> Provider(NinjaHandler handler)
    {
        var paths = new TempPaths();
        var settings = new SettingsService(paths, NullLogger<SettingsService>.Instance);
        await settings.LoadAsync();
        var http = new HttpClient(handler);
        return (new PoeNinjaMarketDataProvider(http, settings, paths, TimeProvider.System, NullLogger<PoeNinjaMarketDataProvider>.Instance), http, paths);
    }

    /// <summary>poe.ninja stand-in: currency rates on the exchange, two invitations in the Invitation stash overview.</summary>
    private sealed class NinjaHandler : HttpMessageHandler
    {
        public List<string> Types { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!;
            var type = Uri.UnescapeDataString(uri.Query[(uri.Query.IndexOf("type=", StringComparison.Ordinal) + 5)..]);
            var stash = uri.AbsolutePath.Contains("/stash/", StringComparison.Ordinal);
            lock (Types)
            {
                Types.Add(stash ? "stash:" + type : type);
            }

            var json = stash && type == "Invitation"
                ? """
                  {"lines":[
                    {"name":"Incandescent Invitation","baseType":"Incandescent Invitation","chaosValue":87.5,"listingCount":2539,"icon":"/gen/inv.png"},
                    {"name":"Polaric Invitation","baseType":"Polaric Invitation","chaosValue":3,"listingCount":3616}
                  ]}
                  """
                : stash
                    ? """{"lines":[]}"""
                    : """{"core":{"primary":"chaos","items":[{"id":"chaos","name":"Chaos Orb"}]},"lines":[]}""";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") });
        }
    }
}
