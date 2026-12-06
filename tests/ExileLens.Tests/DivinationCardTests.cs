using System.Text.Json;
using System.Text.Json.Nodes;
using ExileLens.Application.Games;
using ExileLens.Application.Market;
using ExileLens.Application.Pricing;
using ExileLens.Application.Settings;
using ExileLens.Core.Economy;
using ExileLens.Core.Items;
using ExileLens.Core.Trade;
using ExileLens.Infrastructure.Trade;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;

namespace ExileLens.Tests;

/// <summary>
/// Bulk items missing from poe.ninja's exchange data (many divination cards) are priced from trade listings (per item), and the price
/// check header gets its art before any search: static-data art, the shared card art, or the unique overview art.
/// </summary>
[TestClass]
public sealed class DivinationCardTests
{
    private const string CardFixture = "poe1/divination-card-doedres-madness.txt";
    private const string CardIcon = "https://web.poecdn.com/gen/image/card/InventoryIcon.png";

    [TestMethod]
    public void DivinationCardIsParsedAsABulkPricedCard()
    {
        var item = Fixture.Parse(CardFixture, GameId.Poe1);

        Assert.AreEqual(ItemRarity.DivinationCard, item.Rarity);
        Assert.AreEqual(ItemCategory.DivinationCard, item.Category);
        Assert.AreEqual("Doedre's Madness", item.BaseType);
        Assert.AreEqual("Doedre's Madness", item.DisplayName);
        Assert.IsNull(item.Name);
        Assert.AreEqual(1, item.StackSize);
        Assert.AreEqual(9, item.MaxStackSize);
        Assert.IsTrue(Games.Poe1.BulkPricedCategories.Contains(item.Category));
    }

    [TestMethod]
    public void CardQuerySearchesTheCardByType()
    {
        var item = Fixture.Parse(CardFixture, GameId.Poe1);
        var query = new TradeQueryBuilder().Build(item, [], new TradeQueryOptions(Games.Poe1.FilterLayout));

        Assert.AreEqual("Doedre's Madness", query["query"]!["type"]!.GetValue<string>());
        Assert.IsNull(query["query"]!["name"]);
    }

    [TestMethod]
    public void FetchedStackKeepsItsSizeAndIsPricedPerItem()
    {
        const string json = """
            {"result":[
              {"id":"s1","listing":{"account":{"name":"A"},"price":{"amount":12,"currency":"chaos"}},"item":{"typeLine":"Doedre's Madness","stackSize":3,"maxStackSize":9,"ilvl":0,"icon":"https://web.poecdn.com/gen/image/card/InventoryIcon.png"}},
              {"id":"s2","listing":{"account":{"name":"B"},"price":{"amount":5,"currency":"chaos"}},"item":{"typeLine":"Doedre's Madness","stackSize":1,"maxStackSize":9,"ilvl":0}},
              {"id":"s3","listing":{"account":{"name":"C"},"price":{"amount":7,"currency":"chaos"}},"item":{"typeLine":"Gold Ring","ilvl":82}}
            ]}
            """;
        using var doc = JsonDocument.Parse(json);
        var listings = OfficialTradeClient.ParseFetch(doc.RootElement);

        Assert.AreEqual(3, listings[0].StackSize);
        Assert.AreEqual(4m, listings[0].UnitAmount);
        Assert.AreEqual("Doedre's Madness · stack of 3", listings[0].ItemSummary);
        Assert.AreEqual(1, listings[1].StackSize);
        Assert.AreEqual(5m, listings[1].UnitAmount);
        Assert.AreEqual("Doedre's Madness", listings[1].ItemSummary, "a single card shows no stack or meaningless item level");
        Assert.IsNull(listings[2].StackSize);
        Assert.AreEqual(7m, listings[2].UnitAmount);
        Assert.AreEqual("Gold Ring · ilvl 82", listings[2].ItemSummary);
    }

    [TestMethod]
    public void StaticDataYieldsItemIconsByNameForEveryGroup()
    {
        const string json = """
            {"result":[
              {"id":"Currency","entries":[{"id":"chaos","text":"Chaos Orb","image":"/gen/image/a/Chaos.png"},{"id":"x","text":"No art"}]},
              {"id":"Cards","entries":[{"id":"doedres-madness","text":"Doedre's Madness","image":"https://web.poecdn.com/gen/image/b/Card.png"},{"id":"dup","text":"Chaos Orb","image":"/other.png"}]},
              {"id":"Scarabs","entries":[{"id":"noname","image":"/n.png"}]},
              {"id":"Broken"}
            ]}
            """;
        using var doc = JsonDocument.Parse(json);
        var icons = TradeDataProvider.ParseItemIcons(doc.RootElement);

        Assert.AreEqual(2, icons.Count);
        Assert.AreEqual("https://web.poecdn.com/gen/image/a/Chaos.png", icons["chaos orb"], "first art for a name is kept, relative paths made absolute");
        Assert.AreEqual("https://web.poecdn.com/gen/image/b/Card.png", icons["Doedre's Madness"]);
    }

    [TestMethod]
    public async Task CardMissingFromExchangeDataIsPricedFromTradeListings()
    {
        var (service, trade, market, paths) = await CreateAsync();
        using (paths)
        {
            market.HasBulkPrice = false;
            trade.StackSize = 2;
            var session = service.CreateSession(Fixture.Parse(CardFixture, GameId.Poe1), Games.Poe1, "Test");
            Assert.IsTrue(session.UsesBulkPricing);

            var result = await service.RunAsync(session, CancellationToken.None);

            Assert.AreEqual(1, trade.Searches);
            Assert.AreEqual("Doedre's Madness", trade.LastQuery!["query"]!["type"]!.GetValue<string>());
            Assert.AreEqual("url/q1", result.TradeUrl);
            Assert.IsTrue(result.Estimate.HasValue);
            Assert.IsTrue(result.Estimate.IsListingPrice);
            Assert.AreEqual(5m, result.Listings[0].ListedPrice.Amount, "a stack of 2 listed for 10 is 5 per card");
            Assert.AreEqual(5m, result.Listings[0].ValueInValuationCurrency);

            var again = await service.RunAsync(session, CancellationToken.None);
            Assert.IsTrue(again.FromCache);
            Assert.AreEqual(1, trade.Searches, "the fallback search is cached like any other");
        }
    }

    [TestMethod]
    public async Task CardListedInExchangeDataNeverSearchesTrade()
    {
        var (service, trade, _, paths) = await CreateAsync();
        using (paths)
        {
            var session = service.CreateSession(Fixture.Parse(CardFixture, GameId.Poe1), Games.Poe1, "Test");
            var result = await service.RunAsync(session, CancellationToken.None);

            Assert.AreEqual(0, trade.Searches);
            Assert.IsNull(result.TradeUrl);
            Assert.IsFalse(result.Estimate.IsListingPrice);
        }
    }

    [TestMethod]
    public async Task AnyBulkItemMissingFromExchangeDataIsPricedFromTradeListings()
    {
        var (service, trade, market, paths) = await CreateAsync();
        using (paths)
        {
            market.HasBulkPrice = false;
            var session = service.CreateSession(Fixture.Parse("poe1/runegraft-of-the-bound.txt", GameId.Poe1), Games.Poe1, "Test");
            Assert.IsTrue(PriceCheckService.HasTradeFallback(session));
            var result = await service.RunAsync(session, CancellationToken.None);

            Assert.AreEqual(1, trade.Searches);
            Assert.AreEqual("Runegraft of the Bound", trade.LastQuery!["query"]!["type"]!.GetValue<string>());
            Assert.IsTrue(result.Estimate.HasValue);
        }
    }

    [TestMethod]
    public async Task SingleItemsNeverUseTheBulkFallback()
    {
        var (service, _, _, paths) = await CreateAsync();
        using (paths)
        {
            var session = service.CreateSession(Fixture.Parse("poe1/rare-gloves.txt", GameId.Poe1), Games.Poe1, "Test");
            Assert.IsFalse(PriceCheckService.HasTradeFallback(session));
        }
    }

    [TestMethod]
    public async Task CardHeaderShowsStaticArtBeforeAnySearch()
    {
        var (service, _, _, paths) = await CreateAsync(itemIcons: new() { ["Doedre's Madness"] = CardIcon });
        using (paths)
        {
            var session = service.CreateSession(Fixture.Parse(CardFixture, GameId.Poe1), Games.Poe1, "Test");

            Assert.AreEqual(CardIcon, await service.ResolveIconUrlAsync(session, CancellationToken.None));
            Assert.AreEqual(CardIcon, service.PeekIconUrl(session), "loaded once, then a synchronous lookup");
        }
    }

    [TestMethod]
    public async Task CardWithoutKnownArtUsesTheSharedCardArt()
    {
        var (service, _, _, paths) = await CreateAsync();
        using (paths)
        {
            var session = service.CreateSession(Fixture.Parse(CardFixture, GameId.Poe1), Games.Poe1, "Test");

            Assert.AreEqual(PriceCheckService.DivinationCardIconUrl, service.PeekIconUrl(session));
        }
    }

    [TestMethod]
    public async Task ArtFromOneCardListingIsReusedForEveryCard()
    {
        var (service, trade, market, paths) = await CreateAsync();
        using (paths)
        {
            market.HasBulkPrice = false;
            trade.Icon = CardIcon;
            var first = service.CreateSession(Fixture.Parse(CardFixture, GameId.Poe1), Games.Poe1, "Test");
            var result = await service.RunAsync(first, CancellationToken.None);
            Assert.AreEqual(CardIcon, result.IconUrl);

            var other = Fixture.Load(CardFixture).Replace("Doedre's Madness", "The Doctor", StringComparison.Ordinal);
            Assert.IsTrue(new ItemTextParser().TryParse(other, GameId.Poe1, out var doctor, out _));
            Assert.AreEqual(CardIcon, service.PeekIconUrl(service.CreateSession(doctor!, Games.Poe1, "Test")));
        }
    }

    [TestMethod]
    public async Task IdentifiedUniqueHeaderShowsItsArtBeforeAnySearch()
    {
        const string art = "https://web.poecdn.com/gen/image/u/Amulet.png";
        var (service, trade, market, paths) = await CreateAsync();
        using (paths)
        {
            market.UniqueIcons["Astramentis"] = art;
            var item = Fixture.Parse("poe1/unique-amulet.txt", GameId.Poe1);
            Assert.AreEqual("Astramentis", item.Name, "fixture is the Astramentis amulet");
            var session = service.CreateSession(item, Games.Poe1, "Test");

            Assert.IsNull(service.PeekIconUrl(session));
            Assert.AreEqual(art, await service.ResolveIconUrlAsync(session, CancellationToken.None));
            Assert.AreEqual(art, service.PeekIconUrl(session), "remembered, so a later search keeps the same art");
            Assert.AreEqual(0, trade.Searches);
        }
    }

    [TestMethod]
    public async Task RareWithoutAnyKnownArtResolvesToNothing()
    {
        var (service, trade, _, paths) = await CreateAsync();
        using (paths)
        {
            var session = service.CreateSession(Fixture.Parse("poe1/rare-gloves.txt", GameId.Poe1), Games.Poe1, "Test");

            Assert.IsNull(await service.ResolveIconUrlAsync(session, CancellationToken.None));
            Assert.AreEqual(0, trade.Searches);
        }
    }

    private static async Task<(PriceCheckService Service, FakeTrade Trade, FakeMarket Market, TempPaths Paths)> CreateAsync(
        Dictionary<string, string>? itemIcons = null)
    {
        var paths = new TempPaths();
        var settings = new SettingsService(paths, NullLogger<SettingsService>.Instance);
        await settings.LoadAsync();
        settings.Update(s => s.Rewards.ValuationCurrency = "Chaos Orb");
        var trade = new FakeTrade();
        var market = new FakeMarket();
        var rates = new CurrencyConversionService(market, TimeProvider.System, NullLogger<CurrencyConversionService>.Instance);
        var tradeData = new FakeTradeData(itemIcons ?? new Dictionary<string, string>());
        var service = new PriceCheckService(trade, tradeData, market, rates, new TradeQueryBuilder(), settings,
            new MemoryCache(new MemoryCacheOptions { SizeLimit = 100 }), TimeProvider.System, NullLogger<PriceCheckService>.Instance);
        return (service, trade, market, paths);
    }

    private sealed class FakeTrade : ITradeClient
    {
        public int Searches;

        public JsonObject? LastQuery { get; private set; }

        public int? StackSize { get; set; }

        public string? Icon { get; set; }

        public Task<TradeSearchResult> SearchAsync(IGameModule game, string league, JsonObject query, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref Searches);
            LastQuery = query;
            return Task.FromResult(new TradeSearchResult("q1", 3, ["id0", "id1", "id2"]));
        }

        public Task<IReadOnlyList<TradeListing>> FetchAsync(IGameModule game, string queryId, IReadOnlyList<string> ids, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<TradeListing>>(ids.Select((id, i) =>
                new TradeListing(id, 10 + i, "chaos", $"acc{id}", true, null, null, Icon, "Doedre's Madness", StackSize)).ToList());

        public string BuildSearchUrl(IGameModule game, string league, string queryId) => $"url/{queryId}";

        public string BuildSearchUrl(IGameModule game, string league, JsonObject query) => "url?q";
    }

    private sealed class FakeTradeData(Dictionary<string, string> itemIcons) : ITradeDataProvider
    {
        public Task<IReadOnlyList<LeagueInfo>> GetLeaguesAsync(IGameModule game, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<LeagueInfo>>([new LeagueInfo("Test", "Test")]);

        public Task<StatIndex?> GetStatIndexAsync(IGameModule game, CancellationToken cancellationToken) =>
            Task.FromResult<StatIndex?>(null);

        public Task<IReadOnlyDictionary<string, string>> GetItemIconsAsync(IGameModule game, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyDictionary<string, string>>(new Dictionary<string, string>(itemIcons, StringComparer.OrdinalIgnoreCase));
    }

    private sealed class FakeMarket : IMarketDataProvider
    {
        public string Name => "fake";

        public bool HasBulkPrice { get; set; } = true;

        public Dictionary<string, string> UniqueIcons { get; } = new(StringComparer.OrdinalIgnoreCase);

        public Task<CurrencyRates> GetCurrencyRatesAsync(IGameModule game, string league, CancellationToken cancellationToken) =>
            Task.FromResult(new CurrencyRates("Chaos Orb", [new("Chaos Orb", 1m), new("chaos", 1m)], DateTimeOffset.UtcNow, "fake"));

        public Task<PriceEstimate?> GetBulkPriceAsync(IGameModule game, string league, ParsedItem item, string valuationCurrency, CancellationToken cancellationToken) =>
            Task.FromResult(HasBulkPrice
                ? new PriceEstimate(valuationCurrency, 3, 3, 3, 3, 0, 0, EstimateConfidence.High, DateTimeOffset.UtcNow, false, "fake")
                : null);

        public Task<IReadOnlyDictionary<string, string>> GetUniqueIconsAsync(IGameModule game, string league, ParsedItem item, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyDictionary<string, string>>(UniqueIcons);
    }
}
