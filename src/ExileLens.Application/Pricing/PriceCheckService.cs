using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using ExileLens.Application.Games;
using ExileLens.Application.Market;
using ExileLens.Application.Reporting;
using ExileLens.Application.Settings;
using ExileLens.Core.Economy;
using ExileLens.Core.Items;
using ExileLens.Core.Rewards;
using ExileLens.Core.Trade;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;

namespace ExileLens.Application.Pricing;

public sealed class PriceCheckSession
{
    public required ParsedItem Item { get; init; }
    public required IGameModule Game { get; init; }
    public required string League { get; init; }
    public required IReadOnlyList<SearchFilter> Filters { get; init; }
    public required string ValuationCurrency { get; init; }
    public bool UsesBulkPricing { get; init; }
}

public sealed record RewardSummary(
    RewardEstimate? Disenchant,
    RewardEstimate? Salvage,
    RewardEstimate? Vendor,
    ValueComparison? Comparison,
    DustEstimate? Dust = null);

/// <summary>Why a price check produced no market data; <see cref="None"/> when the search itself succeeded.</summary>
public enum PriceCheckFailure
{
    None,

    /// <summary>Network error, timeout or unreadable response from the market or trade API.</summary>
    MarketUnavailable,

    /// <summary>The trade API rate limit is in effect; the search was not sent.</summary>
    RateLimited,
}

public sealed record PriceCheckResult(
    PriceEstimate Estimate,
    IReadOnlyList<MarketListing> Listings,
    string? TradeUrl,
    RewardSummary Rewards,
    string? Error,
    bool FromCache,
    TimeSpan NetworkTime,
    string? IconUrl = null,
    PriceCheckFailure Failure = PriceCheckFailure.None)
{
    /// <summary>
    /// True when the estimate describes real market data; false after a failure, whose placeholder estimate carries
    /// no meaningful source or data age.
    /// </summary>
    public bool HasMarketData => Failure == PriceCheckFailure.None;
}

public interface IPriceEstimationService
{
    /// <summary>Creates a session with default filters. Uses cached stat data only; never blocks on the network.</summary>
    PriceCheckSession CreateSession(ParsedItem item, IGameModule game, string league);

    /// <summary>Computes local-only rewards (cached rates when available). Sub-millisecond; safe on UI thread.</summary>
    RewardSummary EstimateRewardsLocal(PriceCheckSession session, PriceEstimate? market);

    Task<PriceCheckResult> RunAsync(PriceCheckSession session, CancellationToken cancellationToken);

    /// <summary>Icon URL already known for this item (from earlier searches or cached exchange data). Never blocks.</summary>
    string? PeekIconUrl(PriceCheckSession session);

    /// <summary>
    /// Icon URL for the item header before any search: <see cref="PeekIconUrl"/>, then the trade static-data art of
    /// exchange-style items and the art of an identified unique (both disk cached). Null when no source knows the item
    /// (rare and magic bases get their art from the first search). Never throws for network errors.
    /// </summary>
    Task<string?> ResolveIconUrlAsync(PriceCheckSession session, CancellationToken cancellationToken);

    string BuildTradeUrl(PriceCheckSession session);

    /// <summary>
    /// How long an automatic first search should wait. Zero when it costs no trade request: bulk items (aggregated
    /// market data) and searches whose result is still cached. Otherwise the configured delay. Never blocks.
    /// </summary>
    TimeSpan GetAutoSearchDelay(PriceCheckSession session);

    /// <summary>True for an unidentified unique: its copy names only the base, so the user is asked which unique it is.</summary>
    bool NeedsUniqueChoice(PriceCheckSession session);

    /// <summary>Unique names on the session's base when the unique list is already loaded; null when it is not yet. Never blocks.</summary>
    IReadOnlyList<string>? PeekUniqueCandidates(PriceCheckSession session);

    /// <summary>Unique names on the session's base; empty when unknown or the list is unavailable.</summary>
    Task<IReadOnlyList<string>> GetUniqueCandidatesAsync(PriceCheckSession session, CancellationToken cancellationToken);

    /// <summary>New session for the same item priced as the named unique (fresh default filters, same game and league).</summary>
    PriceCheckSession ChooseUnique(PriceCheckSession session, string uniqueName, string? iconUrl = null);

    /// <summary>Icon URLs of the uniques an unidentified item may be, keyed by unique name. Empty when unknown.</summary>
    Task<IReadOnlyDictionary<string, string>> GetUniqueIconUrlsAsync(PriceCheckSession session, CancellationToken cancellationToken);
}

public sealed class PriceCheckService : IPriceEstimationService
{
    private readonly ITradeClient _trade;
    private readonly ITradeDataProvider _tradeData;
    private readonly IMarketDataProvider _market;
    private readonly ICurrencyConversionService _rates;
    private readonly ITradeQueryBuilder _queryBuilder;
    private readonly ISettingsService _settings;
    private readonly IMemoryCache _cache;
    private readonly TimeProvider _time;
    private readonly ILogger<PriceCheckService> _logger;
    private readonly IFailedPriceCheckReporter? _failureReporter;
    private readonly ConcurrentDictionary<string, Lazy<Task<(PriceEstimate, IReadOnlyList<MarketListing>, string?)>>> _inflight = new();
    private readonly ConcurrentDictionary<GameId, StatIndex> _statIndexes = new();
    private readonly ConcurrentDictionary<GameId, IReadOnlyDictionary<string, string[]>> _uniques = new();
    private readonly ConcurrentDictionary<GameId, IReadOnlyDictionary<string, TradeTypeVariant>> _gemVariants = new();
    private readonly ConcurrentDictionary<string, string> _icons = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<GameId, IReadOnlyDictionary<string, string>> _itemIcons = new();
    private const int MaxRememberedIcons = 4096;

    /// <summary>
    /// Every divination card has the same inventory art (the card back, "Art/2DItems/Divination/InventoryIcon"); used when
    /// neither a listing nor the static data has supplied it yet.
    /// </summary>
    internal const string DivinationCardIconUrl = "https://web.poecdn.com/image/Art/2DItems/Divination/InventoryIcon.png?scale=1&w=1&h=1";

    public PriceCheckService(
        ITradeClient trade,
        ITradeDataProvider tradeData,
        IMarketDataProvider market,
        ICurrencyConversionService rates,
        ITradeQueryBuilder queryBuilder,
        ISettingsService settings,
        IMemoryCache cache,
        TimeProvider time,
        ILogger<PriceCheckService> logger,
        IFailedPriceCheckReporter? failureReporter = null)
    {
        _trade = trade;
        _tradeData = tradeData;
        _market = market;
        _rates = rates;
        _queryBuilder = queryBuilder;
        _settings = settings;
        _cache = cache;
        _time = time;
        _logger = logger;
        _failureReporter = failureReporter;
    }

    /// <summary>Warm-up: loads the stat index so later sessions get modifier filters immediately.</summary>
    public async Task PreloadAsync(IGameModule game, CancellationToken cancellationToken)
    {
        var index = await _tradeData.GetStatIndexAsync(game, cancellationToken).ConfigureAwait(false);
        if (index is not null)
        {
            _statIndexes[game.Game] = index;
        }

        // Off the UI thread (after the await): parse the unique dust table so the first unique check doesn't pay for it.
        _ = game.UniqueDust;

        // Unique names per base (disk cached): an unidentified unique can then offer its candidates instantly.
        await LoadUniquesAsync(game, cancellationToken).ConfigureAwait(false);

        // Same download and cache: transfigured gems then search by base + discriminator from the first check.
        await LoadGemVariantsAsync(game, cancellationToken).ConfigureAwait(false);

        // Static-data art (one small disk-cached map): exchange items then show their icon the moment the overlay opens.
        await LoadItemIconsAsync(game, cancellationToken).ConfigureAwait(false);
    }

    private async Task<IReadOnlyDictionary<string, string>?> LoadItemIconsAsync(IGameModule game, CancellationToken cancellationToken)
    {
        if (_itemIcons.TryGetValue(game.Game, out var known))
        {
            return known;
        }

        var map = await _tradeData.GetItemIconsAsync(game, cancellationToken).ConfigureAwait(false);
        if (map.Count == 0)
        {
            return null; // an empty (failed) load is not remembered, so a later check retries
        }

        _itemIcons[game.Game] = map;
        return map;
    }

    /// <summary>
    /// Bulk items are priced from poe.ninja, which lists only part of what trades in bulk: the exchange overviews miss
    /// many divination cards ("Doedre's Madness"), league items such as Enshrouding Crystals and Threads, and whole
    /// categories in some leagues (astrolabes). Every one of them is still a normal trade item, so a bulk item poe.ninja
    /// does not list is searched on the trade site instead of being left without a price.
    /// </summary>
    internal static bool HasTradeFallback(PriceCheckSession session) => session.UsesBulkPricing && session.Item.BaseType.Length > 0;

    private async Task LoadGemVariantsAsync(IGameModule game, CancellationToken cancellationToken)
    {
        if (_gemVariants.ContainsKey(game.Game))
        {
            return;
        }

        var map = await _tradeData.GetGemVariantsAsync(game, cancellationToken).ConfigureAwait(false);
        if (map.Count > 0)
        {
            _gemVariants[game.Game] = map; // an empty (failed) load is not remembered, so a later check retries
        }
    }

    /// <summary>
    /// Type + discriminator of a transfigured gem ("Arc of Oscillating" → "Arc" / "alt_y") or of a Mercenary Warrant's
    /// build ("Infamous Flamequiver" → its internal type / "mercenary_warrant"); null for anything else.
    /// </summary>
    private TradeTypeVariant? TypeVariant(PriceCheckSession session)
    {
        var item = session.Item;
        var key = item.Category switch
        {
            ItemCategory.Gem => item.BaseType,
            ItemCategory.MercenaryWarrant => item.Mercenary?.TradeItemText,
            _ => null,
        };

        return key is not null && _gemVariants.TryGetValue(session.Game.Game, out var map) && map.TryGetValue(key, out var variant)
            ? variant
            : null;
    }

    public bool NeedsUniqueChoice(PriceCheckSession session) =>
        !session.UsesBulkPricing && session.Item is { Rarity: ItemRarity.Unique, Name: null, BaseType.Length: > 0 };

    public IReadOnlyList<string>? PeekUniqueCandidates(PriceCheckSession session) =>
        _uniques.TryGetValue(session.Game.Game, out var map) ? Candidates(map, session.Item.BaseType) : null;

    public async Task<IReadOnlyList<string>> GetUniqueCandidatesAsync(PriceCheckSession session, CancellationToken cancellationToken) =>
        Candidates(await LoadUniquesAsync(session.Game, cancellationToken).ConfigureAwait(false), session.Item.BaseType);

    public PriceCheckSession ChooseUnique(PriceCheckSession session, string uniqueName, string? iconUrl = null)
    {
        var chosen = CreateSession(session.Item.WithName(uniqueName), session.Game, session.League);
        if (iconUrl is { Length: > 0 })
        {
            // Art already shown in the picker: the header reuses it at once and a later search does not swap it.
            RememberIconUrl(IconKey(chosen.Game.Game, chosen.Item), iconUrl);
        }

        return chosen;
    }

    public Task<IReadOnlyDictionary<string, string>> GetUniqueIconUrlsAsync(PriceCheckSession session, CancellationToken cancellationToken) =>
        _market.GetUniqueIconsAsync(session.Game, session.League, session.Item, cancellationToken);

    private static string[] Candidates(IReadOnlyDictionary<string, string[]> map, string baseType) =>
        map.TryGetValue(baseType, out var names) ? names : Array.Empty<string>();

    private async Task<IReadOnlyDictionary<string, string[]>> LoadUniquesAsync(IGameModule game, CancellationToken cancellationToken)
    {
        if (_uniques.TryGetValue(game.Game, out var known))
        {
            return known;
        }

        var map = await _tradeData.GetUniquesByBaseAsync(game, cancellationToken).ConfigureAwait(false);
        if (map.Count > 0)
        {
            _uniques[game.Game] = map; // an empty (failed) load is not remembered, so a later check retries
        }

        return map;
    }

    public PriceCheckSession CreateSession(ParsedItem item, IGameModule game, string league)
    {
        var s = _settings.Current;
        var valuation = string.IsNullOrWhiteSpace(s.Rewards.ValuationCurrency) ? game.DefaultValuationCurrency : s.Rewards.ValuationCurrency!;
        var bulk = game.BulkPricedCategories.Contains(item.Category);
        var options = Options(game);
        var filters = bulk ? [] : _queryBuilder.CreateDefaultFilters(item, _statIndexes.GetValueOrDefault(game.Game), options);
        return new PriceCheckSession
        {
            Item = item,
            Game = game,
            League = league,
            Filters = filters,
            ValuationCurrency = valuation,
            UsesBulkPricing = bulk,
        };
    }

    public RewardSummary EstimateRewardsLocal(PriceCheckSession session, PriceEstimate? market)
    {
        var rates = _rates.Peek(session.Game.Game, session.League);
        return ComputeRewards(session, rates, market);
    }

    public string? PeekIconUrl(PriceCheckSession session) => PeekKnownIconUrl(session) ?? SharedArtUrl(session.Item);

    /// <summary>Art for this very item from what is already in memory, without the shared divination card art.</summary>
    private string? PeekKnownIconUrl(PriceCheckSession session)
    {
        var item = session.Item;
        var game = session.Game.Game;
        if (_icons.TryGetValue(IconKey(game, item), out var url))
        {
            return url;
        }

        if (session.UsesBulkPricing && _market.GetCachedIconUrl(session.Game, session.League, item.BaseType) is { } cached)
        {
            return cached;
        }

        return StaticIconUrl(game, item);
    }

    private static string? SharedArtUrl(ParsedItem item) => item.Category == ItemCategory.DivinationCard ? DivinationCardIconUrl : null;

    public async Task<string?> ResolveIconUrlAsync(PriceCheckSession session, CancellationToken cancellationToken)
    {
        if (PeekKnownIconUrl(session) is { } known)
        {
            return known;
        }

        var item = session.Item;
        if (item.BaseType.Length == 0)
        {
            return SharedArtUrl(item);
        }

        // Stackable and other exchange-style items: the static-data map (loaded once per game, disk cached for a week).
        if (!_itemIcons.ContainsKey(session.Game.Game)
            && await LoadItemIconsAsync(session.Game, cancellationToken).ConfigureAwait(false) is { } icons
            && icons.TryGetValue(item.BaseType, out var art))
        {
            return art;
        }

        // Identified unique: its art from the unique overview (one compact map per group, disk cached for a week).
        if (item.Rarity == ItemRarity.Unique && item.TradeName is { Length: > 0 } name)
        {
            var uniques = await _market.GetUniqueIconsAsync(session.Game, session.League, item, cancellationToken).ConfigureAwait(false);
            if (uniques.TryGetValue(name, out var uniqueArt))
            {
                // Remembered: a later search keeps this art instead of swapping it for a listing's.
                RememberIconUrl(IconKey(session.Game.Game, item), uniqueArt);
                return uniqueArt;
            }
        }

        return SharedArtUrl(item);
    }

    private string? StaticIconUrl(GameId game, ParsedItem item) =>
        item.BaseType.Length > 0 && _itemIcons.TryGetValue(game, out var icons) && icons.TryGetValue(item.BaseType, out var url) ? url : null;

    public string BuildTradeUrl(PriceCheckSession session) =>
        _trade.BuildSearchUrl(session.Game, session.League, _queryBuilder.Build(session.Item, session.Filters, Options(session)));

    public async Task<PriceCheckResult> RunAsync(PriceCheckSession session, CancellationToken cancellationToken)
    {
        var result = await RunCoreAsync(session, cancellationToken).ConfigureAwait(false);
        // Never blocks: a disabled reporter returns after one settings read, an enabled one only queues the report.
        _failureReporter?.Report(session, result);
        return result;
    }

    private async Task<PriceCheckResult> RunCoreAsync(PriceCheckSession session, CancellationToken cancellationToken)
    {
        var started = _time.GetTimestamp();
        var rates = await _rates.GetRatesAsync(session.Game, session.League, cancellationToken).ConfigureAwait(false);
        var now = _time.GetUtcNow();

        try
        {
            PriceEstimate estimate;
            IReadOnlyList<MarketListing> listings;
            string? tradeUrl;
            bool fromCache;

            if (session.UsesBulkPricing)
            {
                var bulk = await _market.GetBulkPriceAsync(session.Game, session.League, session.Item, session.ValuationCurrency, cancellationToken).ConfigureAwait(false);
                if (bulk is null && HasTradeFallback(session))
                {
                    // Not listed in the aggregated market data: priced from trade listings (per item for stacks).
                    (estimate, listings, tradeUrl, fromCache) = await TradeSearchAsync(session, rates, cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    estimate = bulk ?? PriceEstimate.Unavailable(session.ValuationCurrency, _market.Name, now);
                    listings = [];
                    tradeUrl = null;
                    fromCache = false;
                }
            }
            else
            {
                if (session.Item.Category is ItemCategory.Gem or ItemCategory.MercenaryWarrant)
                {
                    // Usually already loaded by the warm-up; awaited so a transfigured gem never searches an unknown type
                    // and a warrant is searched by its build.
                    await LoadGemVariantsAsync(session.Game, cancellationToken).ConfigureAwait(false);
                }

                (estimate, listings, tradeUrl, fromCache) = await TradeSearchAsync(session, rates, cancellationToken).ConfigureAwait(false);
            }

            var rewards = ComputeRewards(session, rates, estimate);
            return new PriceCheckResult(estimate, listings, tradeUrl, rewards, null, fromCache, _time.GetElapsedTime(started), PeekIconUrl(session));
        }
        catch (TradeRateLimitedException ex)
        {
            return Failed(session, rates, now, PriceCheckFailure.RateLimited, ex.Message, started);
        }
        catch (Exception ex) when (ex is HttpRequestException or MarketUnavailableException or System.Text.Json.JsonException or TimeoutException)
        {
            _logger.LogWarning(ex, "Price check failed for {Item}", session.Item.DisplayName);
            return Failed(session, rates, now, PriceCheckFailure.MarketUnavailable, "Market data is unavailable right now.", started);
        }
    }

    /// <summary>Trade search with the session's filters: a cached result when there is one, else one shared request.</summary>
    private async Task<(PriceEstimate, IReadOnlyList<MarketListing>, string?, bool)> TradeSearchAsync(
        PriceCheckSession session, CurrencyRates rates, CancellationToken cancellationToken)
    {
        var query = _queryBuilder.Build(session.Item, session.Filters, Options(session));
        var key = CacheKey(session, query);
        if (_cache.TryGetValue(key, out (PriceEstimate, IReadOnlyList<MarketListing>, string?) cached))
        {
            return (cached.Item1, cached.Item2, cached.Item3, true);
        }

        var lazy = _inflight.GetOrAdd(key, _ => new Lazy<Task<(PriceEstimate, IReadOnlyList<MarketListing>, string?)>>(
            () => SearchAsync(session, query, rates, key)));
        var (estimate, listings, tradeUrl) = await lazy.Value.WaitAsync(cancellationToken).ConfigureAwait(false);
        return (estimate, listings, tradeUrl, false);
    }

    public TimeSpan GetAutoSearchDelay(PriceCheckSession session)
    {
        if (session.UsesBulkPricing)
        {
            return TimeSpan.Zero; // aggregated market data: no trade search request
        }

        var seconds = _settings.Current.Trade.AutoSearchDelaySeconds;
        if (!(seconds > 0)) // also NaN from a hand-edited file
        {
            return TimeSpan.Zero;
        }

        // A cached result is shown at once and spends nothing; checked only when a delay would otherwise apply.
        var query = _queryBuilder.Build(session.Item, session.Filters, Options(session));
        return _cache.TryGetValue(CacheKey(session, query), out _)
            ? TimeSpan.Zero
            : TimeSpan.FromSeconds(Math.Min(seconds, TradeSettings.MaxAutoSearchDelaySeconds));
    }

    private static string CacheKey(PriceCheckSession session, JsonObject query) =>
        $"{session.Game.Game}|{session.League}|{session.ValuationCurrency}|{query.ToJsonString()}";

    private PriceCheckResult Failed(
        PriceCheckSession session, CurrencyRates rates, DateTimeOffset now, PriceCheckFailure failure, string message, long started) =>
        new(PriceEstimate.Unavailable(session.ValuationCurrency, "Official trade", now), [], null,
            ComputeRewards(session, rates, null), message, false, _time.GetElapsedTime(started), PeekIconUrl(session), failure);

    private static string IconKey(GameId game, ParsedItem item) =>
        item.Rarity == ItemRarity.Unique && item.Name is { Length: > 0 } name
            ? $"{game}|u|{name}"
            : item.Category == ItemCategory.DivinationCard
                ? $"{game}|card" // one art for every card: learned once, shown for all
                : $"{game}|b|{item.BaseType}";

    private void RememberIcon(GameId game, ParsedItem item, List<TradeListing> fetched)
    {
        var key = IconKey(game, item);
        if (item.BaseType.Length == 0 || _icons.ContainsKey(key) || StaticIconUrl(game, item) is not null)
        {
            return; // static-data art is kept, so the header never swaps one copy of the art for another
        }

        // Only trust art from a listing of the same base: with the base filter off, other bases can be returned.
        foreach (var l in fetched)
        {
            if (l.Icon is { Length: > 0 } icon && l.TypeLine is { } type
                && type.Contains(item.BaseType, StringComparison.OrdinalIgnoreCase))
            {
                RememberIconUrl(key, icon);
                return;
            }
        }
    }

    private void RememberIconUrl(string key, string url)
    {
        if (_icons.Count >= MaxRememberedIcons)
        {
            _icons.Clear();
        }

        _icons[key] = url;
    }

    private async Task<(PriceEstimate, IReadOnlyList<MarketListing>, string?)> SearchAsync(PriceCheckSession session, JsonObject query, CurrencyRates rates, string key)
    {
        try
        {
            // Not tied to the caller's token: concurrent callers share this request, and a completed result is cached.
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            var ct = timeout.Token;
            var search = await _trade.SearchAsync(session.Game, session.League, query, ct).ConfigureAwait(false);
            var max = Math.Clamp(_settings.Current.Trade.MaxListings, 1, 100);
            var ids = search.ResultIds.Take(max).ToList();
            var fetched = new List<TradeListing>(ids.Count);
            for (var i = 0; i < ids.Count; i += 10)
            {
                var chunk = ids.GetRange(i, Math.Min(10, ids.Count - i));
                fetched.AddRange(await _trade.FetchAsync(session.Game, search.QueryId, chunk, ct).ConfigureAwait(false));
            }

            RememberIcon(session.Game.Game, session.Item, fetched);
            var listings = new List<MarketListing>(fetched.Count);
            foreach (var l in fetched)
            {
                // Stacked listings (divination cards) are priced per item, so they compare with single ones.
                var name = session.Game.TradeCurrencyNames.GetValueOrDefault(l.Currency, l.Currency);
                var amount = l.UnitAmount;
                decimal? value = rates.TryConvert(amount, name, session.ValuationCurrency, out var v) ? v : null;
                listings.Add(new MarketListing(l.Id, new CurrencyAmount(amount, name), value, l.AccountName, l.Online, l.Indexed, l.ItemSummary));
            }

            var estimate = ListingPriceEstimator.Estimate(listings, search.Total, session.ValuationCurrency, _time.GetUtcNow());
            var url = _trade.BuildSearchUrl(session.Game, session.League, search.QueryId);
            var result = (estimate, (IReadOnlyList<MarketListing>)listings, (string?)url);
            var minutes = Math.Clamp(_settings.Current.Trade.CacheMinutes, 0, 120);
            if (minutes > 0)
            {
                _cache.Set(key, result, new MemoryCacheEntryOptions { AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(minutes), Size = 1 });
            }

            return result;
        }
        finally
        {
            _inflight.TryRemove(key, out _);
        }
    }

    private RewardSummary ComputeRewards(PriceCheckSession session, CurrencyRates? rates, PriceEstimate? market)
    {
        var s = _settings.Current.Rewards;
        var game = session.Game;
        var item = session.Item;
        RewardEstimate? disenchant = null, salvage = null, vendor = null;
        DustEstimate? dust = null;

        if (item.Category is ItemCategory.Equipment or ItemCategory.Jewel or ItemCategory.Flask or ItemCategory.Charm or ItemCategory.Gem)
        {
            if (game.HasDisenchanting && s.DisenchantEnabled)
            {
                disenchant = new DisenchantmentEstimator(game.RewardRules).Estimate(item, rates, session.ValuationCurrency);
            }

            if (game.HasSalvage && s.SalvageEnabled)
            {
                salvage = new SalvageEstimator(game.RewardRules).Estimate(item, rates, session.ValuationCurrency);
            }

            if (game.HasVendorRecipes && s.DisenchantEnabled)
            {
                vendor = new VendorValueEstimator(game.RewardRules).Estimate(item, rates, session.ValuationCurrency);
            }
        }

        // PoE 1 unique disenchanting (Thaumaturgic Dust). Dust has no market rate, so it never enters the value comparison.
        if (s.DisenchantEnabled && item.Rarity == ItemRarity.Unique && game.UniqueDust is { } dustTable)
        {
            dust = new DustEstimator(dustTable).Estimate(item);
        }

        ValueComparison? comparison = null;
        if (disenchant is not null || salvage is not null || vendor is not null)
        {
            var minTrade = _settings.Current.Trade.MinimumTradeValue;
            comparison = ValueRecommender.Recommend(market, minTrade, disenchant, salvage, vendor);
        }

        return new RewardSummary(disenchant, salvage, vendor, comparison, dust);
    }

    private TradeQueryOptions Options(PriceCheckSession session) =>
        Options(session.Game) with { TypeVariant = TypeVariant(session) };

    /// <summary>Search options from Settings; the listing type (Instant Buyout, In Person...) is used as is.</summary>
    private TradeQueryOptions Options(IGameModule game)
    {
        var t = _settings.Current.Trade;
        return new TradeQueryOptions(
            game.FilterLayout,
            t.ModifierMinPercent,
            t.EnableModifiersByDefault,
            t.ListingStatus,
            TradePriceCurrencies.Find(t.PriceCurrency).ApiId(game.Game));
    }
}
