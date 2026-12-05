using System.Net;
using System.Text;
using System.Text.Json;
using ExileLens.Application.Settings;
using ExileLens.Core.Economy;
using ExileLens.Core.Items;
using ExileLens.Core.Trade;
using ExileLens.Infrastructure.Market;
using Microsoft.Extensions.Logging.Abstractions;

namespace ExileLens.Tests;

/// <summary>
/// Currency that had no price source: Allflame Embers, Astrolabes, Expedition artifacts, PoE 1 Soul Cores, Wombgifts
/// (PoE 1) and Verisium (PoE 2); plus Covens viscera, searched on the trade site.
/// </summary>
[TestClass]
public sealed class CovensCurrencyTests
{
    [TestMethod]
    [DataRow("poe1/allflame-ember-of-kulemak.txt", "Allflame Ember of Kulemak", ItemCategory.Currency, 1)]
    [DataRow("poe1/allflame-ember-of-the-gilded.txt", "Allflame Ember of the Gilded", ItemCategory.Currency, 11)]
    [DataRow("poe1/astrolabe-runic.txt", "Runic Astrolabe", ItemCategory.Currency, 4)]
    [DataRow("poe1/astrolabe-feral.txt", "Feral Astrolabe", ItemCategory.Currency, 1)]
    [DataRow("poe1/artifact-exotic-coinage.txt", "Exotic Coinage", ItemCategory.Currency, 849)]
    [DataRow("poe1/artifact-astragali.txt", "Astragali", ItemCategory.Currency, 1000)]
    [DataRow("poe1/soul-core-of-might.txt", "Soul Core of Might", ItemCategory.SoulCore, 10)]
    public void StackableCovensCurrencyParsesAsBulkPriced(string fixture, string baseType, ItemCategory category, int stack)
    {
        var item = Fixture.Parse(fixture, GameId.Poe1);

        Assert.AreEqual(baseType, item.BaseType);
        Assert.AreEqual(category, item.Category);
        Assert.AreEqual(ItemRarity.Currency, item.Rarity);
        Assert.AreEqual(stack, item.StackSize);
        Assert.IsTrue(Games.Poe1.SupportedCategories.Contains(item.Category));
        Assert.IsTrue(Games.Poe1.BulkPricedCategories.Contains(item.Category), "priced from poe.ninja, not a trade search");
    }

    [TestMethod]
    [DataRow("poe1/wombgift-provisioning.txt", "Provisioning Wombgift")]
    [DataRow("poe1/wombgift-ancient.txt", "Ancient Wombgift")]
    public void WombgiftParsesWithItsItemLevel(string fixture, string baseType)
    {
        var item = Fixture.Parse(fixture, GameId.Poe1);

        Assert.AreEqual(ItemCategory.Wombgift, item.Category);
        Assert.AreEqual(ItemRarity.Currency, item.Rarity);
        Assert.AreEqual(baseType, item.BaseType);
        Assert.AreEqual(83, item.ItemLevel, "the Hiveblood line must not hide the item level");
        Assert.IsTrue(Games.Poe1.SupportedCategories.Contains(item.Category));
        Assert.IsTrue(Games.Poe1.BulkPricedCategories.Contains(item.Category));
        Assert.AreEqual("Wombgift", PoeNinjaMarketDataProvider.StashOverviewType(GameId.Poe1, item));
    }

    [TestMethod]
    [DataRow("Viscera", "Lesser Elemental Essence", ItemRarity.Unknown, ItemCategory.Viscera)]
    [DataRow("Viscera", "Greater Severed Rhoa Head", ItemRarity.Unknown, ItemCategory.Viscera)]
    [DataRow("Wombgifts", "Ancient Wombgift", ItemRarity.Currency, ItemCategory.Wombgift)]
    [DataRow("Stackable Currency", "Allflame Ember of Toads", ItemRarity.Currency, ItemCategory.Currency)]
    [DataRow("Stackable Currency", "Runic Astrolabe", ItemRarity.Currency, ItemCategory.Currency)]
    [DataRow("Stackable Currency", "Soul Core of Finesse", ItemRarity.Currency, ItemCategory.SoulCore)]
    [DataRow("Stackable Currency", "Essence of Greed", ItemRarity.Currency, ItemCategory.Essence)]
    public void CovensItemClassesAreCategorised(string itemClass, string baseType, ItemRarity rarity, ItemCategory expected) =>
        Assert.AreEqual(expected, ItemTextParser.DetectCategory(itemClass, baseType, rarity));

    [TestMethod]
    [DataRow("Allflame Ember of Kulemak", "AllflameEmber")]
    [DataRow("Allflame Ember of the Gilded", "AllflameEmber")]
    [DataRow("Runic Astrolabe", "Astrolabe")]
    [DataRow("Timeless Astrolabe", "Astrolabe")]
    [DataRow("Exotic Coinage", "Artifact")]
    [DataRow("Astragali", "Artifact")]
    [DataRow("Scrap Metal", "Artifact")]
    [DataRow("Burial Medallion", "Artifact")]
    [DataRow("Dense Fossil", "Fossil")]
    [DataRow("Primitive Chaotic Resonator", "Resonator")]
    [DataRow("Golden Oil", "Oil")]
    [DataRow("Fine Delirium Orb", "DeliriumOrb")]
    [DataRow("Chaos Orb", "Currency")]
    [DataRow("Orb of Alchemy", "Currency")]
    public void Poe1CurrencyIsRoutedToItsOverviewByName(string baseType, string expected) =>
        Assert.AreEqual(expected, PoeNinjaMarketDataProvider.Poe1CurrencyType(baseType));

    [TestMethod]
    [DataRow("Adaptive Alloy", "Verisium")]
    [DataRow("The Runebinder's Alloy", "Verisium")]
    [DataRow("Verisium", "Verisium")]
    [DataRow("Liquid Verisium", "Verisium")]
    [DataRow("Exceptional Verisium", "Verisium")]
    [DataRow("Venerable Starlit Ore", "Verisium")]
    [DataRow("Medved's Crest of the Circle", "Verisium")]
    [DataRow("Flesh Catalyst", "Breach")]
    [DataRow("Distilled Ire", "Delirium")]
    [DataRow("Sun Artifact", "Expedition")]
    [DataRow("Exotic Coinage", "Expedition")]
    [DataRow("Exalted Orb", "Currency")]
    public void Poe2CurrencyIsRoutedToItsOverviewByName(string baseType, string expected) =>
        Assert.AreEqual(expected, PoeNinjaMarketDataProvider.Poe2CurrencyType(baseType));

    [TestMethod]
    public void SoulCoresUseEachGamesOwnOverview()
    {
        var poe1 = Fixture.Parse("poe1/soul-core-of-might.txt", GameId.Poe1);

        Assert.AreEqual("Currency", PoeNinjaMarketDataProvider.PreferredType(Games.Poe1, poe1), "PoE 1 lists soul cores with currency");
        Assert.AreEqual("SoulCores", PoeNinjaMarketDataProvider.PreferredType(Games.Poe2, poe1));
    }

    [TestMethod]
    public void MissingExchangeCategoriesAreQueried()
    {
        var poe1 = Games.Poe1.NinjaExchangeTypes.ToList();
        CollectionAssert.Contains(poe1, "AllflameEmber");
        CollectionAssert.Contains(poe1, "Astrolabe");
        CollectionAssert.Contains(poe1, "Artifact");
        CollectionAssert.Contains(poe1, "DjinnCoin");
        Assert.AreEqual("Currency", poe1[0], "currency rates come from the first overview");
        CollectionAssert.AllItemsAreUnique(poe1);

        var poe2 = Games.Poe2.NinjaExchangeTypes.ToList();
        CollectionAssert.Contains(poe2, "Verisium");
        CollectionAssert.AllItemsAreUnique(poe2);
    }

    [TestMethod]
    [DataRow("poe1/allflame-ember-of-kulemak.txt", "AllflameEmber", "Allflame Ember of Kulemak")]
    [DataRow("poe1/astrolabe-runic.txt", "Astrolabe", "Runic Astrolabe")]
    [DataRow("poe1/artifact-exotic-coinage.txt", "Artifact", "Exotic Coinage")]
    public async Task RoutedCurrencyIsPricedWithOneOverviewRequest(string fixture, string type, string name)
    {
        var handler = new NinjaHandler(new() { [type] = [name] });
        var (provider, http, paths) = await Provider(handler);
        using (http)
        using (paths)
        {
            var estimate = await provider.GetBulkPriceAsync(Games.Poe1, "Test", Fixture.Parse(fixture, GameId.Poe1), "Chaos Orb", CancellationToken.None);

            Assert.IsNotNull(estimate);
            Assert.AreEqual(2.5m, estimate.Median);
            Assert.AreEqual("Chaos Orb", estimate.ValuationCurrency);
            CollectionAssert.AreEqual(new[] { "Currency", type }, handler.Types, "rates, then the item's own overview: no category walk");
        }
    }

    [TestMethod]
    public async Task Poe1SoulCoreIsPricedFromTheRatesRequestAlone()
    {
        var handler = new NinjaHandler(new() { ["Currency"] = ["Soul Core of Might"] });
        var (provider, http, paths) = await Provider(handler);
        using (http)
        using (paths)
        {
            var estimate = await provider.GetBulkPriceAsync(Games.Poe1, "Test", Fixture.Parse("poe1/soul-core-of-might.txt", GameId.Poe1), "Chaos Orb", CancellationToken.None);

            Assert.IsNotNull(estimate);
            Assert.AreEqual(2.5m, estimate.Median);
            CollectionAssert.AreEqual(new[] { "Currency" }, handler.Types);
        }
    }

    [TestMethod]
    public async Task CategoryWalkReadsCachedOverviewsBeforeRequestingNewOnes()
    {
        // Neither name routes anywhere: both walk the categories, the second must not request any overview again.
        var handler = new NinjaHandler(new() { ["Fossil"] = ["Odd Trinket"], ["Oil"] = ["Odd Bauble"] });
        var (provider, http, paths) = await Provider(handler);
        using (http)
        using (paths)
        {
            var first = await provider.GetBulkPriceAsync(Games.Poe1, "Test", Currency("Odd Trinket"), "Chaos Orb", CancellationToken.None);
            var afterFirst = handler.Types.Count;
            var second = await provider.GetBulkPriceAsync(Games.Poe1, "Test", Currency("Odd Bauble"), "Chaos Orb", CancellationToken.None);

            Assert.IsNotNull(first);
            Assert.IsNotNull(second);
            CollectionAssert.AllItemsAreUnique(handler.Types, "a fresh cached overview is never requested twice");
            CollectionAssert.AreEqual(new[] { "Resonator", "Oil" }, handler.Types.Skip(afterFirst).ToList(), "only the not yet cached categories are fetched");
        }
    }

    [TestMethod]
    public async Task WombgiftIsPricedFromItsItemLevelBand()
    {
        var handler = new NinjaHandler(new());
        var (provider, http, paths) = await Provider(handler);
        using (http)
        using (paths)
        {
            var item = Fixture.Parse("poe1/wombgift-provisioning.txt", GameId.Poe1);
            var estimate = await provider.GetBulkPriceAsync(Games.Poe1, "Test", item, "Chaos Orb", CancellationToken.None);
            var again = await provider.GetBulkPriceAsync(Games.Poe1, "Test", item, "Chaos Orb", CancellationToken.None);

            Assert.IsNotNull(estimate);
            Assert.AreEqual(1.25m, estimate.Median, "item level 83 is priced in the 75 band");
            Assert.AreEqual("Chaos Orb", estimate.ValuationCurrency);
            Assert.AreEqual(EstimateConfidence.High, estimate.Confidence);
            Assert.AreEqual(1.25m, again?.Median);
            CollectionAssert.AreEqual(new[] { "Currency", "stash:Wombgift" }, handler.Types, "rates and one cached stash overview; no exchange walk");
            Assert.AreEqual("https://web.poecdn.com/gen/womb.png", provider.GetCachedIconUrl(Games.Poe1, "Test", "Provisioning Wombgift"));
        }
    }

    [TestMethod]
    [DataRow(83, 75)]
    [DataRow(84, 84)]
    [DataRow(75, 75)]
    [DataRow(68, 68)]
    [DataRow(30, 40)]
    public void WombgiftBandIsTheHighestAtOrBelowItsItemLevel(int itemLevel, int expectedBand)
    {
        var band = PoeNinjaMarketDataProvider.PickBand(WombgiftLines(), "Provisioning Wombgift", itemLevel);

        Assert.AreEqual(expectedBand, band?.Level);
    }

    [TestMethod]
    public void WombgiftWithoutItemLevelUsesTheMostListedBand() =>
        Assert.AreEqual(75, PoeNinjaMarketDataProvider.PickBand(WombgiftLines(), "Provisioning Wombgift", null)?.Level);

    [TestMethod]
    public void UnknownWombgiftHasNoBand() =>
        Assert.IsNull(PoeNinjaMarketDataProvider.PickBand(WombgiftLines(), "Strange Wombgift", 83));

    [TestMethod]
    public void StashLinesWithoutAValueAreSkipped()
    {
        using var doc = JsonDocument.Parse("""
            {"lines":[
              {"name":"Ancient Wombgift","levelRequired":84,"chaosValue":12,"listingCount":5332,"icon":"/gen/a.png"},
              {"name":"Ancient Wombgift","levelRequired":75},
              {"name":"Ancient Wombgift","levelRequired":68,"chaosValue":null},
              {"levelRequired":68,"chaosValue":13}
            ]}
            """);

        var lines = PoeNinjaMarketDataProvider.ParseStashLines(doc.RootElement);

        Assert.AreEqual(1, lines.Count);
        Assert.AreEqual(new PoeNinjaMarketDataProvider.StashLine("Ancient Wombgift", 84, 12m, 5332, "https://web.poecdn.com/gen/a.png"), lines[0]);
    }

    [TestMethod]
    [DataRow("poe1/viscera-lesser-goatmans-horn.txt", "Lesser Goatman's Horn", "Head", 10, "#% increased Area of Effect", 9d)]
    [DataRow("poe1/viscera-lesser-elemental-essence.txt", "Lesser Elemental Essence", "Torso", 45, "#% to Cold Resistance", 15d)]
    [DataRow("poe1/viscera-lesser-scouts-bow.txt", "Lesser Scout's Bow", "Upper Limb", 46, "Damage Penetrates #% Fire Resistance", 4d)]
    [DataRow("poe1/viscera-lesser-poachers-leg.txt", "Lesser Poacher's Leg", "Lower Limb", 15, "-# Physical Damage taken from Hits by Animals", -28d)]
    public void VisceraParsesItsSlotAndRolledImplicit(string fixture, string baseType, string slot, int itemLevel, string pattern, double value)
    {
        var item = Fixture.Parse(fixture, GameId.Poe1);

        Assert.AreEqual(ItemCategory.Viscera, item.Category);
        Assert.AreEqual(ItemRarity.Normal, item.Rarity, "viscera copy without a rarity line");
        Assert.AreEqual(baseType, item.BaseType);
        Assert.IsNull(item.Name);
        Assert.AreEqual(slot, item.VisceraSlot);
        Assert.AreEqual(itemLevel, item.ItemLevel);
        var mod = item.Modifiers.Single();
        Assert.AreEqual(pattern, mod.Pattern, "the slot line and the Wickerman text are not modifiers");
        Assert.AreEqual(ModifierKind.Implicit, mod.Kind);
        Assert.AreEqual(value, mod.PrimaryValue);
        Assert.IsTrue(Games.Poe1.SupportedCategories.Contains(item.Category));
        Assert.IsFalse(Games.Poe1.BulkPricedCategories.Contains(item.Category), "each viscera has its own roll: trade search");
    }

    [TestMethod]
    public void VisceraKeepsItsRequirementLevel() =>
        Assert.AreEqual(12, Fixture.Parse("poe1/viscera-lesser-poachers-leg.txt", GameId.Poe1).RequiredLevel);

    [TestMethod]
    public void VisceraIsSearchedByItsTieredNameAndImplicitRoll()
    {
        var item = Fixture.Parse("poe1/viscera-lesser-goatmans-horn.txt", GameId.Poe1);
        var stats = new StatIndex([new TradeStat("implicit.stat_aoe", "#% increased Area of Effect", "implicit")]);
        var builder = new TradeQueryBuilder();
        var options = new TradeQueryOptions(Games.Poe1.FilterLayout, EnableModifiersByDefault: false);

        var filters = builder.CreateDefaultFilters(item, stats, options);
        var stat = filters.Single(f => f.Kind == FilterKind.Stat);
        Assert.AreEqual("implicit.stat_aoe", stat.StatId);
        Assert.IsTrue(stat.Enabled, "the implicit roll is the viscera's value, even with modifiers off by default");
        Assert.AreEqual(9d, stat.RolledValue);
        var ilvl = filters.Single(f => f.Kind == FilterKind.ItemLevel);
        Assert.IsFalse(ilvl.Enabled);

        var query = builder.Build(item, filters, options)["query"]!.AsObject();
        Assert.AreEqual("Lesser Goatman's Horn", query["term"]!.GetValue<string>());
        Assert.IsFalse(query.ContainsKey("type"), "the tiered name is not a trade type");
        Assert.AreEqual("implicit.stat_aoe", query["stats"]![0]!["filters"]![0]!["id"]!.GetValue<string>());
        Assert.IsFalse(query.ContainsKey("filters") && query["filters"]!.AsObject().ContainsKey("type_filters"), "no rarity filter on viscera");
    }

    [TestMethod]
    public void VisceraNegativeImplicitResolvesToItsStat()
    {
        var item = Fixture.Parse("poe1/viscera-lesser-poachers-leg.txt", GameId.Poe1);
        var stats = new StatIndex([new TradeStat("implicit.stat_animal_hits", "-# Physical Damage taken from Hits by Animals", "implicit")]);

        var stat = new TradeQueryBuilder().CreateDefaultFilters(item, stats, new TradeQueryOptions(Games.Poe1.FilterLayout))
            .Single(f => f.Kind == FilterKind.Stat);

        Assert.AreEqual("implicit.stat_animal_hits", stat.StatId);
        Assert.IsTrue(stat.Enabled);
    }

    [TestMethod]
    public void WithNameKeepsTheVisceraSlot() =>
        Assert.AreEqual("Torso", Fixture.Parse("poe1/viscera-lesser-elemental-essence.txt", GameId.Poe1).WithName(null).VisceraSlot);

    private static List<PoeNinjaMarketDataProvider.StashLine> WombgiftLines() =>
    [
        new("Provisioning Wombgift", 40, 0.5m, 206, null),
        new("Provisioning Wombgift", 68, 0.8m, 3631, null),
        new("Provisioning Wombgift", 75, 1.25m, 22390, null),
        new("Provisioning Wombgift", 84, 1.5m, 9035, null),
        new("Ancient Wombgift", 75, 12m, 9580, null),
    ];

    private static ParsedItem Currency(string name) => new()
    {
        Game = GameId.Poe1,
        RawText = name,
        ItemClass = "Stackable Currency",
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

    /// <summary>
    /// poe.ninja stand-in: exchange overviews list the given names under their type; the Wombgift stash overview lists
    /// Provisioning Wombgift in four item level bands. Requests are recorded as "Type" or "stash:Type".
    /// </summary>
    private sealed class NinjaHandler(Dictionary<string, string[]> listed) : HttpMessageHandler
    {
        public List<string> Types { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!;
            var query = uri.Query;
            var type = Uri.UnescapeDataString(query[(query.IndexOf("type=", StringComparison.Ordinal) + 5)..]);
            var stash = uri.AbsolutePath.Contains("/stash/", StringComparison.Ordinal);
            lock (Types)
            {
                Types.Add(stash ? "stash:" + type : type);
            }

            string json;
            if (stash)
            {
                json = """
                    {"lines":[
                      {"name":"Provisioning Wombgift","levelRequired":40,"chaosValue":0.5,"listingCount":206},
                      {"name":"Provisioning Wombgift","levelRequired":68,"chaosValue":0.8,"listingCount":3631},
                      {"name":"Provisioning Wombgift","levelRequired":75,"chaosValue":1.25,"listingCount":22390,"icon":"/gen/womb.png"},
                      {"name":"Provisioning Wombgift","levelRequired":84,"chaosValue":1.5,"listingCount":9035}
                    ]}
                    """;
            }
            else
            {
                var names = listed.GetValueOrDefault(type) ?? [];
                var items = new StringBuilder("""{"id":"chaos","name":"Chaos Orb"}""");
                var lines = new StringBuilder();
                for (var i = 0; i < names.Length; i++)
                {
                    items.Append($$""",{"id":"i{{i}}","name":"{{names[i]}}"}""");
                    lines.Append(i == 0 ? string.Empty : ",").Append($$"""{"id":"i{{i}}","primaryValue":2.5,"volumePrimaryValue":120}""");
                }

                json = $$"""{"core":{"primary":"chaos","items":[{{items}}]},"lines":[{{lines}}]}""";
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") });
        }
    }
}
