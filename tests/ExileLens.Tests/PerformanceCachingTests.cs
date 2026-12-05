using System.Collections.Specialized;
using System.Net;
using System.Text;
using ExileLens.App.ViewModels;
using ExileLens.Application.History;
using ExileLens.Application.Settings;
using ExileLens.Core.Items;
using ExileLens.Infrastructure.Market;
using Microsoft.Extensions.Logging.Abstractions;

namespace ExileLens.Tests;

/// <summary>Hot-path caching and bulk-update behaviour: work is done once per data change, not once per check.</summary>
[TestClass]
public sealed class PerformanceCachingTests
{
    [TestMethod]
    public async Task CurrencyRatesAreBuiltOncePerDataRefresh()
    {
        using var paths = new TempPaths();
        var settings = new SettingsService(paths, NullLogger<SettingsService>.Instance);
        await settings.LoadAsync();
        using var http = new HttpClient(new TattooNinjaHandler());
        var provider = new PoeNinjaMarketDataProvider(http, settings, paths, TimeProvider.System, NullLogger<PoeNinjaMarketDataProvider>.Instance);

        var first = await provider.GetCurrencyRatesAsync(Games.Poe1, "Test", CancellationToken.None);
        var second = await provider.GetCurrencyRatesAsync(Games.Poe1, "Test", CancellationToken.None);

        Assert.AreSame(first, second, "unchanged overviews: the frozen rate table is reused, not rebuilt per check");
        Assert.IsFalse(first.TryGetValue("Tattoo of the Tukohama Shaman", out _), "the tattoo overview is not downloaded yet");

        // A bulk check downloads the tattoo overview: the rates now include it.
        var item = Fixture.Parse("poe1/tattoo-tukohama-shaman.txt", GameId.Poe1);
        var estimate = await provider.GetBulkPriceAsync(Games.Poe1, "Test", item, "Chaos Orb", CancellationToken.None);
        var third = await provider.GetCurrencyRatesAsync(Games.Poe1, "Test", CancellationToken.None);

        Assert.IsNotNull(estimate);
        Assert.AreEqual(2.5m, estimate.Median);
        Assert.AreNotSame(first, third, "a newly downloaded category rebuilds the rates");
        Assert.IsTrue(third.TryGetValue("Tattoo of the Tukohama Shaman", out var value));
        Assert.AreEqual(2.5m, value);
        Assert.AreSame(third, await provider.GetCurrencyRatesAsync(Games.Poe1, "Test", CancellationToken.None));
    }

    [TestMethod]
    public void ExchangeOverviewLookupIsCaseInsensitiveAndKeepsTheFirstListedLine()
    {
        var overview = new PoeNinjaMarketDataProvider.ExchangeOverview("chaos", "Chaos Orb",
        [
            new PoeNinjaMarketDataProvider.ExchangeLine("a", "Divine Orb", 150m, 10m),
            new PoeNinjaMarketDataProvider.ExchangeLine("b", "divine orb", 99m, 10m, "https://web.poecdn.com/second.png"),
            new PoeNinjaMarketDataProvider.ExchangeLine("c", "DIVINE ORB", 1m, 10m, "https://web.poecdn.com/third.png"),
        ], DateTimeOffset.UnixEpoch);

        Assert.AreEqual("a", overview.Find("DiViNe OrB")?.Id, "first line with the name, as the old linear scan returned");
        Assert.AreEqual("https://web.poecdn.com/second.png", overview.FindIcon("Divine Orb"), "first line that has art");
        Assert.IsNull(overview.Find("Chaos Orb"));
        Assert.IsNull(overview.FindIcon("Chaos Orb"));

        // A 304 refresh copies the overview with a new timestamp: the copy answers the same.
        var refreshed = overview with { FetchedAt = DateTimeOffset.UnixEpoch.AddMinutes(10) };
        Assert.AreEqual("a", refreshed.Find("divine orb")?.Id);
    }

    [TestMethod]
    public async Task RecentChecksCopyOnlyTheNewestEntries()
    {
        using var paths = new TempPaths();
        var settings = new SettingsService(paths, NullLogger<SettingsService>.Instance);
        await settings.LoadAsync();
        var history = new HistoryService(settings, paths, NullLogger<HistoryService>.Instance);
        await using (history)
        {
            for (var i = 0; i < 8; i++)
            {
                history.Add(new PriceCheckHistoryEntry { ItemName = $"Item {i}" });
                history.Add(new MapCheckHistoryEntry { MapName = $"Map {i}" });
            }

            CollectionAssert.AreEqual(new[] { "Item 7", "Item 6", "Item 5" }, history.RecentPriceChecks(3).Select(p => p.ItemName).ToList());
            CollectionAssert.AreEqual(new[] { "Map 7", "Map 6" }, history.RecentMapChecks(2).Select(m => m.MapName).ToList());
            Assert.AreEqual(8, history.RecentPriceChecks(50).Count, "more than stored: everything, newest first");
            Assert.AreEqual("Item 7", history.RecentPriceChecks(50)[0].ItemName);
            Assert.AreEqual(0, history.RecentPriceChecks(0).Count);
            Assert.AreEqual(0, history.RecentMapChecks(-1).Count);
        }
    }

    [TestMethod]
    public async Task LoadedHistoryIsCutToTheCurrentLimit()
    {
        using var paths = new TempPaths();
        var settings = new SettingsService(paths, NullLogger<SettingsService>.Instance);
        await settings.LoadAsync();
        settings.Update(s =>
        {
            s.History.MaxPriceChecks = 50;
            s.History.MaxMapChecks = 50;
        });

        var writer = new HistoryService(settings, paths, NullLogger<HistoryService>.Instance);
        await using (writer)
        {
            for (var i = 0; i < 15; i++)
            {
                writer.Add(new PriceCheckHistoryEntry { ItemName = $"Item {i}" });
                writer.Add(new MapCheckHistoryEntry { MapName = $"Map {i}" });
            }

            await writer.FlushAsync();
        }

        settings.Update(s =>
        {
            s.History.MaxPriceChecks = 10;
            s.History.MaxMapChecks = 12;
        });

        var reader = new HistoryService(settings, paths, NullLogger<HistoryService>.Instance);
        await using (reader)
        {
            await reader.LoadAsync();

            Assert.AreEqual(10, reader.PriceChecks.Count, "a lowered limit applies on load, not only after the next check");
            Assert.AreEqual(12, reader.MapChecks.Count);
            Assert.AreEqual("Item 14", reader.PriceChecks[0].ItemName, "the newest entries are kept");
            Assert.AreEqual("Item 5", reader.PriceChecks[^1].ItemName);
        }
    }

    [TestMethod]
    public void ReplaceAllRaisesOneResetForTheWholeList()
    {
        var list = new BulkObservableCollection<int> { 1, 2 };
        var events = new List<NotifyCollectionChangedAction>();
        var counts = 0;
        list.CollectionChanged += (_, e) => events.Add(e.Action);
        ((System.ComponentModel.INotifyPropertyChanged)list).PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(list.Count))
            {
                counts++;
            }
        };

        list.ReplaceAll(Enumerable.Range(10, 1000));

        CollectionAssert.AreEqual(new[] { NotifyCollectionChangedAction.Reset }, events, "one notification instead of one per row");
        Assert.AreEqual(1, counts);
        Assert.AreEqual(1000, list.Count);
        Assert.AreEqual(10, list[0]);
        Assert.AreEqual(1009, list[^1]);

        list.ReplaceAll([]);
        Assert.AreEqual(0, list.Count);
        Assert.AreEqual(2, events.Count, "emptying a filled list notifies");

        list.ReplaceAll([]);
        Assert.AreEqual(2, events.Count, "empty to empty: nothing changed, nothing raised");
    }

    /// <summary>poe.ninja stand-in: a currency overview with one rate, and a tattoo overview listing one tattoo.</summary>
    private sealed class TattooNinjaHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var query = request.RequestUri!.Query;
            var type = Uri.UnescapeDataString(query[(query.IndexOf("type=", StringComparison.Ordinal) + 5)..]);
            var json = type switch
            {
                "Currency" => """{"core":{"primary":"chaos","items":[{"id":"chaos","name":"Chaos Orb"},{"id":"divine","name":"Divine Orb"}]},"lines":[{"id":"divine","primaryValue":150,"volumePrimaryValue":5000}]}""",
                "Tattoo" => """{"core":{"primary":"chaos","items":[{"id":"chaos","name":"Chaos Orb"},{"id":"tattoo","name":"Tattoo of the Tukohama Shaman"}]},"lines":[{"id":"tattoo","primaryValue":2.5,"volumePrimaryValue":120}]}""",
                _ => """{"core":{"primary":"chaos","items":[{"id":"chaos","name":"Chaos Orb"}]},"lines":[]}""",
            };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") });
        }
    }
}
