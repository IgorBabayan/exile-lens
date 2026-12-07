using System.Net;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using ExileLens.Application.Pricing;
using ExileLens.Application.Reporting;
using ExileLens.Application.Settings;
using ExileLens.Core.Economy;
using ExileLens.Core.Items;
using ExileLens.Core.Rewards;
using ExileLens.Core.Trade;
using ExileLens.Infrastructure.Reporting;
using Microsoft.Extensions.Logging.Abstractions;

namespace ExileLens.Tests;

/// <summary>Records what <see cref="PriceCheckService"/> hands to the reporter.</summary>
internal sealed class RecordingFailureReporter : IFailedPriceCheckReporter
{
    public List<(PriceCheckSession Session, PriceCheckResult Result)> Calls { get; } = [];

    public void Report(PriceCheckSession session, PriceCheckResult result) => Calls.Add((session, result));
}

[TestClass]
public sealed class FailedPriceCheckReportTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);

    // ---------- classification ----------

    [TestMethod]
    public void MarketOutageIsReportable() =>
        Assert.AreEqual(FailedPriceCheckReason.MarketUnavailable, FailedPriceCheckReporter.Classify(Failed(PriceCheckFailure.MarketUnavailable)));

    [TestMethod]
    public void RateLimitIsNotReportable() =>
        Assert.IsNull(FailedPriceCheckReporter.Classify(Failed(PriceCheckFailure.RateLimited)));

    [TestMethod]
    public void SearchWithoutAPriceIsReportableAsNoListings()
    {
        Assert.AreEqual(FailedPriceCheckReason.NoListings, FailedPriceCheckReporter.Classify(Result(Unpriced(0))));
        Assert.AreEqual(FailedPriceCheckReason.NoListings, FailedPriceCheckReporter.Classify(Result(Unpriced(3))),
            "listings that could not be valued are reported too");
    }

    [TestMethod]
    public void PricedResultIsNotReportable() =>
        Assert.IsNull(FailedPriceCheckReporter.Classify(Result(Priced())));

    [TestMethod]
    public void OnlyFailuresLackMarketData()
    {
        Assert.IsTrue(Result(Priced()).HasMarketData);
        Assert.IsTrue(Result(Unpriced(0)).HasMarketData, "an empty search still has a source and an age");
        Assert.IsFalse(Failed(PriceCheckFailure.MarketUnavailable).HasMarketData);
        Assert.IsFalse(Failed(PriceCheckFailure.RateLimited).HasMarketData);
    }

    // ---------- settings ----------

    [TestMethod]
    public void ReportingIsOffByDefaultAndUsesTheBuiltInEndpoint()
    {
        var settings = new AppSettings();
        Assert.IsFalse(settings.Reporting.SendFailedPriceChecks);
        Assert.AreEqual(new Uri(ReportingSettings.DefaultEndpointUrl), settings.Reporting.ResolveEndpoint());
    }

    [TestMethod]
    [DataRow("https://example.com/hook", "https://example.com/hook")]
    [DataRow("  https://example.com/hook  ", "https://example.com/hook")]
    [DataRow("", ReportingSettings.DefaultEndpointUrl)]
    [DataRow("http://example.com/hook", null)]
    [DataRow("not a url", null)]
    public void EndpointMustBeAbsoluteHttps(string configured, string? expected)
    {
        var reporting = new ReportingSettings { EndpointUrl = configured };
        Assert.AreEqual(expected is null ? null : new Uri(expected), reporting.ResolveEndpoint());
    }

    [TestMethod]
    public async Task ReportingSettingsSurviveASaveAndReload()
    {
        using var paths = new TempPaths();
        var settings = new SettingsService(paths, NullLogger<SettingsService>.Instance);
        await settings.LoadAsync();
        settings.Update(s =>
        {
            s.Reporting.SendFailedPriceChecks = true;
            s.Reporting.EndpointUrl = "https://example.com/hook";
        });
        await settings.FlushAsync();

        var reloaded = new SettingsService(paths, NullLogger<SettingsService>.Instance);
        await reloaded.LoadAsync();
        Assert.IsTrue(reloaded.Current.Reporting.SendFailedPriceChecks);
        Assert.AreEqual("https://example.com/hook", reloaded.Current.Reporting.EndpointUrl);
    }

    [TestMethod]
    public void SettingsPageHasTheOptInSwitch()
    {
        var view = XDocument.Load(Path.Combine(AppContext.BaseDirectory, "Views", "SettingsView.axaml"));
        Assert.IsTrue(view.Descendants().Any(e => e.Name.LocalName == "ToggleSwitch"
                && (string?)e.Attribute("IsChecked") == "{Binding SendFailedPriceChecks}"),
            "reporting is opt-in from the settings page");
    }

    // ---------- reporter ----------

    [TestMethod]
    public async Task DisabledReporterSendsNothing()
    {
        var (reporter, sender, _, paths) = await CreateAsync(enabled: false);
        using (paths)
        {
            reporter.Report(Session("item a"), Failed(PriceCheckFailure.MarketUnavailable));

            await reporter.CompleteAsync();
            Assert.IsNull(reporter.Pump, "no background loop is started while reporting is off");
            Assert.AreEqual(0, sender.Sent.Count);
        }
    }

    [TestMethod]
    public async Task ReportCarriesTheItemAndIsSentToTheEndpoint()
    {
        var (reporter, sender, _, paths) = await CreateAsync(endpoint: "https://example.com/hook");
        using (paths)
        {
            var session = Session("Rarity: Rare\nGale Loop\nRuby Ring", enabledFilters: 2, disabledFilters: 1);
            reporter.Report(session, Result(Unpriced(3)));

            await reporter.CompleteAsync();
            var (endpoint, report) = sender.Sent.Single();
            Assert.AreEqual(new Uri("https://example.com/hook"), endpoint);
            Assert.AreEqual(FailedPriceCheckReason.NoListings, report.Reason);
            Assert.AreEqual(GameId.Poe2, report.Game);
            Assert.AreEqual("Test", report.League);
            Assert.AreEqual("Gale Loop", report.ItemName);
            Assert.AreEqual(session.Item.RawText, report.ItemText);
            Assert.AreEqual(3, report.MatchingListings);
            Assert.AreEqual(2, report.EnabledFilters);
            Assert.AreEqual(Start, report.OccurredAt);
        }
    }

    [TestMethod]
    public async Task SameItemIsReportedOncePerReason()
    {
        var (reporter, sender, _, paths) = await CreateAsync();
        using (paths)
        {
            var session = Session("item a");
            reporter.Report(session, Result(Unpriced(0)));
            reporter.Report(session, Result(Unpriced(0))); // refresh
            reporter.Report(Session("item a"), Result(Unpriced(0))); // checked again
            reporter.Report(session, Failed(PriceCheckFailure.MarketUnavailable)); // a different problem

            await reporter.CompleteAsync();
            CollectionAssert.AreEqual(
                new[] { FailedPriceCheckReason.NoListings, FailedPriceCheckReason.MarketUnavailable },
                sender.Sent.Select(s => s.Report.Reason).ToArray());
        }
    }

    [TestMethod]
    public async Task ReportsAreCappedPerHour()
    {
        var (reporter, sender, time, paths) = await CreateAsync();
        using (paths)
        {
            for (var i = 0; i <= FailedPriceCheckReporter.MaxReportsPerHour; i++)
            {
                reporter.Report(Session($"item {i}"), Result(Unpriced(0)));
                await sender.WaitForAsync(Math.Min(i + 1, FailedPriceCheckReporter.MaxReportsPerHour));
            }

            time.Advance(TimeSpan.FromMinutes(59));
            reporter.Report(Session("item late"), Result(Unpriced(0)));
            time.Advance(TimeSpan.FromMinutes(1));
            reporter.Report(Session("item next hour"), Result(Unpriced(0)));

            await reporter.CompleteAsync();
            Assert.AreEqual(FailedPriceCheckReporter.MaxReportsPerHour + 1, sender.Sent.Count);
            Assert.AreEqual("item next hour", sender.Sent[^1].Report.ItemText);
        }
    }

    [TestMethod]
    public async Task ItemDroppedByTheCapIsReportedLater()
    {
        var (reporter, sender, time, paths) = await CreateAsync();
        using (paths)
        {
            for (var i = 0; i < FailedPriceCheckReporter.MaxReportsPerHour; i++)
            {
                reporter.Report(Session($"item {i}"), Result(Unpriced(0)));
            }

            reporter.Report(Session("item capped"), Result(Unpriced(0)));
            await sender.WaitForAsync(FailedPriceCheckReporter.MaxReportsPerHour);
            time.Advance(TimeSpan.FromHours(1));
            reporter.Report(Session("item capped"), Result(Unpriced(0)));

            await reporter.CompleteAsync();
            Assert.AreEqual(1, sender.Sent.Count(s => s.Report.ItemText == "item capped"));
        }
    }

    [TestMethod]
    public async Task ItemDroppedByAFullQueueIsReportedLater()
    {
        var (reporter, sender, time, paths) = await CreateAsync();
        using (paths)
        {
            sender.Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            // The first send is held by the gate, the next ones fill the queue; one more does not fit.
            for (var i = 0; i < FailedPriceCheckReporter.MaxReportsPerHour; i++)
            {
                reporter.Report(Session($"item {i}"), Result(Unpriced(0)));
            }

            await sender.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10)); // item 0 left the queue
            time.Advance(TimeSpan.FromHours(1));
            reporter.Report(Session("item stalled 1"), Result(Unpriced(0)));
            reporter.Report(Session("item stalled 2"), Result(Unpriced(0)));
            sender.Gate.SetResult();
            await sender.WaitForAsync(FailedPriceCheckReporter.MaxReportsPerHour + 1);
            reporter.Report(Session("item stalled 2"), Result(Unpriced(0)));

            await reporter.CompleteAsync();
            Assert.AreEqual(1, sender.Sent.Count(s => s.Report.ItemText == "item stalled 2"), "a dropped report is not remembered as sent");
        }
    }

    [TestMethod]
    public async Task InvalidEndpointSendsNothing()
    {
        var (reporter, sender, _, paths) = await CreateAsync(endpoint: "http://example.com/plain-http");
        using (paths)
        {
            reporter.Report(Session("item a"), Failed(PriceCheckFailure.MarketUnavailable));

            await reporter.CompleteAsync();
            Assert.AreEqual(0, sender.Sent.Count);
        }
    }

    [TestMethod]
    public async Task OversizedItemTextIsTruncated()
    {
        var (reporter, sender, _, paths) = await CreateAsync();
        using (paths)
        {
            reporter.Report(Session(new string('x', FailedPriceCheckReporter.MaxItemTextLength + 100)), Result(Unpriced(0)));

            await reporter.CompleteAsync();
            Assert.AreEqual(FailedPriceCheckReporter.MaxItemTextLength, sender.Sent.Single().Report.ItemText.Length);
        }
    }

    [TestMethod]
    public async Task SendFailureDoesNotStopLaterReports()
    {
        var (reporter, sender, _, paths) = await CreateAsync();
        using (paths)
        {
            sender.FailNext = true;
            reporter.Report(Session("item a"), Result(Unpriced(0)));
            reporter.Report(Session("item b"), Result(Unpriced(0)));

            await reporter.CompleteAsync();
            Assert.AreEqual("item b", sender.Sent.Single().Report.ItemText);
        }
    }

    [TestMethod]
    public async Task ReportDoesNotWaitForTheSend()
    {
        var (reporter, sender, _, paths) = await CreateAsync();
        using (paths)
        {
            sender.Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            reporter.Report(Session("item a"), Result(Unpriced(0))); // returns although the send is held

            Assert.IsNotNull(reporter.Pump);
            Assert.IsFalse(reporter.Pump.IsCompleted);
            sender.Gate.SetResult();
            await reporter.CompleteAsync();
            Assert.AreEqual(1, sender.Sent.Count);
        }
    }

    // ---------- HTTP sender ----------

    [TestMethod]
    public void PayloadIsFlatAndFormatsTheMail()
    {
        var report = new FailedPriceCheckReport(FailedPriceCheckReason.MarketUnavailable, GameId.Poe1, "Settlers", "Headhunter",
            "Rarity: Unique\nHeadhunter\nLeather Belt", "Market data is unavailable right now.", 0, 4, Start);

        var payload = HttpFailedPriceCheckSender.BuildPayload(report);

        Assert.AreEqual("Exile Lens: market data unavailable - Headhunter", (string?)payload["_subject"]);
        Assert.AreEqual("table", (string?)payload["_template"]);
        Assert.AreEqual("market data unavailable", (string?)payload["reason"]);
        Assert.AreEqual("Poe1", (string?)payload["game"]);
        Assert.AreEqual("Settlers", (string?)payload["league"]);
        Assert.AreEqual("Headhunter", (string?)payload["item"]);
        Assert.AreEqual(report.ItemText, (string?)payload["itemText"]);
        Assert.AreEqual("Market data is unavailable right now.", (string?)payload["error"]);
        Assert.AreEqual("4", (string?)payload["enabledFilters"]);
        Assert.AreEqual("2026-12-06 12:00:00Z", (string?)payload["occurredAt"]);
        Assert.IsTrue(payload.All(p => p.Value is JsonValue), "form-to-email services take flat string fields");
    }

    [TestMethod]
    public async Task SenderPostsJsonToTheEndpoint()
    {
        var handler = new CapturingHandler(HttpStatusCode.OK);
        using var http = new HttpClient(handler);
        var sender = new HttpFailedPriceCheckSender(http);

        await sender.SendAsync(new Uri("https://example.com/hook"), Report("item a"), CancellationToken.None);

        Assert.AreEqual(HttpMethod.Post, handler.Method);
        Assert.AreEqual(new Uri("https://example.com/hook"), handler.Uri);
        Assert.AreEqual("application/json", handler.ContentType);
        Assert.AreEqual("item a", (string?)JsonNode.Parse(handler.Body!)!["itemText"]);
    }

    [TestMethod]
    public async Task SenderThrowsOnAnErrorStatus()
    {
        using var http = new HttpClient(new CapturingHandler(HttpStatusCode.InternalServerError));
        var sender = new HttpFailedPriceCheckSender(http);

        var threw = false;
        try
        {
            await sender.SendAsync(new Uri("https://example.com/hook"), Report("item a"), CancellationToken.None);
        }
        catch (HttpRequestException)
        {
            threw = true;
        }

        Assert.IsTrue(threw, "the reporter logs failed sends");
    }

    // ---------- helpers ----------

    private static async Task<(FailedPriceCheckReporter Reporter, RecordingSender Sender, ManualTimeProvider Time, TempPaths Paths)> CreateAsync(
        bool enabled = true, string? endpoint = "https://example.com/hook")
    {
        var paths = new TempPaths();
        var settings = new SettingsService(paths, NullLogger<SettingsService>.Instance);
        await settings.LoadAsync();
        settings.Update(s =>
        {
            s.Reporting.SendFailedPriceChecks = enabled;
            s.Reporting.EndpointUrl = endpoint;
        });
        var sender = new RecordingSender();
        var time = new ManualTimeProvider(Start);
        var reporter = new FailedPriceCheckReporter(settings, sender, time, NullLogger<FailedPriceCheckReporter>.Instance);
        return (reporter, sender, time, paths);
    }

    private static PriceCheckSession Session(string rawText, int enabledFilters = 0, int disabledFilters = 0)
    {
        var lines = rawText.Split('\n');
        var item = new ParsedItem
        {
            Game = GameId.Poe2,
            RawText = rawText,
            Name = lines.Length > 2 ? lines[1] : null,
            BaseType = lines[^1],
        };
        var filters = Enumerable.Range(0, enabledFilters + disabledFilters)
            .Select(i => new SearchFilter { Key = $"f{i}", Kind = FilterKind.Stat, Label = $"Filter {i}", Enabled = i < enabledFilters })
            .ToList();
        return new PriceCheckSession { Item = item, Game = Games.Poe2, League = "Test", Filters = filters, ValuationCurrency = "Exalted Orb" };
    }

    private static PriceEstimate Priced() =>
        new("Exalted Orb", 1, 2, 1, 3, 10, 10, EstimateConfidence.High, Start, true, "Official trade");

    private static PriceEstimate Unpriced(int listings) => PriceEstimate.Unavailable("Exalted Orb", "Official trade", Start, listings);

    private static PriceCheckResult Result(PriceEstimate estimate) =>
        new(estimate, [], null, new RewardSummary(null, null, null, null), null, false, TimeSpan.Zero);

    private static PriceCheckResult Failed(PriceCheckFailure failure) =>
        new(Unpriced(0), [], null, new RewardSummary(null, null, null, null), "failed", false, TimeSpan.Zero, null, failure);

    private static FailedPriceCheckReport Report(string text) =>
        new(FailedPriceCheckReason.NoListings, GameId.Poe2, "Test", "Item", text, null, 0, 0, Start);

    private sealed class RecordingSender : IFailedPriceCheckSender
    {
        private readonly Lock _gate = new();

        public List<(Uri Endpoint, FailedPriceCheckReport Report)> Sent { get; } = [];

        public bool FailNext { get; set; }

        public TaskCompletionSource? Gate { get; set; }

        /// <summary>Completed when the first send starts.</summary>
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task SendAsync(Uri endpoint, FailedPriceCheckReport report, CancellationToken cancellationToken)
        {
            Entered.TrySetResult();
            if (Gate is { } gate)
            {
                await gate.Task.WaitAsync(cancellationToken);
            }

            lock (_gate)
            {
                if (FailNext)
                {
                    FailNext = false;
                    throw new HttpRequestException("endpoint down");
                }

                Sent.Add((endpoint, report));
            }
        }

        /// <summary>Waits until <paramref name="count"/> reports were sent (the loop runs on the thread pool).</summary>
        public async Task WaitForAsync(int count)
        {
            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (true)
            {
                lock (_gate)
                {
                    if (Sent.Count >= count)
                    {
                        return;
                    }
                }

                if (DateTime.UtcNow > deadline)
                {
                    Assert.Fail($"only {Sent.Count} of {count} reports were sent");
                }

                await Task.Delay(5);
            }
        }
    }

    private sealed class CapturingHandler(HttpStatusCode status) : HttpMessageHandler
    {
        public HttpMethod? Method { get; private set; }
        public Uri? Uri { get; private set; }
        public string? ContentType { get; private set; }
        public string? Body { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Method = request.Method;
            Uri = request.RequestUri;
            ContentType = request.Content?.Headers.ContentType?.MediaType;
            Body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(status);
        }
    }
}
