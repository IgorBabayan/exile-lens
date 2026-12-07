using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using ExileLens.Application.Games;
using ExileLens.Application.Market;
using ExileLens.Application.Settings;
using ExileLens.Application.Storage;
using ExileLens.Core.Economy;
using ExileLens.Core.Items;
using Microsoft.Extensions.Logging;

namespace ExileLens.Infrastructure.Market;

/// <summary>
/// poe.ninja economy data (documented at https://poe.ninja/docs/api). Responses are cached in memory and
/// revalidated with ETags; data is only requested when a price check needs it (no background polling).
/// The base URL is configurable so a self-hosted caching proxy can be used, as poe.ninja recommends for
/// widely distributed desktop clients.
/// </summary>
public sealed class PoeNinjaMarketDataProvider(
    HttpClient http,
    ISettingsService settings,
    IAppPaths paths,
    TimeProvider time,
    ILogger<PoeNinjaMarketDataProvider> logger)
    : IMarketDataProvider
{
    public const string DefaultBaseUrl = "https://poe.ninja";
    private static readonly TimeSpan FreshFor = TimeSpan.FromMinutes(10);

    /// <summary>Unique art practically never changes; the compact name → icon map is refreshed weekly.</summary>
    private static readonly TimeSpan UniqueIconsMaxAge = TimeSpan.FromDays(7);
    private static readonly IReadOnlyDictionary<string, string> NoIcons = FrozenDictionary<string, string>.Empty;
    private static readonly Task<IReadOnlyDictionary<string, string>> NoIconsTask = Task.FromResult(NoIcons);

    private static readonly FrozenSet<string> AccessoryClasses =
        new[] { "Amulets", "Rings", "Belts", "Trinkets" }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    private static readonly FrozenSet<string> ArmourClasses =
        new[] { "Body Armours", "Helmets", "Gloves", "Boots", "Shields", "Quivers", "Foci", "Bucklers" }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    private readonly ConcurrentDictionary<string, Lazy<Task<IReadOnlyDictionary<string, string>>>> _uniqueIcons = new(StringComparer.Ordinal);

    private readonly ConcurrentDictionary<string, CachedOverview> _cache = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, Lazy<Task<ExchangeOverview?>>> _inflight = new(StringComparer.Ordinal);

    /// <summary>
    /// Last rates built per game and league, with the overviews they were built from. Building them copies every line of
    /// every downloaded category into a frozen dictionary, so it is done once per data refresh, not on every bulk check.
    /// </summary>
    private readonly ConcurrentDictionary<string, RatesMemo> _rates = new(StringComparer.Ordinal);

    /// <summary>Stash item overviews priced per item level band (wombgifts): only name, band, value and listings are kept.</summary>
    private readonly ConcurrentDictionary<string, StashOverview> _stashCache = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, Lazy<Task<StashOverview?>>> _stashInflight = new(StringComparer.Ordinal);

    /// <summary>PoE 1 Expedition artifacts, listed in poe.ninja's "Artifact" exchange overview.</summary>
    private static readonly FrozenSet<string> Poe1Artifacts =
        new[] { "Astragali", "Exotic Coinage", "Scrap Metal", "Burial Medallion" }.ToFrozenSet(StringComparer.Ordinal);

    public string Name => "poe.ninja";

    private sealed record CachedOverview(ExchangeOverview Overview, string? ETag, DateTimeOffset FetchedAt);

    internal sealed record ExchangeLine(string Id, string Name, decimal PrimaryValue, decimal Volume, string? Icon = null, PriceTrend? Trend = null);

    private const string ImageCdn = "https://web.poecdn.com";

    internal sealed record ExchangeOverview(string PrimaryId, string PrimaryName, IReadOnlyList<ExchangeLine> Lines, DateTimeOffset FetchedAt)
    {
        // Built on first lookup and carried over by "with" copies (a 304 refresh keeps the same lines). A race only builds
        // the same index twice.
        private LineIndex? _index;

        private LineIndex Index => _index ??= LineIndex.Build(Lines);

        /// <summary>First line with this name (case-insensitive); null when not listed. O(1) instead of a scan per lookup.</summary>
        public ExchangeLine? Find(string name) => Index.ByName.GetValueOrDefault(name);

        /// <summary>Art of the first line with this name that has any; null when none does.</summary>
        public string? FindIcon(string name) => Index.Icons.GetValueOrDefault(name);
    }

    internal sealed class LineIndex
    {
        private LineIndex(Dictionary<string, ExchangeLine> byName, Dictionary<string, string> icons)
        {
            ByName = byName;
            Icons = icons;
        }

        public Dictionary<string, ExchangeLine> ByName { get; }

        public Dictionary<string, string> Icons { get; }

        public static LineIndex Build(IReadOnlyList<ExchangeLine> lines)
        {
            var byName = new Dictionary<string, ExchangeLine>(lines.Count, StringComparer.OrdinalIgnoreCase);
            var icons = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var line in lines)
            {
                byName.TryAdd(line.Name, line);
                if (line.Icon is not null)
                {
                    icons.TryAdd(line.Name, line.Icon);
                }
            }

            return new LineIndex(byName, icons);
        }
    }

    private sealed record RatesMemo(ExchangeOverview Currency, ExchangeOverview?[] Others, CurrencyRates Rates);

    /// <summary>One stash overview line: a name at one item level band ("levelRequired"), valued in Chaos Orbs.</summary>
    internal sealed record StashLine(string Name, int Level, decimal ChaosValue, int Listings, string? Icon, PriceTrend? Trend = null);

    internal sealed record StashOverview(IReadOnlyList<StashLine> Lines, DateTimeOffset FetchedAt);

    private const string StashValueCurrency = "Chaos Orb";

    public async Task<CurrencyRates> GetCurrencyRatesAsync(IGameModule game, string league, CancellationToken cancellationToken)
    {
        var overview = await GetOverviewAsync(game, league, "Currency", cancellationToken).ConfigureAwait(false);
        if (overview is null)
        {
            return CurrencyRates.Empty(game.DefaultValuationCurrency);
        }

        // Shards and other exchange categories are valued in the same primary currency: whatever is downloaded counts.
        var others = OtherOverviews(game, league);
        var memoKey = RatesKey(game, league);
        if (_rates.TryGetValue(memoKey, out var memo) && ReferenceEquals(memo.Currency, overview) && SameOverviews(memo.Others, others))
        {
            return memo.Rates;
        }

        var rates = BuildRates(game, overview, others);
        _rates[memoKey] = new RatesMemo(overview, others, rates);
        return rates;
    }

    private CurrencyRates BuildRates(IGameModule game, ExchangeOverview overview, ExchangeOverview?[] others)
    {
        var capacity = overview.Lines.Count * 2;
        foreach (var other in others)
        {
            capacity += other?.Lines.Count ?? 0;
        }

        var values = new List<KeyValuePair<string, decimal>>(capacity);
        foreach (var line in overview.Lines)
        {
            values.Add(new(line.Name, line.PrimaryValue));
            values.Add(new(line.Id, line.PrimaryValue));
        }

        // Also expose trade ids ("exalted") under their display names when poe.ninja ids differ.
        foreach (var (tradeId, name) in game.TradeCurrencyNames)
        {
            if (overview.Find(name) is { } match)
            {
                values.Add(new(tradeId, match.PrimaryValue));
            }
        }

        foreach (var other in others)
        {
            if (other is null)
            {
                continue;
            }

            foreach (var line in other.Lines)
            {
                values.Add(new(line.Name, line.PrimaryValue));
            }
        }

        return new CurrencyRates(overview.PrimaryName, values, overview.FetchedAt, Name);
    }

    /// <summary>Cached overviews of every exchange category except "Currency", in category order (null when not downloaded).</summary>
    private ExchangeOverview?[] OtherOverviews(IGameModule game, string league)
    {
        var types = game.NinjaExchangeTypes;
        var result = new ExchangeOverview?[types.Count];
        for (var i = 0; i < types.Count; i++)
        {
            if (types[i] != "Currency" && _cache.TryGetValue(Key(game, league, types[i]), out var cached))
            {
                result[i] = cached.Overview;
            }
        }

        return result;
    }

    private static bool SameOverviews(ExchangeOverview?[] a, ExchangeOverview?[] b)
    {
        if (a.Length != b.Length)
        {
            return false;
        }

        for (var i = 0; i < a.Length; i++)
        {
            if (!ReferenceEquals(a[i], b[i]))
            {
                return false;
            }
        }

        return true;
    }

    public async Task<PriceEstimate?> GetBulkPriceAsync(IGameModule game, string league, ParsedItem item, string valuationCurrency, CancellationToken cancellationToken)
    {
        var rates = await GetCurrencyRatesAsync(game, league, cancellationToken).ConfigureAwait(false);
        if (StashOverviewType(game.Game, item) is { } stashType)
        {
            var stash = await GetStashOverviewAsync(game, league, stashType, cancellationToken).ConfigureAwait(false);
            return stash is not null && PickBand(stash.Lines, item.BaseType, item.ItemLevel) is { } band
                ? StashEstimate(band, stash.FetchedAt, rates, valuationCurrency)
                : null;
        }

        // 1. The overview the base name points to: one request for every routed item.
        var preferred = PreferredType(game, item);
        var found = Estimate(await GetOverviewAsync(game, league, preferred, cancellationToken).ConfigureAwait(false), item, rates, valuationCurrency);
        if (found is not null)
        {
            return found;
        }

        // 2. Overviews already downloaded for this league: no request at all.
        List<string>? missing = null;
        var now = time.GetUtcNow();
        foreach (var type in game.NinjaExchangeTypes)
        {
            if (type == preferred)
            {
                continue;
            }

            if (_cache.TryGetValue(Key(game, league, type), out var cached) && now - cached.FetchedAt < FreshFor)
            {
                if (Estimate(cached.Overview, item, rates, valuationCurrency) is { } hit)
                {
                    return hit;
                }
            }
            else
            {
                (missing ??= new List<string>(game.NinjaExchangeTypes.Count)).Add(type);
            }
        }

        // 3. Only then the remaining categories, in order.
        if (missing is not null)
        {
            foreach (var type in missing)
            {
                var overview = await GetOverviewAsync(game, league, type, cancellationToken).ConfigureAwait(false);
                if (Estimate(overview, item, rates, valuationCurrency) is { } hit)
                {
                    return hit;
                }
            }
        }

        return null;
    }

    private PriceEstimate? Estimate(ExchangeOverview? overview, ParsedItem item, CurrencyRates rates, string valuationCurrency)
    {
        if (overview is null)
        {
            return null;
        }

        var line = overview.Find(item.BaseType);
        if (line is null)
        {
            return null;
        }

        var currency = valuationCurrency;
        if (!rates.TryConvert(line.PrimaryValue, overview.PrimaryName, valuationCurrency, out var value))
        {
            value = line.PrimaryValue;
            currency = overview.PrimaryName;
        }

        var confidence = line.Volume switch
        {
            >= 1000m => EstimateConfidence.High,
            >= 50m => EstimateConfidence.Medium,
            _ => EstimateConfidence.Low,
        };
        return new PriceEstimate(currency, value, value, value, value, 0, 0, confidence, overview.FetchedAt, false, $"{Name} exchange", line.Trend);
    }

    private PriceEstimate StashEstimate(StashLine band, DateTimeOffset fetchedAt, CurrencyRates rates, string valuationCurrency)
    {
        var currency = valuationCurrency;
        if (!rates.TryConvert(band.ChaosValue, StashValueCurrency, valuationCurrency, out var value))
        {
            value = band.ChaosValue;
            currency = StashValueCurrency;
        }

        var confidence = band.Listings switch
        {
            >= 100 => EstimateConfidence.High,
            >= 10 => EstimateConfidence.Medium,
            _ => EstimateConfidence.Low,
        };
        // Overviews without item level bands (invitations, vials) carry level 0: no band to name.
        var source = band.Level > 0 ? $"{Name} item level {band.Level}+" : $"{Name} listings";
        return new PriceEstimate(currency, value, value, value, value, 0, 0, confidence, fetchedAt, false, source, band.Trend);
    }

    /// <summary>
    /// PoE 1 stash overviews that price stackable or fragment-like items poe.ninja does not list on the exchange. Each is
    /// routed by name, so a lookup costs at most one request and nothing else walks these overviews.
    /// </summary>
    internal static readonly string[] Poe1StashBulkTypes = ["Wombgift", "Invitation", "Vial", "Incubator", "Memory"];

    /// <summary>
    /// poe.ninja stash overview that prices the item (per item level band where it has bands), or null when it is priced
    /// on the exchange: wombgifts by category; "Incandescent Invitation", "Vial of Dominance", "Diviner's Incubator" and
    /// "Alva's Memory" by name.
    /// </summary>
    internal static string? StashOverviewType(GameId game, ParsedItem item)
    {
        if (game != GameId.Poe1)
        {
            return null;
        }

        if (item.Category == ItemCategory.Wombgift)
        {
            return "Wombgift";
        }

        var name = item.BaseType;
        if (name.EndsWith(" Invitation", StringComparison.Ordinal))
        {
            return "Invitation";
        }

        if (name.StartsWith("Vial of ", StringComparison.Ordinal))
        {
            return "Vial";
        }

        if (name.EndsWith(" Incubator", StringComparison.Ordinal))
        {
            return "Incubator";
        }

        return name.Contains("'s Memory", StringComparison.Ordinal) ? "Memory" : null;
    }

    /// <summary>
    /// The item's band: the highest "levelRequired" at or below its item level (item level 83 → the 75 band, 84 → 84).
    /// Below the lowest band the lowest one; without an item level the most listed band.
    /// </summary>
    internal static StashLine? PickBand(IReadOnlyList<StashLine> lines, string name, int? itemLevel)
    {
        StashLine? best = null, lowest = null, mostListed = null;
        foreach (var line in lines)
        {
            if (!string.Equals(line.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (lowest is null || line.Level < lowest.Level)
            {
                lowest = line;
            }

            if (mostListed is null || line.Listings > mostListed.Listings)
            {
                mostListed = line;
            }

            if (itemLevel is { } ilvl && line.Level <= ilvl && (best is null || line.Level > best.Level))
            {
                best = line;
            }
        }

        return itemLevel is null ? mostListed : best ?? lowest;
    }

    public string? GetCachedIconUrl(IGameModule game, string league, string name)
    {
        // Cache-only lookup across the exchange categories that were already downloaded for this league.
        foreach (var type in game.NinjaExchangeTypes)
        {
            if (_cache.TryGetValue(Key(game, league, type), out var cached) && cached.Overview.FindIcon(name) is { } icon)
            {
                return icon;
            }
        }

        if (game.Game != GameId.Poe1)
        {
            return null;
        }

        foreach (var type in Poe1StashBulkTypes)
        {
            if (!_stashCache.TryGetValue(Key(game, league, type), out var stash))
            {
                continue;
            }

            foreach (var line in stash.Lines)
            {
                if (line.Icon is not null && string.Equals(line.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    return line.Icon;
                }
            }
        }

        return null;
    }

    public Task<IReadOnlyDictionary<string, string>> GetUniqueIconsAsync(IGameModule game, string league, ParsedItem item, CancellationToken cancellationToken)
    {
        var type = UniqueOverviewType(game.Game, item);
        if (type is null)
        {
            return NoIconsTask;
        }

        // Art is the same in every league, so one map per game and group serves all leagues.
        var key = $"{game.Game}|{type}";
        var task = _uniqueIcons.GetOrAdd(key, k => new Lazy<Task<IReadOnlyDictionary<string, string>>>(
            () => Task.Run(() => LoadUniqueIconsAsync(game, league, type, k)))).Value;
        return task.IsCompleted ? task : task.WaitAsync(cancellationToken);
    }

    /// <summary>poe.ninja stash overview type holding the item's uniques, or null when it has none.</summary>
    internal static string? UniqueOverviewType(GameId game, ParsedItem item)
    {
        var poe2 = game == GameId.Poe2;
        switch (item.Category)
        {
            case ItemCategory.Jewel:
                return poe2 ? "UniqueJewels" : "UniqueJewel";
            case ItemCategory.Flask:
                return poe2 ? "UniqueFlasks" : "UniqueFlask";
            case ItemCategory.Charm:
                return poe2 ? "UniqueCharms" : null;
            case ItemCategory.Map:
                return poe2 ? null : "UniqueMap";
            case ItemCategory.Relic:
                return poe2 ? "UniqueSanctumRelics" : "UniqueRelic";
            case ItemCategory.Tablet:
                return poe2 ? "UniqueTablets" : null;
            case ItemCategory.Equipment:
                break;
            default:
                return null;
        }

        var cls = item.ItemClass;
        if (string.IsNullOrEmpty(cls))
        {
            return null;
        }

        if (AccessoryClasses.Contains(cls))
        {
            return poe2 ? "UniqueAccessories" : "UniqueAccessory";
        }

        if (ArmourClasses.Contains(cls))
        {
            return poe2 ? "UniqueArmours" : "UniqueArmour";
        }

        if (cls.Contains("Tincture", StringComparison.OrdinalIgnoreCase))
        {
            return poe2 ? null : "UniqueTincture";
        }

        return poe2 ? "UniqueWeapons" : "UniqueWeapon";
    }

    /// <summary>
    /// The overview carries prices for every listed unique (MBs for armours); only the name → icon map is kept, in
    /// memory and on disk, so later sessions read a few KB and the overview is downloaded at most once a week.
    /// </summary>
    private async Task<IReadOnlyDictionary<string, string>> LoadUniqueIconsAsync(IGameModule game, string league, string type, string key)
    {
        var cachePath = Path.Combine(paths.CacheDirectory, $"ninja-unique-icons-{game.NinjaSegment}-{type}.json");
        var exists = File.Exists(cachePath);
        if (exists && time.GetUtcNow() - File.GetLastWriteTimeUtc(cachePath) < UniqueIconsMaxAge
            && await ReadIconCacheAsync(cachePath).ConfigureAwait(false) is { Count: > 0 } cached)
        {
            return cached;
        }

        try
        {
            var baseUrl = settings.Current.Trade.NinjaBaseUrl;
            baseUrl = string.IsNullOrWhiteSpace(baseUrl) ? DefaultBaseUrl : baseUrl.TrimEnd('/');
            var url = $"{baseUrl}/{game.NinjaSegment}/api/economy/stash/current/item/overview?league={Uri.EscapeDataString(league)}&type={Uri.EscapeDataString(type)}";
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false);
            if (response.IsSuccessStatusCode)
            {
                await using var stream = await response.Content.ReadAsStreamAsync(cts.Token).ConfigureAwait(false);
                using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cts.Token).ConfigureAwait(false);
                var icons = ParseUniqueIcons(doc.RootElement);
                if (icons.Count > 0)
                {
                    await WriteIconCacheAsync(cachePath, icons).ConfigureAwait(false);
                    return icons;
                }
            }
            else
            {
                logger.LogInformation("poe.ninja {Type} overview returned {Status}", type, (int)response.StatusCode);
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException or IOException)
        {
            logger.LogWarning(ex, "poe.ninja {Type} overview request failed; using cached unique icons if present", type);
        }

        if (exists && await ReadIconCacheAsync(cachePath).ConfigureAwait(false) is { Count: > 0 } stale)
        {
            return stale;
        }

        _uniqueIcons.TryRemove(key, out _); // allow a later retry
        return NoIcons;
    }

    /// <summary>Reads lines[].name / lines[].icon. Variants share a name; the first listed art is kept.</summary>
    internal static IReadOnlyDictionary<string, string> ParseUniqueIcons(JsonElement root)
    {
        if (!root.TryGetProperty("lines", out var lines) || lines.ValueKind != JsonValueKind.Array)
        {
            return NoIcons;
        }

        var map = new Dictionary<string, string>(lines.GetArrayLength(), StringComparer.OrdinalIgnoreCase);
        foreach (var line in lines.EnumerateArray())
        {
            if (line.ValueKind == JsonValueKind.Object
                && line.TryGetProperty("name", out var nm) && nm.ValueKind == JsonValueKind.String && nm.GetString() is { Length: > 0 } name
                && !map.ContainsKey(name))
            {
                AddIcon(map, name, line);
            }
        }

        return map.Count == 0 ? NoIcons : map.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);
    }

    private async Task<IReadOnlyDictionary<string, string>?> ReadIconCacheAsync(string path)
    {
        try
        {
            await using var stream = File.OpenRead(path);
            using var doc = await JsonDocument.ParseAsync(stream).ConfigureAwait(false);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in doc.RootElement.EnumerateObject())
            {
                if (p.Value.ValueKind == JsonValueKind.String && p.Value.GetString() is { Length: > 0 } icon)
                {
                    map[p.Name] = icon;
                }
            }

            return map.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            logger.LogDebug(ex, "Cached unique icons unreadable");
            return null;
        }
    }

    private async Task WriteIconCacheAsync(string path, IReadOnlyDictionary<string, string> icons)
    {
        var temp = $"{path}.{Environment.ProcessId}.tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await using (var stream = File.Create(temp))
            await using (var writer = new Utf8JsonWriter(stream))
            {
                writer.WriteStartObject();
                foreach (var (name, icon) in icons)
                {
                    writer.WriteString(name, icon);
                }

                writer.WriteEndObject();
            }

            File.Move(temp, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogDebug(ex, "Could not cache unique icons on disk");
        }
    }

    /// <summary>
    /// The exchange overview that lists the item, from its category and, for plain currency, its base name: a routed
    /// item is found with one request instead of walking every category before it.
    /// </summary>
    internal static string PreferredType(IGameModule game, ParsedItem item)
    {
        var poe2 = game.Game == GameId.Poe2;
        return item.Category switch
        {
            ItemCategory.Essence => poe2 ? "Essences" : "Essence",
            ItemCategory.Fragment => poe2 ? "Fragments" : "Fragment",
            ItemCategory.Scarab => "Scarab",
            ItemCategory.DivinationCard => "DivinationCard",
            ItemCategory.Rune => "Runes",
            ItemCategory.SoulCore => poe2 ? "SoulCores" : "Currency", // PoE 1 lists its soul cores with currency
            ItemCategory.Omen => poe2 ? "Ritual" : "Omen",
            ItemCategory.Tattoo => "Tattoo",
            ItemCategory.Runegraft => "Runegraft",
            _ => poe2 ? Poe2CurrencyType(item.BaseType) : Poe1CurrencyType(item.BaseType),
        };
    }

    /// <summary>PoE 1 stackable currency by base name: "Allflame Ember of Toads" → AllflameEmber, "Runic Astrolabe" → Astrolabe.</summary>
    internal static string Poe1CurrencyType(string baseType)
    {
        if (baseType.StartsWith("Allflame Ember of ", StringComparison.Ordinal))
        {
            return "AllflameEmber";
        }

        if (baseType.EndsWith(" Astrolabe", StringComparison.Ordinal))
        {
            return "Astrolabe";
        }

        if (Poe1Artifacts.Contains(baseType))
        {
            return "Artifact";
        }

        if (baseType.EndsWith(" Fossil", StringComparison.Ordinal))
        {
            return "Fossil";
        }

        if (baseType.EndsWith(" Resonator", StringComparison.Ordinal))
        {
            return "Resonator";
        }

        if (baseType.EndsWith(" Oil", StringComparison.Ordinal))
        {
            return "Oil";
        }

        return baseType.EndsWith("Delirium Orb", StringComparison.Ordinal) ? "DeliriumOrb" : "Currency";
    }

    /// <summary>PoE 2 stackable currency by base name: "Adaptive Alloy" → Verisium, "Distilled Ire" → Delirium.</summary>
    internal static string Poe2CurrencyType(string baseType)
    {
        if (baseType.EndsWith(" Alloy", StringComparison.Ordinal) || baseType.EndsWith("Verisium", StringComparison.Ordinal)
            || baseType.EndsWith(" Starlit Ore", StringComparison.Ordinal) || baseType.Contains("'s Crest of ", StringComparison.Ordinal))
        {
            return "Verisium";
        }

        if (baseType.EndsWith(" Catalyst", StringComparison.Ordinal))
        {
            return "Breach";
        }

        if (baseType.StartsWith("Distilled ", StringComparison.Ordinal))
        {
            return "Delirium";
        }

        return baseType.EndsWith(" Artifact", StringComparison.Ordinal) || baseType.Equals("Exotic Coinage", StringComparison.Ordinal)
            ? "Expedition"
            : "Currency";
    }

    internal async Task<ExchangeOverview?> GetOverviewAsync(IGameModule game, string league, string type, CancellationToken cancellationToken)
    {
        var key = Key(game, league, type);
        if (_cache.TryGetValue(key, out var cached) && time.GetUtcNow() - cached.FetchedAt < FreshFor)
        {
            return cached.Overview;
        }

        var lazy = _inflight.GetOrAdd(key, _ => new Lazy<Task<ExchangeOverview?>>(() => FetchAsync(game, league, type, key)));
        return await lazy.Value.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task<ExchangeOverview?> FetchAsync(IGameModule game, string league, string type, string key)
    {
        _cache.TryGetValue(key, out var cached);
        try
        {
            var baseUrl = settings.Current.Trade.NinjaBaseUrl;
            baseUrl = string.IsNullOrWhiteSpace(baseUrl) ? DefaultBaseUrl : baseUrl.TrimEnd('/');
            var url = $"{baseUrl}/{game.NinjaSegment}/api/economy/exchange/current/overview?league={Uri.EscapeDataString(league)}&type={Uri.EscapeDataString(type)}";
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            if (cached?.ETag is { } etag)
            {
                request.Headers.IfNoneMatch.Add(EntityTagHeaderValue.Parse(etag));
            }

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false);
            var now = time.GetUtcNow();
            if (response.StatusCode == HttpStatusCode.NotModified && cached is not null)
            {
                var refreshed = cached with { FetchedAt = now, Overview = cached.Overview with { FetchedAt = now } };
                _cache[key] = refreshed;
                return refreshed.Overview;
            }

            if (!response.IsSuccessStatusCode)
            {
                logger.LogInformation("poe.ninja {Type} returned {Status}", type, (int)response.StatusCode);
                return cached?.Overview;
            }

            await using var stream = await response.Content.ReadAsStreamAsync(cts.Token).ConfigureAwait(false);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cts.Token).ConfigureAwait(false);
            var overview = ParseOverview(doc.RootElement, game, now);
            if (overview is null)
            {
                return cached?.Overview;
            }

            _cache[key] = new CachedOverview(overview, response.Headers.ETag?.ToString(), now);
            return overview;
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException)
        {
            logger.LogWarning(ex, "poe.ninja {Type} request failed", type);
            return cached?.Overview;
        }
        finally
        {
            _inflight.TryRemove(key, out _);
        }
    }

    internal async Task<StashOverview?> GetStashOverviewAsync(IGameModule game, string league, string type, CancellationToken cancellationToken)
    {
        var key = Key(game, league, type);
        if (_stashCache.TryGetValue(key, out var cached) && time.GetUtcNow() - cached.FetchedAt < FreshFor)
        {
            return cached;
        }

        var lazy = _stashInflight.GetOrAdd(key, _ => new Lazy<Task<StashOverview?>>(() => FetchStashAsync(game, league, type, key)));
        return await lazy.Value.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task<StashOverview?> FetchStashAsync(IGameModule game, string league, string type, string key)
    {
        _stashCache.TryGetValue(key, out var cached);
        try
        {
            var baseUrl = settings.Current.Trade.NinjaBaseUrl;
            baseUrl = string.IsNullOrWhiteSpace(baseUrl) ? DefaultBaseUrl : baseUrl.TrimEnd('/');
            var url = $"{baseUrl}/{game.NinjaSegment}/api/economy/stash/current/item/overview?league={Uri.EscapeDataString(league)}&type={Uri.EscapeDataString(type)}";
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                logger.LogInformation("poe.ninja {Type} overview returned {Status}", type, (int)response.StatusCode);
                return cached;
            }

            await using var stream = await response.Content.ReadAsStreamAsync(cts.Token).ConfigureAwait(false);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cts.Token).ConfigureAwait(false);
            var overview = new StashOverview(ParseStashLines(doc.RootElement), time.GetUtcNow());
            _stashCache[key] = overview;
            return overview;
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException)
        {
            logger.LogWarning(ex, "poe.ninja {Type} overview request failed", type);
            return cached;
        }
        finally
        {
            _stashInflight.TryRemove(key, out _);
        }
    }

    /// <summary>Reads lines[].name / levelRequired / chaosValue / listingCount / icon; lines without a value are skipped.</summary>
    internal static IReadOnlyList<StashLine> ParseStashLines(JsonElement root)
    {
        if (!root.TryGetProperty("lines", out var lines) || lines.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var result = new List<StashLine>(lines.GetArrayLength());
        foreach (var line in lines.EnumerateArray())
        {
            if (line.ValueKind != JsonValueKind.Object
                || !line.TryGetProperty("name", out var nm) || nm.ValueKind != JsonValueKind.String || nm.GetString() is not { Length: > 0 } name
                || !line.TryGetProperty("chaosValue", out var cv) || cv.ValueKind != JsonValueKind.Number || !cv.TryGetDecimal(out var chaos))
            {
                continue;
            }

            var level = line.TryGetProperty("levelRequired", out var lr) && lr.ValueKind == JsonValueKind.Number && lr.TryGetInt32(out var l) ? l : 0;
            var listings = line.TryGetProperty("listingCount", out var lc) && lc.ValueKind == JsonValueKind.Number && lc.TryGetInt32(out var c) ? c : 0;
            var icon = line.TryGetProperty("icon", out var ic) && ic.ValueKind == JsonValueKind.String ? ic.GetString() : null;
            // Thinly traded lines only carry the low-confidence sparkline.
            var trend = ParseSparkline(line, "sparkline") ?? ParseSparkline(line, "lowConfidenceSparkline");
            result.Add(new StashLine(name, level, chaos, listings, string.IsNullOrWhiteSpace(icon) ? null : icon.StartsWith('/') ? ImageCdn + icon : icon, trend));
        }

        return result;
    }

    internal static ExchangeOverview? ParseOverview(JsonElement root, IGameModule game, DateTimeOffset now)
    {
        if (!root.TryGetProperty("lines", out var lines) || lines.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var icons = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string? primaryId = null;
        if (root.TryGetProperty("core", out var core) && core.ValueKind == JsonValueKind.Object)
        {
            primaryId = core.TryGetProperty("primary", out var p) ? p.GetString() : null;
            if (core.TryGetProperty("items", out var items))
            {
                if (items.ValueKind == JsonValueKind.Array)
                {
                    foreach (var it in items.EnumerateArray())
                    {
                        if (it.TryGetProperty("id", out var iid) && it.TryGetProperty("name", out var nm) && iid.GetString() is { } i && nm.GetString() is { } n)
                        {
                            names[i] = n;
                            AddIcon(icons, i, it);
                        }
                    }
                }
                else if (items.ValueKind == JsonValueKind.Object)
                {
                    foreach (var prop in items.EnumerateObject())
                    {
                        if (prop.Value.ValueKind == JsonValueKind.Object && prop.Value.TryGetProperty("name", out var nm) && nm.GetString() is { } n)
                        {
                            names[prop.Name] = n;
                            AddIcon(icons, prop.Name, prop.Value);
                        }
                    }
                }
            }
        }

        // Exchange endpoints may also embed items next to lines.
        if (root.TryGetProperty("items", out var rootItems) && rootItems.ValueKind == JsonValueKind.Array)
        {
            foreach (var it in rootItems.EnumerateArray())
            {
                if (it.TryGetProperty("id", out var iid) && it.TryGetProperty("name", out var nm) && iid.GetString() is { } i && nm.GetString() is { } n)
                {
                    names.TryAdd(i, n);
                    AddIcon(icons, i, it);
                }
            }
        }

        var result = new List<ExchangeLine>(lines.GetArrayLength());
        foreach (var line in lines.EnumerateArray())
        {
            var id = line.TryGetProperty("id", out var idEl) ? idEl.GetString() : null;
            if (id is null || !line.TryGetProperty("primaryValue", out var pv) || !pv.TryGetDecimal(out var value))
            {
                continue;
            }

            var volume = line.TryGetProperty("volumePrimaryValue", out var vol) && vol.TryGetDecimal(out var v) ? v : 0m;
            var name = names.GetValueOrDefault(id) ?? game.TradeCurrencyNames.GetValueOrDefault(id) ?? id;
            result.Add(new ExchangeLine(id, name, value, volume, icons.GetValueOrDefault(id), ParseSparkline(line, "sparkline")));
        }

        primaryId ??= game.Game == GameId.Poe2 ? "exalted" : "chaos";
        var primaryName = names.GetValueOrDefault(primaryId) ?? game.TradeCurrencyNames.GetValueOrDefault(primaryId) ?? game.DefaultValuationCurrency;
        return new ExchangeOverview(primaryId, primaryName, result, now);
    }

    /// <summary>Longest sparkline read without a heap buffer (poe.ninja sends 7 days).</summary>
    private const int StackSparkline = 16;

    /// <summary>
    /// Reads a line's {"totalChange": -5.97, "data": [0, -35.77, ..., -5.97]} (cumulative % change, one value per day,
    /// null for a day without data). Null when the line has no usable sparkline.
    /// </summary>
    internal static PriceTrend? ParseSparkline(JsonElement line, string property)
    {
        if (!line.TryGetProperty(property, out var spark) || spark.ValueKind != JsonValueKind.Object
            || !spark.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var length = data.GetArrayLength();
        if (length < PriceTrend.MinPoints)
        {
            return null;
        }

        Span<double?> values = length <= StackSparkline ? stackalloc double?[length] : new double?[length];
        var i = 0;
        foreach (var d in data.EnumerateArray())
        {
            values[i++] = d.ValueKind == JsonValueKind.Number && d.TryGetDouble(out var v) ? v : null;
        }

        double? total = spark.TryGetProperty("totalChange", out var tc) && tc.ValueKind == JsonValueKind.Number && tc.TryGetDouble(out var t) ? t : null;
        return PriceTrend.FromSparkline(total, values);
    }

    private static void AddIcon(Dictionary<string, string> icons, string id, JsonElement item)
    {
        if (icons.ContainsKey(id))
        {
            return;
        }

        var raw = item.TryGetProperty("image", out var img) && img.ValueKind == JsonValueKind.String ? img.GetString()
            : item.TryGetProperty("icon", out var ic) && ic.ValueKind == JsonValueKind.String ? ic.GetString()
            : null;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return;
        }

        // poe.ninja serves CDN-relative paths ("/gen/image/..."); trade-style absolute URLs are kept as-is.
        icons[id] = raw.StartsWith('/') ? ImageCdn + raw : raw;
    }

    private static string Key(IGameModule game, string league, string type) => $"{game.Game}|{league}|{type}";

    private static string RatesKey(IGameModule game, string league) => $"{game.Game}|{league}";
}
