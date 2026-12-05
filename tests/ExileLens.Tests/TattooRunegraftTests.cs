using System.Net;
using System.Text;
using ExileLens.Application.Settings;
using ExileLens.Core.Economy;
using ExileLens.Core.Items;
using ExileLens.Infrastructure.Market;
using Microsoft.Extensions.Logging.Abstractions;

namespace ExileLens.Tests;

[TestClass]
public sealed class TattooRunegraftTests
{
    [TestMethod]
    public void TattooParsesAsBulkPricedTattooWithItsStackSize()
    {
        var item = Fixture.Parse("poe1/tattoo-tukohama-shaman.txt", GameId.Poe1);

        Assert.AreEqual(ItemCategory.Tattoo, item.Category);
        Assert.AreEqual(ItemRarity.Currency, item.Rarity);
        Assert.AreEqual("Tattoo of the Tukohama Shaman", item.BaseType);
        Assert.AreEqual(1, item.StackSize, "the free-text line after the stack size must not hide it");
        Assert.AreEqual(10, item.MaxStackSize);
        Assert.AreEqual("Regenerate #% of Life per second", item.Modifiers.Single().Pattern);
        Assert.IsFalse(item.Modifiers.Any(m => m.Text.StartsWith("Stack Size", StringComparison.Ordinal)), "properties are not modifiers");
        CollectionAssert.Contains(item.UnparsedLines.ToList(), "Replaces one Small Strength Passive Skill");
        Assert.IsTrue(Games.Poe1.SupportedCategories.Contains(item.Category));
        Assert.IsTrue(Games.Poe1.BulkPricedCategories.Contains(item.Category), "tattoos are priced on the currency exchange");
    }

    [TestMethod]
    public void RunegraftParsesAsBulkPricedRunegraftWithItsStackSize()
    {
        var item = Fixture.Parse("poe1/runegraft-of-the-bound.txt", GameId.Poe1);

        Assert.AreEqual(ItemCategory.Runegraft, item.Category);
        Assert.AreEqual(ItemRarity.Currency, item.Rarity);
        Assert.AreEqual("Runegraft of the Bound", item.BaseType);
        Assert.AreEqual(4, item.StackSize);
        Assert.AreEqual(10, item.MaxStackSize);
        Assert.AreEqual(2, item.Modifiers.Count, "multi-line usage text is a description, not modifiers");
        CollectionAssert.Contains(item.UnparsedLines.ToList(), "Replaces one Mastery Passive Skill");
        Assert.IsTrue(Games.Poe1.SupportedCategories.Contains(item.Category));
        Assert.IsTrue(Games.Poe1.BulkPricedCategories.Contains(item.Category), "runegrafts are priced on the currency exchange");
    }

    [TestMethod]
    [DataRow("Tattoo of the Tukohama Shaman", ItemCategory.Tattoo)]
    [DataRow("Journey Tattoo of the Body", ItemCategory.Tattoo)]
    [DataRow("Loyalty Tattoo of Ikiaho", ItemCategory.Tattoo)]
    [DataRow("Runegraft of the Bound", ItemCategory.Runegraft)]
    [DataRow("Runegraft of Rotblood", ItemCategory.Runegraft)]
    [DataRow("Iron Rune", ItemCategory.Rune)]
    [DataRow("Chaos Orb", ItemCategory.Currency)]
    public void StackableCurrencyIsCategorisedByBase(string baseType, ItemCategory expected) =>
        Assert.AreEqual(expected, ItemTextParser.DetectCategory("Stackable Currency", baseType, ItemRarity.Currency));

    [TestMethod]
    public void TattoosAndRunegraftsAskTheirOwnExchangeOverviewFirst()
    {
        Assert.AreEqual("Tattoo", PoeNinjaMarketDataProvider.OrderedTypes(Games.Poe1, Fixture.Parse("poe1/tattoo-tukohama-shaman.txt", GameId.Poe1)).First());
        Assert.AreEqual("Runegraft", PoeNinjaMarketDataProvider.OrderedTypes(Games.Poe1, Fixture.Parse("poe1/runegraft-of-the-bound.txt", GameId.Poe1)).First());
        CollectionAssert.Contains(Games.Poe1.NinjaExchangeTypes.ToList(), "Tattoo");
        CollectionAssert.Contains(Games.Poe1.NinjaExchangeTypes.ToList(), "Runegraft");
    }

    [TestMethod]
    [DataRow("poe1/tattoo-tukohama-shaman.txt", "Tattoo", "Tattoo of the Tukohama Shaman")]
    [DataRow("poe1/runegraft-of-the-bound.txt", "Runegraft", "Runegraft of the Bound")]
    public async Task BulkPriceIsFoundWithOneOverviewRequest(string fixture, string type, string name)
    {
        using var paths = new TempPaths();
        var settings = new SettingsService(paths, NullLogger<SettingsService>.Instance);
        await settings.LoadAsync();
        var handler = new NinjaHandler(type, name);
        using var http = new HttpClient(handler);
        var provider = new PoeNinjaMarketDataProvider(http, settings, paths, TimeProvider.System, NullLogger<PoeNinjaMarketDataProvider>.Instance);

        var item = Fixture.Parse(fixture, GameId.Poe1);
        var estimate = await provider.GetBulkPriceAsync(Games.Poe1, "Test", item, "Chaos Orb", CancellationToken.None);

        Assert.IsNotNull(estimate);
        Assert.AreEqual(2.5m, estimate.Median);
        Assert.AreEqual("Chaos Orb", estimate.ValuationCurrency);
        Assert.AreEqual(EstimateConfidence.Medium, estimate.Confidence);
        CollectionAssert.AreEqual(new[] { "Currency", type }, handler.Types, "rates, then the item's own overview: no category walk");
    }

    /// <summary>poe.ninja exchange overview stand-in: the item is listed only under its own type.</summary>
    private sealed class NinjaHandler(string type, string name) : HttpMessageHandler
    {
        public List<string> Types { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var query = request.RequestUri!.Query;
            var requested = Uri.UnescapeDataString(query[(query.IndexOf("type=", StringComparison.Ordinal) + 5)..]);
            lock (Types)
            {
                Types.Add(requested);
            }

            var json = requested == type
                ? $$"""{"core":{"primary":"chaos","items":[{"id":"chaos","name":"Chaos Orb"},{"id":"item","name":"{{name}}"}]},"lines":[{"id":"item","primaryValue":2.5,"volumePrimaryValue":120}]}"""
                : """{"core":{"primary":"chaos","items":[{"id":"chaos","name":"Chaos Orb"}]},"lines":[]}""";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") });
        }
    }
}
