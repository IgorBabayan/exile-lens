using ExileLens.Core.Items;
using ExileLens.Core.Trade;
using ExileLens.Infrastructure.Market;

namespace ExileLens.Tests;

/// <summary>PoE 2 Verisium-anvil currency (alloys, verisium, starlit ores, crests) and lineage support gems, from in-game copies.</summary>
[TestClass]
public sealed class Poe2VerisiumAndLineageTests
{
    [TestMethod]
    [DataRow("adaptive-alloy", "Adaptive Alloy", 10)]
    [DataRow("celestial-alloy", "Celestial Alloy", 10)]
    [DataRow("expansive-alloy", "Expansive Alloy", 10)]
    [DataRow("runic-alloy", "Runic Alloy", 10)]
    [DataRow("sovereign-alloy", "Sovereign Alloy", 10)]
    [DataRow("swift-alloy", "Swift Alloy", 10)]
    [DataRow("transcendent-alloy", "Transcendent Alloy", 10)]
    [DataRow("cyclonic-alloy", "Cyclonic Alloy", 10)]
    [DataRow("mystic-alloy", "Mystic Alloy", 10)]
    [DataRow("prismatic-alloy", "Prismatic Alloy", 10)]
    [DataRow("protective-alloy", "Protective Alloy", 10)]
    [DataRow("the-runefather-s-alloy", "The Runefather's Alloy", 10)]
    [DataRow("verisium", "Verisium", 1000)]
    [DataRow("liquid-verisium", "Liquid Verisium", 20)]
    [DataRow("exceptional-verisium", "Exceptional Verisium", 50)]
    [DataRow("medved-s-crest-of-the-circle", "Medved's Crest of the Circle", 10)]
    [DataRow("olroth-s-crest-of-the-sun", "Olroth's Crest of the Sun", 10)]
    [DataRow("uhtred-s-crest-of-the-chalice", "Uhtred's Crest of the Chalice", 10)]
    [DataRow("vorana-s-crest-of-the-scythe", "Vorana's Crest of the Scythe", 10)]
    public void VerisiumCurrencyIsBulkPricedFromTheVerisiumOverview(string fixture, string baseType, int maxStack)
    {
        var item = Fixture.Parse($"poe2/{fixture}.txt", GameId.Poe2);

        Assert.AreEqual(ItemCategory.Currency, item.Category);
        Assert.AreEqual(baseType, item.BaseType);
        Assert.AreEqual(1, item.StackSize);
        Assert.AreEqual(maxStack, item.MaxStackSize);
        Assert.IsTrue(Games.Poe2.SupportedCategories.Contains(item.Category));
        Assert.IsTrue(Games.Poe2.BulkPricedCategories.Contains(item.Category));
        Assert.AreEqual("Verisium", PoeNinjaMarketDataProvider.PreferredType(Games.Poe2, item), "one request: the item's own overview");
    }

    [TestMethod]
    [DataRow("venerable-starlit-ore", "Venerable Starlit Ore")]
    [DataRow("warding-starlit-ore", "Warding Starlit Ore")]
    public void StarlitOreWithoutAStackSizeIsStillBulkPriced(string fixture, string baseType)
    {
        var item = Fixture.Parse($"poe2/{fixture}.txt", GameId.Poe2);

        Assert.AreEqual(ItemCategory.Currency, item.Category);
        Assert.AreEqual(baseType, item.BaseType);
        Assert.IsNull(item.StackSize);
        Assert.IsTrue(Games.Poe2.BulkPricedCategories.Contains(item.Category));
        Assert.AreEqual("Verisium", PoeNinjaMarketDataProvider.PreferredType(Games.Poe2, item));
    }

    [TestMethod]
    public void NoBreakSpaceThousandsSeparatorIsPartOfTheNumber()
    {
        Assert.AreEqual(1000, Fixture.Parse("poe2/verisium.txt", GameId.Poe2).MaxStackSize, "\"1/1 000\" is a stack of up to 1000, not 1");
    }

    [TestMethod]
    [DataRow("1/1,000", 1000)]
    [DataRow("1/1 000", 1000)]
    [DataRow("1/1\u00A0000", 1000)]
    [DataRow("1/1\u202F000", 1000)]
    [DataRow("1/10", 10)]
    [DataRow("1/10 00", 10)]
    [DataRow("1/10 0000", 10)]
    public void MaxStackReadsOnlyWholeDigitGroups(string stack, int expected)
    {
        var text = $"Item Class: Stackable Currency\nRarity: Currency\nVerisium\n--------\nStack Size: {stack}\n";
        Assert.IsTrue(new ItemTextParser().TryParse(text, GameId.Poe2, out var item, out var error), error);
        Assert.AreEqual(expected, item!.MaxStackSize);
    }

    [TestMethod]
    [DataRow("zarokh-s-refrain", "Zarokh's Refrain")]
    [DataRow("einhar-s-beastrite", "Einhar's Beastrite")]
    public void LineageSupportIsSearchedByNameWithoutALevelFilter(string fixture, string name)
    {
        var item = Fixture.Parse($"poe2/{fixture}.txt", GameId.Poe2);

        Assert.AreEqual(ItemCategory.Gem, item.Category);
        Assert.AreEqual(ItemRarity.Gem, item.Rarity);
        Assert.AreEqual(name, item.BaseType);
        Assert.IsNull(item.GemLevel, "\"Requires: Level 65\" is the required level, not a gem level");
        Assert.AreEqual(65, item.RequiredLevel);
        Assert.IsTrue(Games.Poe2.SupportedCategories.Contains(item.Category));
        Assert.IsFalse(Games.Poe2.BulkPricedCategories.Contains(item.Category), "searched on the trade site");

        var builder = new TradeQueryBuilder();
        var options = new TradeQueryOptions(Games.Poe2.FilterLayout);
        var filters = builder.CreateDefaultFilters(item, null, options);
        var level = filters.Single(f => f.Kind == FilterKind.GemLevel);
        Assert.IsFalse(level.Enabled, "a lineage support has no level on the trade site: a level filter would match nothing");
        Assert.AreEqual(1d, level.Min, "still offered, so the user can turn it on");

        var query = builder.Build(item, filters, options)["query"]!;
        Assert.AreEqual(name, query["type"]!.GetValue<string>());
        Assert.IsNull(query["filters"]?["misc_filters"]?["filters"]?["gem_level"]);
    }
}
