using System.Net;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using ExileLens.Application.Settings;
using ExileLens.Core.Economy;
using ExileLens.Core.Items;
using ExileLens.Infrastructure.Market;
using Microsoft.Extensions.Logging.Abstractions;

namespace ExileLens.Tests;

/// <summary>poe.ninja price movement (sparklines) of exchange- and stash-priced items, shown in the price-check overlay.</summary>
[TestClass]
public sealed class PriceTrendTests
{
    private static readonly XNamespace Avalonia = "https://github.com/avaloniaui";

    [TestMethod]
    public void TrendKeepsTheDailyChangesAndTheTotal()
    {
        var trend = PriceTrend.FromSparkline(-5.97, new double?[] { 0, -35.77, -5.92, 47.26, -27.08, -18.39, -5.97 });

        Assert.IsNotNull(trend);
        Assert.AreEqual(7, trend.Days);
        Assert.AreEqual(47.26, trend.Points[3]);
        Assert.AreEqual(-5.97, trend.TotalChangePercent);
        Assert.AreEqual(TrendDirection.Down, trend.Direction);
        Assert.AreEqual("−6%", trend.ChangeText, "one decimal below 10%: 5.97 rounds to 6");
    }

    [TestMethod]
    public void MissingDaysRepeatThePreviousDayAndLeadingGapsAreDropped()
    {
        var trend = PriceTrend.FromSparkline(null, new double?[] { null, null, 1, null, double.NaN, 4 });

        Assert.IsNotNull(trend);
        CollectionAssert.AreEqual(new[] { 1d, 1d, 1d, 4d }, trend.Points.ToArray());
        Assert.AreEqual(4d, trend.TotalChangePercent, "no total: the last day's change");
    }

    [TestMethod]
    public void FewerThanTwoKnownDaysIsNoTrend()
    {
        Assert.IsNull(PriceTrend.FromSparkline(3, new double?[] { null, null, 3 }));
        Assert.IsNull(PriceTrend.FromSparkline(3, ReadOnlySpan<double?>.Empty));
    }

    [TestMethod]
    [DataRow(12.34, TrendDirection.Up, "+12%")]
    [DataRow(8.11, TrendDirection.Up, "+8.1%")]
    [DataRow(2, TrendDirection.Up, "+2%")]
    [DataRow(1.99, TrendDirection.Flat, "+2%")]
    [DataRow(-1.5, TrendDirection.Flat, "−1.5%")]
    [DataRow(-2, TrendDirection.Down, "−2%")]
    [DataRow(0.02, TrendDirection.Flat, "0%")]
    public void DirectionUsesTheFlatBandAndTheTextIsSigned(double total, TrendDirection direction, string text)
    {
        var trend = PriceTrend.FromSparkline(total, new double?[] { 0, total })!;

        Assert.AreEqual(direction, trend.Direction);
        Assert.AreEqual(text, trend.ChangeText);
    }

    [TestMethod]
    public void ProjectionPutsTheHighestPriceAtTheTop()
    {
        var trend = PriceTrend.FromSparkline(null, new double?[] { 0, 10, -10 })!;

        var points = trend.Project(100, 20);

        CollectionAssert.AreEqual(new[] { (0d, 10d), (50d, 0d), (100d, 20d) }, points);
    }

    [TestMethod]
    public void FlatSeriesIsDrawnThroughTheMiddle()
    {
        var points = PriceTrend.FromSparkline(0, new double?[] { 5, 5, 5 })!.Project(60, 18);

        Assert.IsTrue(points.All(p => p.Y == 9d));
        Assert.AreEqual(60d, points[^1].X);
    }

    [TestMethod]
    public void ExchangeOverviewLinesCarryTheirSparkline()
    {
        using var doc = JsonDocument.Parse("""
            {"core":{"primary":"chaos","items":[{"id":"chaos","name":"Chaos Orb"},{"id":"divine","name":"Divine Orb"},{"id":"blessed","name":"Blessed Orb"}]},
             "lines":[
               {"id":"divine","primaryValue":180,"volumePrimaryValue":5000,"sparkline":{"totalChange":8.11,"data":[10.3,12.35,9.09,6.15,6.98,8.07,8.11]}},
               {"id":"blessed","primaryValue":2.08,"volumePrimaryValue":416,"sparkline":{"totalChange":null,"data":[]}}
             ]}
            """);

        var overview = PoeNinjaMarketDataProvider.ParseOverview(doc.RootElement, Games.Poe1, DateTimeOffset.UnixEpoch)!;

        var divine = overview.Find("Divine Orb")!;
        Assert.IsNotNull(divine.Trend);
        Assert.AreEqual(8.11, divine.Trend.TotalChangePercent);
        Assert.AreEqual(7, divine.Trend.Days);
        Assert.IsNull(overview.Find("Blessed Orb")!.Trend, "an empty sparkline is no trend");
    }

    [TestMethod]
    public void StashLinesFallBackToTheLowConfidenceSparkline()
    {
        using var doc = JsonDocument.Parse("""
            {"lines":[
              {"name":"Ancient Wombgift","levelRequired":84,"chaosValue":12,"listingCount":5332,
               "sparkline":{"data":[],"totalChange":0},"lowConfidenceSparkline":{"data":[0,-3,-6],"totalChange":-6}},
              {"name":"Ancient Wombgift","levelRequired":75,"chaosValue":8,"listingCount":40,"sparkline":{"data":[0,null,5],"totalChange":5}},
              {"name":"Ancient Wombgift","levelRequired":68,"chaosValue":6,"listingCount":40,"sparkline":"broken"}
            ]}
            """);

        var lines = PoeNinjaMarketDataProvider.ParseStashLines(doc.RootElement);

        Assert.AreEqual(-6d, lines[0].Trend!.TotalChangePercent);
        CollectionAssert.AreEqual(new[] { 0d, 0d, 5d }, lines[1].Trend!.Points.ToArray());
        Assert.IsNull(lines[2].Trend);
    }

    [TestMethod]
    public async Task BulkEstimateCarriesTheTrendWithoutExtraRequests()
    {
        using var paths = new TempPaths();
        var settings = new SettingsService(paths, NullLogger<SettingsService>.Instance);
        await settings.LoadAsync();
        var handler = new NinjaHandler();
        using var http = new HttpClient(handler);
        var provider = new PoeNinjaMarketDataProvider(http, settings, paths, TimeProvider.System, NullLogger<PoeNinjaMarketDataProvider>.Instance);

        var item = Fixture.Parse("poe1/tattoo-tukohama-shaman.txt", GameId.Poe1);
        var estimate = await provider.GetBulkPriceAsync(Games.Poe1, "Test", item, "Chaos Orb", CancellationToken.None);

        Assert.IsNotNull(estimate?.Trend);
        Assert.AreEqual(-12.5, estimate.Trend.TotalChangePercent);
        Assert.AreEqual(TrendDirection.Down, estimate.Trend.Direction);
        CollectionAssert.AreEqual(new[] { "Currency", "Tattoo" }, handler.Types, "the sparkline comes with the overview");
    }

    [TestMethod]
    public void ListingEstimatesHaveNoTrend()
    {
        var listing = new MarketListing("a", new CurrencyAmount(5, "Chaos Orb"), 5, "seller", true, null, null);

        Assert.IsNull(ListingPriceEstimator.Estimate([listing], 1, "Chaos Orb", DateTimeOffset.UnixEpoch).Trend);
    }

    [TestMethod]
    public void OverlayShowsTheTrendUnderThePrice()
    {
        var view = XDocument.Load(Path.Combine(AppContext.BaseDirectory, "Views", "PriceCheckOverlayView.axaml"));

        var row = view.Descendants(Avalonia + "StackPanel").Single(p => (string?)p.Attribute("IsVisible") == "{Binding HasTrend}");
        var line = row.Element(Avalonia + "Polyline");
        Assert.IsNotNull(line);
        Assert.AreEqual("{Binding TrendPoints}", (string?)line.Attribute("Points"));
        Assert.AreEqual("{Binding TrendBrush}", (string?)line.Attribute("Stroke"));
        Assert.AreEqual("64", (string?)line.Attribute("Width"), "matches the view model's projection box");
        Assert.AreEqual("18", (string?)line.Attribute("Height"));
        Assert.IsTrue(row.Elements(Avalonia + "TextBlock").Any(t => (string?)t.Attribute("Text") == "{Binding TrendText}"));

        var detail = view.Descendants(Avalonia + "TextBlock").Single(t => (string?)t.Attribute("Text") == "{Binding PriceDetail}");
        Assert.AreSame(detail.Parent, row.Parent, "shown in the price card, next to the estimate's source");
    }

    [TestMethod]
    public void OverlayNeverBindsNullSparklinePoints()
    {
        // A Polyline bound to null points throws ArgumentNullException('collection') while rendering, even when its row
        // is hidden, which crashed price checks of items without a trend (e.g. a Crown of Thorns priced from listings).
        var source = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "App", "PriceCheckOverlayViewModel.cs.txt"));

        StringAssert.Contains(source, "private IList<Avalonia.Point> _trendPoints = NoTrendPoints;", "starts empty, not null");
        StringAssert.Contains(source, "private static readonly Avalonia.Point[] NoTrendPoints = [];", "one shared empty sparkline");
        StringAssert.Contains(source, "TrendPoints = NoTrendPoints;", "clearing the trend resets to the empty sparkline");
        Assert.IsFalse(source.Contains("TrendPoints = null", StringComparison.Ordinal), "never cleared to null");
        Assert.IsFalse(source.Contains("IList<Avalonia.Point>? _trendPoints", StringComparison.Ordinal), "not nullable");
    }

    /// <summary>poe.ninja stand-in: the tattoo is listed with a falling sparkline under its own overview.</summary>
    private sealed class NinjaHandler : HttpMessageHandler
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

            var json = requested == "Tattoo"
                ? """
                  {"core":{"primary":"chaos","items":[{"id":"chaos","name":"Chaos Orb"},{"id":"t","name":"Tattoo of the Tukohama Shaman"}]},
                   "lines":[{"id":"t","primaryValue":2.5,"volumePrimaryValue":120,"sparkline":{"totalChange":-12.5,"data":[0,-2,-4,-6,-8,-10,-12.5]}}]}
                  """
                : """{"core":{"primary":"chaos","items":[{"id":"chaos","name":"Chaos Orb"}]},"lines":[]}""";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") });
        }
    }
}
