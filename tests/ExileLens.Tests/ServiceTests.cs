using System.Net;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using ExileLens.Application.Games;
using ExileLens.Application.History;
using ExileLens.Application.Maps;
using ExileLens.Application.Market;
using ExileLens.Application.Pricing;
using ExileLens.Application.Reporting;
using ExileLens.Application.Settings;
using ExileLens.Application.Storage;
using ExileLens.Application.Updates;
using ExileLens.Core.Economy;
using ExileLens.Core.Items;
using ExileLens.Core.Maps;
using ExileLens.Core.Trade;
using ExileLens.Infrastructure.Http;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;

namespace ExileLens.Tests;

[TestClass]
public sealed class SettingsTests
{
    [TestMethod]
    public async Task SettingsRoundTripWithAtomicWrite()
    {
        using var paths = new TempPaths();
        var service = new SettingsService(paths, NullLogger<SettingsService>.Instance);
        await service.LoadAsync();
        service.Update(s =>
        {
            s.Appearance.Theme = ThemeMode.Dark;
            s.Poe2.League = "Rise of the Abyssal";
            s.Trade.MinimumTradeValue = 2.5m;
        });
        await service.FlushAsync();

        Assert.IsTrue(File.Exists(Path.Combine(paths.DataDirectory, "settings.json")));
        Assert.AreEqual(0, Directory.GetFiles(paths.DataDirectory, "*.tmp").Length, "no temp files left behind");

        var reloaded = new SettingsService(paths, NullLogger<SettingsService>.Instance);
        await reloaded.LoadAsync();
        Assert.AreEqual(ThemeMode.Dark, reloaded.Current.Appearance.Theme);
        Assert.AreEqual("Rise of the Abyssal", reloaded.Current.Poe2.League);
        Assert.AreEqual(2.5m, reloaded.Current.Trade.MinimumTradeValue);
        Assert.AreEqual(AppSettings.CurrentSchemaVersion, reloaded.Current.SchemaVersion);
    }

    [TestMethod]
    public void UnversionedSettingsAreMigrated()
    {
        var root = JsonNode.Parse("""{ "priceCheckHotkey": "Ctrl+Q", "appearance": { "theme": "Light" } }""")!.AsObject();
        var migrated = SettingsMigrator.Migrate(root, out var changed);

        Assert.IsTrue(changed);
        Assert.AreEqual(AppSettings.CurrentSchemaVersion, migrated["schemaVersion"]!.GetValue<int>());
        Assert.IsNull(migrated["priceCheckHotkey"]);
        Assert.AreEqual("Ctrl+Q", migrated["poe1"]!["priceCheckHotkey"]!.GetValue<string>());
        Assert.AreEqual("Ctrl+Q", migrated["poe2"]!["priceCheckHotkey"]!.GetValue<string>());
    }

    [TestMethod]
    public void StoredSessionIdIsErasedWhenMigratingToSchema2()
    {
        var root = JsonNode.Parse("""
            { "schemaVersion": 1,
              "trade": { "maxListings": 40, "sessionId": "0123456789abcdef0123456789abcdef", "AccountName": "Exile#1234", "SessionID": "x" } }
            """)!.AsObject();
        var migrated = SettingsMigrator.Migrate(root, out var changed);

        Assert.IsTrue(changed);
        Assert.AreEqual(2, migrated["schemaVersion"]!.GetValue<int>());
        var trade = migrated["trade"]!.AsObject();
        CollectionAssert.AreEqual(new[] { "maxListings" }, trade.Select(p => p.Key).ToArray(), "every spelling of the removed keys is erased");
        Assert.AreEqual(40, trade["maxListings"]!.GetValue<int>());
    }

    [TestMethod]
    public void SchemaMigrationToleratesAMissingTradeSection()
    {
        var root = JsonNode.Parse("""{ "schemaVersion": 1, "trade": null }""")!.AsObject();
        SettingsMigrator.Migrate(root, out var changed);
        Assert.IsTrue(changed);

        var current = JsonNode.Parse("""{ "schemaVersion": 2, "trade": { "sessionId": "kept-by-a-newer-schema" } }""")!.AsObject();
        SettingsMigrator.Migrate(current, out var unchanged);
        Assert.IsFalse(unchanged, "an up-to-date file is not rewritten");
    }

    [TestMethod]
    public async Task OldSettingsFileLosesItsSessionIdOnDisk()
    {
        using var paths = new TempPaths();
        var file = Path.Combine(paths.DataDirectory, "settings.json");
        await File.WriteAllTextAsync(file, """
            { "schemaVersion": 1, "trade": { "minimumTradeValue": 3, "sessionId": "0123456789abcdef0123456789abcdef", "accountName": "Exile#1234" } }
            """);
        var service = new SettingsService(paths, NullLogger<SettingsService>.Instance);
        await service.LoadAsync();
        await service.FlushAsync();

        Assert.AreEqual(3m, service.Current.Trade.MinimumTradeValue, "other settings survive");
        var saved = await File.ReadAllTextAsync(file);
        Assert.IsFalse(saved.Contains("0123456789abcdef0123456789abcdef", StringComparison.Ordinal), "the credential is not left on disk");
        Assert.IsFalse(saved.Contains("Exile#1234", StringComparison.Ordinal));
    }

    [TestMethod]
    public void RightClickClosesTheOverlayByDefault()
    {
        var appearance = new AppearanceSettings();

        Assert.IsTrue(appearance.CloseOverlayOnRightClick);
        Assert.IsTrue(appearance.ShouldCloseOnRightClick(overTextInput: false));
    }

    [TestMethod]
    public void RightClickOnATextInputKeepsTheOverlayOpen()
    {
        var appearance = new AppearanceSettings();

        Assert.IsFalse(appearance.ShouldCloseOnRightClick(overTextInput: true), "text fields keep their copy/paste menu");
    }

    [TestMethod]
    public void RightClickCloseCanBeTurnedOff()
    {
        var appearance = new AppearanceSettings { CloseOverlayOnRightClick = false };

        Assert.IsFalse(appearance.ShouldCloseOnRightClick(overTextInput: false));
        Assert.IsFalse(appearance.ShouldCloseOnRightClick(overTextInput: true));
    }

    [TestMethod]
    public async Task RightClickCloseSettingRoundTrips()
    {
        using var paths = new TempPaths();
        var service = new SettingsService(paths, NullLogger<SettingsService>.Instance);
        await service.LoadAsync();
        service.Update(s => s.Appearance.CloseOverlayOnRightClick = false);
        await service.FlushAsync();

        var reloaded = new SettingsService(paths, NullLogger<SettingsService>.Instance);
        await reloaded.LoadAsync();

        Assert.IsFalse(reloaded.Current.Appearance.CloseOverlayOnRightClick);
    }

    [TestMethod]
    public async Task OlderSettingsWithoutRightClickCloseDefaultToOn()
    {
        using var paths = new TempPaths();
        await File.WriteAllTextAsync(Path.Combine(paths.DataDirectory, "settings.json"), """
            { "schemaVersion": 1, "appearance": { "closeOverlayOnClickOutside": false } }
            """);
        var service = new SettingsService(paths, NullLogger<SettingsService>.Instance);
        await service.LoadAsync();

        Assert.IsFalse(service.Current.Appearance.CloseOverlayOnClickOutside);
        Assert.IsTrue(service.Current.Appearance.CloseOverlayOnRightClick);
    }

    [TestMethod]
    public async Task CorruptSettingsAreQuarantinedAndDefaultsLoaded()
    {
        using var paths = new TempPaths();
        var file = Path.Combine(paths.DataDirectory, "settings.json");
        await File.WriteAllTextAsync(file, "{ not json");
        var service = new SettingsService(paths, NullLogger<SettingsService>.Instance);
        await service.LoadAsync();

        Assert.AreEqual(ThemeMode.System, service.Current.Appearance.Theme);
        Assert.IsFalse(File.Exists(file));
        Assert.AreEqual(1, Directory.GetFiles(paths.DataDirectory, "settings.json.corrupt-*").Length);
    }

    [TestMethod]
    public async Task DebouncedSaverCoalescesBursts()
    {
        var saves = 0;
        await using var saver = new DebouncedSaver(_ => { Interlocked.Increment(ref saves); return Task.CompletedTask; }, TimeSpan.FromMilliseconds(50));
        for (var i = 0; i < 20; i++)
        {
            saver.Request();
        }

        await saver.FlushAsync();
        await Task.Delay(120);
        Assert.AreEqual(1, saves);
    }

    [TestMethod]
    [DataRow("Ctrl+D", true)]
    [DataRow("Alt + D", true)]
    [DataRow("ctrl+shift+f5", true)]
    [DataRow("Escape", true)]
    [DataRow("Ctrl+", false)]
    [DataRow("Ctrl+D+E", false)]
    [DataRow("Ctrl+F99", false)]
    [DataRow("Cmd+D", false)]
    [DataRow("Option+D", false)]
    public void KeyChordParsing(string text, bool valid) =>
        Assert.AreEqual(valid, Application.Platform.KeyChord.TryParse(text, out _));

    [TestMethod]
    public void ShortcutConflictsAreReported()
    {
        var g = new GameSettings { PriceCheckHotkey = "Ctrl+D", MapCheckHotkey = "ctrl + d", CloseOverlayHotkey = "Ctrl+C", WikiLookupHotkey = "" };
        var errors = Application.Capture.GameActionCoordinator.Validate(g, out var chords);
        Assert.AreEqual(1, chords.Count);
        StringAssert.Contains(errors[Application.Platform.HotkeyAction.MapCheck], "already used");
        StringAssert.Contains(errors[Application.Platform.HotkeyAction.CloseOverlay], "copy");
    }
}

[TestClass]
public sealed class ProfileServiceTests
{
    private static async Task<(ModifierProfileService Service, SettingsService Settings, TempPaths Paths)> CreateAsync()
    {
        var paths = new TempPaths();
        var settings = new SettingsService(paths, NullLogger<SettingsService>.Instance);
        await settings.LoadAsync();
        var service = new ModifierProfileService(Games.Registry, settings, paths, NullLogger<ModifierProfileService>.Instance);
        await service.LoadAsync();
        return (service, settings, paths);
    }

    [TestMethod]
    public async Task ProfilesSupportFullLifecycleAndPersist()
    {
        var (service, settings, paths) = await CreateAsync();
        using (paths)
        {
            Assert.AreEqual(1, service.GetProfiles(GameId.Poe2).Count, "a default profile exists per game");

            var deadeye = service.Create(GameId.Poe2, "Lightning Arrow Deadeye");
            service.SetLevel(deadeye.Id, "poe2.recovery", DangerLevel.Dangerous);
            var copy = service.Duplicate(deadeye.Id, "Hardcore");
            service.SetLevel(copy.Id, "poe2.recovery", DangerLevel.Warning);
            service.Rename(copy.Id, "HC Deadeye");
            service.SetActiveProfile(GameId.Poe2, copy.Id);

            Assert.AreEqual("HC Deadeye", service.GetActiveProfile(GameId.Poe2).Name);
            Assert.AreEqual(DangerLevel.Dangerous, deadeye.Rules["poe2.recovery"].Level, "duplicate is independent");

            service.SetLevel(copy.Id, "poe2.recovery", DangerLevel.Unclassified);
            Assert.IsFalse(service.GetActiveProfile(GameId.Poe2).Rules.ContainsKey("poe2.recovery"), "reset removes rule");

            await service.FlushAsync();
            await settings.FlushAsync();

            var reloaded = new ModifierProfileService(Games.Registry, settings, paths, NullLogger<ModifierProfileService>.Instance);
            await reloaded.LoadAsync();
            Assert.AreEqual(3, reloaded.GetProfiles(GameId.Poe2).Count);
            Assert.AreEqual("HC Deadeye", reloaded.GetActiveProfile(GameId.Poe2).Name);

            reloaded.Delete(deadeye.Id);
            Assert.AreEqual(2, reloaded.GetProfiles(GameId.Poe2).Count);
        }
    }

    [TestMethod]
    public async Task ExportImportCreatesIndependentCopyWithUniqueName()
    {
        var (service, _, paths) = await CreateAsync();
        using (paths)
        {
            var p = service.Create(GameId.Poe1, "Melee");
            service.SetLevels(p.Id, ["poe1.no-regen", "poe1.max-res"], DangerLevel.Dangerous);
            var json = service.Export(p.Id);
            var imported = service.Import(json);

            Assert.AreNotEqual(p.Id, imported.Id);
            Assert.AreEqual("Melee (2)", imported.Name);
            Assert.AreEqual(2, imported.Rules.Count);
            Assert.AreEqual(GameId.Poe1, imported.Game);
        }
    }

    [TestMethod]
    public async Task LastProfileOfAGameCannotBeDeleted()
    {
        var (service, _, paths) = await CreateAsync();
        using (paths)
        {
            var only = service.GetProfiles(GameId.Poe1).Single();
            Assert.ThrowsExactly<InvalidOperationException>(() => service.Delete(only.Id));
        }
    }

    [TestMethod]
    public async Task DiscoveredModifiersBecomeClassifiable()
    {
        var (service, _, paths) = await CreateAsync();
        using (paths)
        {
            var mod = new ItemModifier("Monsters are Spooky", "Monsters are Spooky", [], ModifierKind.Explicit, 0);
            service.RecordDiscovered(GameId.Poe2, [mod]);
            var all = service.GetAllModifiers(GameId.Poe2);
            Assert.IsTrue(all.Any(m => m.Id == MapModifierCatalog.AutoId("Monsters are Spooky")));
            Assert.IsFalse(service.GetAllModifiers(GameId.Poe1).Any(m => m.Pattern == "Monsters are Spooky"), "games are separate");
        }
    }
}

[TestClass]
public sealed class HistoryTests
{
    [TestMethod]
    public async Task HistoryIsBoundedNewestFirstAndClearable()
    {
        using var paths = new TempPaths();
        var settings = new SettingsService(paths, NullLogger<SettingsService>.Instance);
        await settings.LoadAsync();
        settings.Update(s => s.History.MaxPriceChecks = 3);
        await using var history = new HistoryService(settings, paths, NullLogger<HistoryService>.Instance);

        for (var i = 0; i < 5; i++)
        {
            history.Add(new PriceCheckHistoryEntry { ItemName = $"Item {i}", Timestamp = DateTimeOffset.UtcNow });
        }

        Assert.AreEqual(3, history.PriceChecks.Count);
        Assert.AreEqual("Item 4", history.PriceChecks[0].ItemName);
        history.Clear();
        Assert.AreEqual(0, history.PriceChecks.Count);
    }
}

[TestClass]
public sealed class RateLimiterTests
{
    private static HttpResponseHeaders Headers(string rules, params (string Name, string Value)[] values)
    {
        using var response = new HttpResponseMessage(HttpStatusCode.OK);
        response.Headers.Add("X-Rate-Limit-Policy", "trade-search-request-limit");
        response.Headers.Add("X-Rate-Limit-Rules", rules);
        foreach (var (n, v) in values)
        {
            response.Headers.Add(n, v);
        }

        return response.Headers;
    }

    [TestMethod]
    public async Task RespectsServerRulesWithHeadroom()
    {
        var time = new ManualTimeProvider(DateTimeOffset.UnixEpoch);
        var limiter = new RateLimiter(time);
        limiter.Observe("search", Headers("Ip", ("X-Rate-Limit-Ip", "3:10:60"), ("X-Rate-Limit-Ip-State", "0:10:0")), 200);

        await limiter.AcquireAsync("search", CancellationToken.None);
        await limiter.AcquireAsync("search", CancellationToken.None);

        // Third request would hit 3/3 (no headroom) → must wait ~10 s, which exceeds MaxWait → fail fast.
        var ex = await Assert.ThrowsExactlyAsync<TradeRateLimitedException>(() => limiter.AcquireAsync("search", CancellationToken.None));
        Assert.AreEqual("trade-search-request-limit", ex.Policy);

        time.Advance(TimeSpan.FromSeconds(11));
        await limiter.AcquireAsync("search", CancellationToken.None);
    }

    [TestMethod]
    public async Task TooManyRequestsBlocksUntilRetryAfter()
    {
        var time = new ManualTimeProvider(DateTimeOffset.UnixEpoch);
        var limiter = new RateLimiter(time);
        using var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
        response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(60));
        limiter.Observe("fetch", response.Headers, 429);

        Assert.AreEqual(TimeSpan.FromSeconds(60), limiter.RemainingBlock("fetch"));
        await Assert.ThrowsExactlyAsync<TradeRateLimitedException>(() => limiter.AcquireAsync("fetch", CancellationToken.None));
        time.Advance(TimeSpan.FromSeconds(61));
        await limiter.AcquireAsync("fetch", CancellationToken.None);
    }

    [TestMethod]
    public async Task ServerRestrictionStateIsHonoured()
    {
        var time = new ManualTimeProvider(DateTimeOffset.UnixEpoch);
        var limiter = new RateLimiter(time);
        limiter.Observe("search", Headers("Ip", ("X-Rate-Limit-Ip", "8:10:60"), ("X-Rate-Limit-Ip-State", "9:10:60")), 200);
        await Assert.ThrowsExactlyAsync<TradeRateLimitedException>(() => limiter.AcquireAsync("search", CancellationToken.None));
    }
}

[TestClass]
public sealed class PriceCheckServiceTests
{
    private sealed class FakeTrade : ITradeClient
    {
        public int Searches;
        public TaskCompletionSource Gate { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>Query of the latest search.</summary>
        public JsonObject? LastQuery { get; private set; }

        /// <summary>Thrown by every search when set (an outage or a rate limit).</summary>
        public Exception? Fail { get; set; }

        /// <summary>Listings every search finds.</summary>
        public int Found { get; set; } = 12;

        public async Task<TradeSearchResult> SearchAsync(IGameModule game, string league, JsonObject query, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref Searches);
            LastQuery = query;
            await Gate.Task.WaitAsync(cancellationToken);
            if (Fail is not null)
            {
                throw Fail;
            }

            return new TradeSearchResult("q1", Found, Enumerable.Range(0, Found).Select(i => $"id{i}").ToList());
        }

        public Task<IReadOnlyList<TradeListing>> FetchAsync(IGameModule game, string queryId, IReadOnlyList<string> ids, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<TradeListing>>(ids.Select((id, i) =>
                new TradeListing(id, 10 + i, "exalted", $"acc{id}", true, null, null)).ToList());

        public string BuildSearchUrl(IGameModule game, string league, string queryId) => $"url/{queryId}";
        public string BuildSearchUrl(IGameModule game, string league, JsonObject query) => "url?q";
    }

    private sealed class FakeTradeData : ITradeDataProvider
    {
        public Task<IReadOnlyList<LeagueInfo>> GetLeaguesAsync(IGameModule game, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<LeagueInfo>>([new LeagueInfo("Test", "Test")]);

        public Task<StatIndex?> GetStatIndexAsync(IGameModule game, CancellationToken cancellationToken) =>
            Task.FromResult<StatIndex?>(new StatIndex([new TradeStat("explicit.stat_life", "+# to maximum Life", "explicit")]));

        public Task<IReadOnlyDictionary<string, string[]>> GetUniquesByBaseAsync(IGameModule game, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyDictionary<string, string[]>>(new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
            {
                ["Imperial Bow"] = ["Doomfletch", "Lioneye's Glare"],
            });
    }

    private sealed class FakeMarket : IMarketDataProvider
    {
        public string Name => "fake";

        public Task<CurrencyRates> GetCurrencyRatesAsync(IGameModule game, string league, CancellationToken cancellationToken) =>
            Task.FromResult(new CurrencyRates("Exalted Orb", [new("Regal Orb", 1m), new("exalted", 1m)], DateTimeOffset.UtcNow, "fake"));

        public Task<PriceEstimate?> GetBulkPriceAsync(IGameModule game, string league, ParsedItem item, string valuationCurrency, CancellationToken cancellationToken) =>
            Task.FromResult<PriceEstimate?>(new PriceEstimate(valuationCurrency, 1, 1, 1, 1, 0, 0, EstimateConfidence.High, DateTimeOffset.UtcNow, false, "fake"));
    }

    private static async Task<(PriceCheckService Service, FakeTrade Trade, TempPaths Paths)> CreateAsync(
        TradeListingStatus? status = null, Action<AppSettings>? configure = null, IFailedPriceCheckReporter? reporter = null)
    {
        var paths = new TempPaths();
        var settings = new SettingsService(paths, NullLogger<SettingsService>.Instance);
        await settings.LoadAsync();
        if (status is { } listingStatus)
        {
            settings.Update(s => s.Trade.ListingStatus = listingStatus);
        }

        if (configure is not null)
        {
            settings.Update(configure);
        }
        var trade = new FakeTrade();
        var market = new FakeMarket();
        var rates = new CurrencyConversionService(market, TimeProvider.System, NullLogger<CurrencyConversionService>.Instance);
        var service = new PriceCheckService(trade, new FakeTradeData(), market, rates, new TradeQueryBuilder(), settings,
            new MemoryCache(new MemoryCacheOptions { SizeLimit = 100 }), TimeProvider.System, NullLogger<PriceCheckService>.Instance, reporter);
        await service.PreloadAsync(Games.Poe2, CancellationToken.None);
        return (service, trade, paths);
    }

    [TestMethod]
    public async Task TradeOutageIsMarkedAsMarketUnavailableAndHandedToTheReporter()
    {
        var reporter = new RecordingFailureReporter();
        var (service, trade, paths) = await CreateAsync(reporter: reporter);
        using (paths)
        {
            var session = service.CreateSession(Fixture.Parse("poe2/rare-ring-advanced.txt", GameId.Poe2), Games.Poe2, "Test");
            trade.Fail = new HttpRequestException("down");
            trade.Gate.SetResult();
            var result = await service.RunAsync(session, CancellationToken.None);

            Assert.AreEqual(PriceCheckFailure.MarketUnavailable, result.Failure);
            Assert.IsFalse(result.HasMarketData, "a failed search shows no data source or age");
            Assert.AreEqual("Market data is unavailable right now.", result.Error);
            Assert.AreEqual(1, reporter.Calls.Count);
            Assert.AreSame(session, reporter.Calls[0].Session);
            Assert.AreEqual(FailedPriceCheckReason.MarketUnavailable, FailedPriceCheckReporter.Classify(reporter.Calls[0].Result));
        }
    }

    [TestMethod]
    public async Task RateLimitedSearchIsMarkedButNotReportable()
    {
        var reporter = new RecordingFailureReporter();
        var (service, trade, paths) = await CreateAsync(reporter: reporter);
        using (paths)
        {
            var session = service.CreateSession(Fixture.Parse("poe2/rare-ring-advanced.txt", GameId.Poe2), Games.Poe2, "Test");
            trade.Fail = new TradeRateLimitedException(TimeSpan.FromSeconds(30), "trade-search");
            trade.Gate.SetResult();
            var result = await service.RunAsync(session, CancellationToken.None);

            Assert.AreEqual(PriceCheckFailure.RateLimited, result.Failure);
            Assert.IsFalse(result.HasMarketData);
            Assert.AreEqual(1, reporter.Calls.Count);
            Assert.IsNull(FailedPriceCheckReporter.Classify(result), "our own request budget is not a pricing problem");
        }
    }

    [TestMethod]
    public async Task SearchWithoutListingsSucceedsButIsReportableAsNoListings()
    {
        var reporter = new RecordingFailureReporter();
        var (service, trade, paths) = await CreateAsync(reporter: reporter);
        using (paths)
        {
            var session = service.CreateSession(Fixture.Parse("poe2/rare-ring-advanced.txt", GameId.Poe2), Games.Poe2, "Test");
            trade.Found = 0;
            trade.Gate.SetResult();
            var result = await service.RunAsync(session, CancellationToken.None);

            Assert.AreEqual(PriceCheckFailure.None, result.Failure);
            Assert.IsTrue(result.HasMarketData);
            Assert.IsNull(result.Error);
            Assert.AreEqual(FailedPriceCheckReason.NoListings, FailedPriceCheckReporter.Classify(reporter.Calls.Single().Result));
        }
    }

    [TestMethod]
    public async Task PricedSearchIsNotReportable()
    {
        var reporter = new RecordingFailureReporter();
        var (service, trade, paths) = await CreateAsync(reporter: reporter);
        using (paths)
        {
            var session = service.CreateSession(Fixture.Parse("poe2/rare-ring-advanced.txt", GameId.Poe2), Games.Poe2, "Test");
            trade.Gate.SetResult();
            var result = await service.RunAsync(session, CancellationToken.None);

            Assert.IsTrue(result.Estimate.HasValue);
            Assert.IsNull(FailedPriceCheckReporter.Classify(reporter.Calls.Single().Result));
        }
    }

    [TestMethod]
    public async Task CancelledSearchIsNotHandedToTheReporter()
    {
        var reporter = new RecordingFailureReporter();
        var (service, _, paths) = await CreateAsync(reporter: reporter);
        using (paths)
        {
            var session = service.CreateSession(Fixture.Parse("poe2/rare-ring-advanced.txt", GameId.Poe2), Games.Poe2, "Test");
            using var cts = new CancellationTokenSource();
            var run = service.RunAsync(session, cts.Token);
            await cts.CancelAsync();

            var cancelled = false;
            try
            {
                await run;
            }
            catch (OperationCanceledException)
            {
                cancelled = true;
            }

            Assert.IsTrue(cancelled);
            Assert.AreEqual(0, reporter.Calls.Count);
        }
    }

    [TestMethod]
    public async Task ConcurrentIdenticalRequestsShareOneSearchAndThenHitCache()
    {
        var (service, trade, paths) = await CreateAsync();
        using (paths)
        {
            var item = Fixture.Parse("poe2/rare-ring-advanced.txt", GameId.Poe2);
            var session = service.CreateSession(item, Games.Poe2, "Test");
            Assert.IsTrue(session.Filters.Any(f => f.StatId == "explicit.stat_life"), "stat index is used for default filters");

            var a = service.RunAsync(session, CancellationToken.None);
            var b = service.RunAsync(session, CancellationToken.None);
            trade.Gate.SetResult();
            var results = await Task.WhenAll(a, b);

            Assert.AreEqual(1, trade.Searches);
            Assert.AreEqual(12, results[0].Estimate.MatchingListings);
            Assert.IsNotNull(results[0].Rewards.Disenchant);
            Assert.AreEqual(Core.Rewards.SuggestedAction.SellOnTrade, results[0].Rewards.Comparison!.Action);

            var cached = await service.RunAsync(session, CancellationToken.None);
            Assert.IsTrue(cached.FromCache);
            Assert.AreEqual(1, trade.Searches);
        }
    }

    [TestMethod]
    [DataRow(TradeListingStatus.InstantBuyout, "securable")]
    [DataRow(TradeListingStatus.InstantBuyoutAndInPerson, "available")]
    [DataRow(TradeListingStatus.InPersonOnlineInLeague, "onlineleague")]
    [DataRow(TradeListingStatus.InPersonOnline, "online")]
    [DataRow(TradeListingStatus.Any, "any")]
    public async Task SearchUsesTheListingTypeFromSettingsAsIs(TradeListingStatus status, string apiId)
    {
        var (service, trade, paths) = await CreateAsync(status: status);
        using (paths)
        {
            var session = service.CreateSession(Fixture.Parse("poe2/rare-ring-advanced.txt", GameId.Poe2), Games.Poe2, "Test");
            trade.Gate.SetResult();
            await service.RunAsync(session, CancellationToken.None);

            Assert.AreEqual(apiId, trade.LastQuery!["query"]!["status"]!["option"]!.GetValue<string>());
        }
    }

    [TestMethod]
    public async Task ListingsCarryTheirSellerAccount()
    {
        var (service, trade, paths) = await CreateAsync();
        using (paths)
        {
            var item = Fixture.Parse("poe2/rare-ring-advanced.txt", GameId.Poe2);
            var session = service.CreateSession(item, Games.Poe2, "Test");
            trade.Gate.SetResult();
            var result = await service.RunAsync(session, CancellationToken.None);

            Assert.AreEqual("accid0", result.Listings.Single(l => l.Id == "id0").AccountName);
            Assert.AreEqual("accid1", result.Listings.Single(l => l.Id == "id1").AccountName);
        }
    }

    [TestMethod]
    public async Task CallerCancellationDoesNotPoisonSharedRequest()
    {
        var (service, trade, paths) = await CreateAsync();
        using (paths)
        {
            var item = Fixture.Parse("poe2/rare-ring-advanced.txt", GameId.Poe2);
            var session = service.CreateSession(item, Games.Poe2, "Test");
            using var cts = new CancellationTokenSource();
            var cancelled = service.RunAsync(session, cts.Token);
            var survivor = service.RunAsync(session, CancellationToken.None);
            await cts.CancelAsync();
            await Assert.ThrowsExactlyAsync<TaskCanceledException>(() => cancelled);

            trade.Gate.SetResult();
            var result = await survivor;
            Assert.IsTrue(result.Estimate.HasValue);
        }
    }

    [TestMethod]
    public async Task UnidentifiedUniqueOffersCandidatesAndPricesTheChosenOne()
    {
        var (service, _, paths) = await CreateAsync();
        using (paths)
        {
            var item = Fixture.Parse("poe1/unidentified-unique-bow.txt", GameId.Poe1);
            var session = service.CreateSession(item, Games.Poe1, "Test");
            Assert.IsTrue(service.NeedsUniqueChoice(session));
            Assert.IsNull(service.PeekUniqueCandidates(session), "not loaded for this game yet: peeking never blocks");

            var candidates = await service.GetUniqueCandidatesAsync(session, CancellationToken.None);
            CollectionAssert.AreEqual(new[] { "Doomfletch", "Lioneye's Glare" }, candidates.ToArray());
            Assert.AreSame(candidates, service.PeekUniqueCandidates(session), "later checks reuse the loaded list");

            var chosen = service.ChooseUnique(session, "Lioneye's Glare");
            Assert.IsFalse(service.NeedsUniqueChoice(chosen));
            Assert.AreEqual("Lioneye's Glare", chosen.Item.Name);
            Assert.AreEqual("Test", chosen.League);
            StringAssert.Contains(service.BuildTradeUrl(chosen), "url");

            Assert.IsNull(service.EstimateRewardsLocal(session, null).Dust, "no dust before the unique is known");
            Assert.AreEqual(1_707_500L, service.EstimateRewardsLocal(chosen, null).Dust?.Amount, "the chosen unique shows its dust");
        }
    }

    [TestMethod]
    public async Task AutoSearchWaitsOnlyWhenATradeRequestWouldBeSent()
    {
        var (service, trade, paths) = await CreateAsync();
        using (paths)
        {
            var session = service.CreateSession(Fixture.Parse("poe2/rare-ring-advanced.txt", GameId.Poe2), Games.Poe2, "Test");
            Assert.AreEqual(TimeSpan.FromSeconds(TradeSettings.DefaultAutoSearchDelaySeconds), service.GetAutoSearchDelay(session),
                "a trade search waits out the opening delay");
            Assert.AreEqual(0, trade.Searches, "asking for the delay never searches");

            trade.Gate.SetResult();
            await service.RunAsync(session, CancellationToken.None);
            Assert.AreEqual(TimeSpan.Zero, service.GetAutoSearchDelay(service.CreateSession(session.Item, Games.Poe2, "Test")),
                "a cached result costs no request, so it is shown at once");

            session.Filters.First(f => f.Enabled).Enabled = false;
            Assert.AreEqual(TimeSpan.FromSeconds(TradeSettings.DefaultAutoSearchDelaySeconds), service.GetAutoSearchDelay(session),
                "different filters are a new, uncached search");

            var bulk = service.CreateSession(Fixture.Parse("poe2/exalted-orb.txt", GameId.Poe2), Games.Poe2, "Test");
            Assert.AreEqual(TimeSpan.Zero, service.GetAutoSearchDelay(bulk), "bulk items use aggregated data, not the trade search");
            Assert.AreEqual(1, trade.Searches);
        }
    }

    [TestMethod]
    [DataRow(0d, 0d)]
    [DataRow(1.5d, 1.5d)]
    [DataRow(60d, 10d)]
    [DataRow(-2d, 0d)]
    [DataRow(double.NaN, 0d)]
    [DataRow(double.PositiveInfinity, 10d)]
    public async Task AutoSearchDelayFollowsTheSettingWithinBounds(double configured, double expectedSeconds)
    {
        var (service, _, paths) = await CreateAsync(configure: s => s.Trade.AutoSearchDelaySeconds = configured);
        using (paths)
        {
            var session = service.CreateSession(Fixture.Parse("poe2/rare-ring-advanced.txt", GameId.Poe2), Games.Poe2, "Test");
            Assert.AreEqual(TimeSpan.FromSeconds(expectedSeconds), service.GetAutoSearchDelay(session));
        }
    }

    [TestMethod]
    public void AutoSearchDelayDefaultsToThreeSeconds()
    {
        Assert.AreEqual(3d, new AppSettings().Trade.AutoSearchDelaySeconds);
        Assert.AreEqual(10d, TradeSettings.MaxAutoSearchDelaySeconds);
    }

    [TestMethod]
    public async Task BulkItemsUseAggregatedPricing()
    {
        var (service, trade, paths) = await CreateAsync();
        using (paths)
        {
            var item = Fixture.Parse("poe2/exalted-orb.txt", GameId.Poe2);
            var session = service.CreateSession(item, Games.Poe2, "Test");
            Assert.IsTrue(session.UsesBulkPricing);
            var result = await service.RunAsync(session, CancellationToken.None);
            Assert.AreEqual(0, trade.Searches);
            Assert.IsFalse(result.Estimate.IsListingPrice);
        }
    }
}

[TestClass]
public sealed class UpdateTests
{
    [TestMethod]
    [DataRow("1.2.3", "1.2.4", -1)]
    [DataRow("v1.10.0", "1.9.9", 1)]
    [DataRow("1.0.0-beta.2", "1.0.0-beta.11", -1)]
    [DataRow("1.0.0-rc.1", "1.0.0", -1)]
    [DataRow("2.0", "2.0.0", 0)]
    public void SemanticVersionPrecedence(string a, string b, int expected)
    {
        Assert.IsTrue(SemanticVersion.TryParse(a, out var va));
        Assert.IsTrue(SemanticVersion.TryParse(b, out var vb));
        Assert.AreEqual(expected, Math.Sign(va.CompareTo(vb)));
    }

    [TestMethod]
    public void PlatformAssetSelectionAndChecksums()
    {
        UpdateAsset[] assets =
        [
            new("ExileLens-1.2.0-win-x64.zip", "u1", 1),
            new("ExileLens-1.2.0-win-x64-setup.exe", "u2", 1),
            new("ExileLens-1.2.0-linux-x64.AppImage", "u3", 1),
        ];
        Assert.AreEqual("u2", PlatformAssetMatcher.Select(assets, "win-x64", ["-setup.exe", ".zip"])!.DownloadUrl);
        Assert.IsNull(PlatformAssetMatcher.Select(assets, "linux-arm64", [".AppImage", ".tar.gz"]));

        const string sums = "abc123  ExileLens-1.2.0-win-x64-setup.exe\nDEF456 *ExileLens-1.2.0-linux-x64.AppImage\n";
        Assert.AreEqual("abc123", PlatformAssetMatcher.FindChecksum(sums, "ExileLens-1.2.0-win-x64-setup.exe"));
        Assert.AreEqual("def456", PlatformAssetMatcher.FindChecksum(sums, "ExileLens-1.2.0-linux-x64.AppImage"));
    }

    [TestMethod]
    public void GameWindowMatching()
    {
        Assert.AreEqual(GameId.Poe2, Application.Platform.GameWindowMatcher.Match(null, "PathOfExile2_x64Steam.exe"));
        Assert.AreEqual(GameId.Poe1, Application.Platform.GameWindowMatcher.Match(null, "PathOfExile_x64Steam.exe"));
        Assert.AreEqual(GameId.Poe2, Application.Platform.GameWindowMatcher.Match(null, "steam_app_2694490"));
        Assert.AreEqual(GameId.Poe1, Application.Platform.GameWindowMatcher.Match("Path of Exile", "wine64-preloader"));
        Assert.IsNull(Application.Platform.GameWindowMatcher.Match("Path of Exile 2 - Wiki - Firefox", "firefox"));
    }
}
