using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Text.Json;
using ExileLens.Application.Games;
using ExileLens.Application.Market;
using ExileLens.Application.Storage;
using ExileLens.Core.Items;
using ExileLens.Core.Trade;
using ExileLens.Infrastructure.Http;
using Microsoft.Extensions.Logging;

namespace ExileLens.Infrastructure.Trade;

/// <summary>The two compact maps kept from the trade item list.</summary>
internal sealed record TradeItemData(IReadOnlyDictionary<string, string[]> Uniques, IReadOnlyDictionary<string, TradeTypeVariant> Gems);

/// <summary>
/// The two compact maps kept from the trade static data: "Currency" group id → icon (price currencies) and item name →
/// icon for every group (header art of exchange-style items).
/// </summary>
internal sealed record StaticIcons(IReadOnlyDictionary<string, string> Currency, IReadOnlyDictionary<string, string> Items);

/// <summary>
/// League list and trade stat definitions. Stats (~1 MB) are cached on disk per game and refreshed at most
/// once a day; the cached copy keeps price checks working offline or when the endpoint is rate limited.
/// </summary>
public sealed class TradeDataProvider(HttpClient http, RateLimiter limiter, IAppPaths paths, TimeProvider time, ILogger<TradeDataProvider> logger)
    : ITradeDataProvider
{
    private static readonly TimeSpan StatsMaxAge = TimeSpan.FromHours(24);
    private static readonly TimeSpan StaticIconsMaxAge = TimeSpan.FromDays(7);
    private static readonly TimeSpan UniquesMaxAge = TimeSpan.FromHours(24);
    private static readonly IReadOnlyDictionary<string, string> NoIcons = FrozenDictionary<string, string>.Empty;
    private static readonly IReadOnlyDictionary<string, string[]> NoUniques = FrozenDictionary<string, string[]>.Empty;
    private static readonly IReadOnlyDictionary<string, TradeTypeVariant> NoGems = FrozenDictionary<string, TradeTypeVariant>.Empty;
    private const string ImageHost = "https://web.poecdn.com";
    private readonly ConcurrentDictionary<GameId, Lazy<Task<StatIndex?>>> _stats = new();
    private static readonly StaticIcons NoStaticIcons = new(NoIcons, NoIcons);
    private readonly ConcurrentDictionary<GameId, Lazy<Task<StaticIcons>>> _staticIcons = new();
    private readonly ConcurrentDictionary<GameId, Lazy<Task<TradeItemData>>> _items = new();

    public async Task<IReadOnlyList<LeagueInfo>> GetLeaguesAsync(IGameModule game, CancellationToken cancellationToken)
    {
        var endpoint = $"{game.TradeApiSegment}:data";
        await limiter.AcquireAsync(endpoint, cancellationToken).ConfigureAwait(false);
        using var response = await http.GetAsync($"{OfficialTradeClient.BaseUrl}/api/{game.TradeApiSegment}/data/leagues", cancellationToken).ConfigureAwait(false);
        limiter.Observe(endpoint, response.Headers, (int)response.StatusCode);
        if (!response.IsSuccessStatusCode)
        {
            throw new MarketUnavailableException($"League list unavailable ({(int)response.StatusCode}).");
        }

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
        return ParseLeagues(doc.RootElement, game.TradeRealmSegment ?? "pc");
    }

    public Task<StatIndex?> GetStatIndexAsync(IGameModule game, CancellationToken cancellationToken)
    {
        var lazy = _stats.GetOrAdd(game.Game, _ => new Lazy<Task<StatIndex?>>(() => LoadStatsAsync(game)));
        return lazy.Value.WaitAsync(cancellationToken);
    }

    private async Task<StatIndex?> LoadStatsAsync(IGameModule game)
    {
        var cachePath = Path.Combine(paths.CacheDirectory, $"trade-stats-{game.NinjaSegment}.json");
        var fresh = File.Exists(cachePath) && time.GetUtcNow() - File.GetLastWriteTimeUtc(cachePath) < StatsMaxAge;
        if (!fresh)
        {
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                var endpoint = $"{game.TradeApiSegment}:data";
                await limiter.AcquireAsync(endpoint, cts.Token).ConfigureAwait(false);
                using var response = await http.GetAsync($"{OfficialTradeClient.BaseUrl}/api/{game.TradeApiSegment}/data/stats", cts.Token).ConfigureAwait(false);
                limiter.Observe(endpoint, response.Headers, (int)response.StatusCode);
                if (response.IsSuccessStatusCode)
                {
                    var bytes = await response.Content.ReadAsByteArrayAsync(cts.Token).ConfigureAwait(false);
                    var temp = cachePath + ".tmp";
                    await File.WriteAllBytesAsync(temp, bytes, cts.Token).ConfigureAwait(false);
                    File.Move(temp, cachePath, overwrite: true);
                }
                else
                {
                    logger.LogWarning("Trade stats returned {Status}; using cached copy if present", (int)response.StatusCode);
                }
            }
            catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or TradeRateLimitedException or IOException)
            {
                logger.LogWarning(ex, "Trade stats refresh failed; using cached copy if present");
            }
        }

        if (!File.Exists(cachePath))
        {
            _stats.TryRemove(game.Game, out _); // allow a later retry
            return null;
        }

        try
        {
            await using var stream = File.OpenRead(cachePath);
            using var doc = await JsonDocument.ParseAsync(stream).ConfigureAwait(false);
            return new StatIndex(ParseStats(doc.RootElement));
        }
        catch (JsonException ex)
        {
            logger.LogWarning(ex, "Cached trade stats are corrupt; deleting");
            File.Delete(cachePath);
            _stats.TryRemove(game.Game, out _);
            return null;
        }
    }

    public async Task<IReadOnlyDictionary<string, string>> GetCurrencyIconsAsync(IGameModule game, CancellationToken cancellationToken) =>
        (await GetStaticIconsAsync(game, cancellationToken).ConfigureAwait(false)).Currency;

    public async Task<IReadOnlyDictionary<string, string>> GetItemIconsAsync(IGameModule game, CancellationToken cancellationToken) =>
        (await GetStaticIconsAsync(game, cancellationToken).ConfigureAwait(false)).Items;

    /// <summary>Both icon maps come from one static-data download, shared by every caller.</summary>
    private Task<StaticIcons> GetStaticIconsAsync(IGameModule game, CancellationToken cancellationToken)
    {
        var lazy = _staticIcons.GetOrAdd(game.Game, _ => new Lazy<Task<StaticIcons>>(() => LoadStaticIconsAsync(game)));
        return lazy.Value.WaitAsync(cancellationToken);
    }

    /// <summary>
    /// Only the compact icon maps are kept on disk (the full static data is several hundred KB), so later starts read a
    /// few KB and the endpoint is hit at most once a week.
    /// </summary>
    private async Task<StaticIcons> LoadStaticIconsAsync(IGameModule game)
    {
        var currencyPath = Path.Combine(paths.CacheDirectory, $"trade-currency-icons-{game.NinjaSegment}.json");
        var itemsPath = Path.Combine(paths.CacheDirectory, $"trade-item-icons-{game.NinjaSegment}.json");
        var now = time.GetUtcNow();
        if (IsFresh(currencyPath, now) && IsFresh(itemsPath, now)
            && await ReadIconCacheAsync(currencyPath).ConfigureAwait(false) is { Count: > 0 } cachedCurrency
            && await ReadIconCacheAsync(itemsPath).ConfigureAwait(false) is { Count: > 0 } cachedItems)
        {
            return new StaticIcons(cachedCurrency, cachedItems);
        }

        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var endpoint = $"{game.TradeApiSegment}:data";
            await limiter.AcquireAsync(endpoint, cts.Token).ConfigureAwait(false);
            using var response = await http.GetAsync($"{OfficialTradeClient.BaseUrl}/api/{game.TradeApiSegment}/data/static", HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false);
            limiter.Observe(endpoint, response.Headers, (int)response.StatusCode);
            if (response.IsSuccessStatusCode)
            {
                await using var stream = await response.Content.ReadAsStreamAsync(cts.Token).ConfigureAwait(false);
                using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cts.Token).ConfigureAwait(false);
                var currency = ParseCurrencyIcons(doc.RootElement);
                var items = ParseItemIcons(doc.RootElement);
                if (currency.Count > 0 || items.Count > 0)
                {
                    await WriteIconCacheAsync(currencyPath, currency).ConfigureAwait(false);
                    await WriteIconCacheAsync(itemsPath, items).ConfigureAwait(false);
                    return new StaticIcons(
                        currency.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase),
                        items.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase));
                }
            }
            else
            {
                logger.LogWarning("Trade static data returned {Status}; using cached icons if present", (int)response.StatusCode);
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or TradeRateLimitedException or IOException or JsonException)
        {
            logger.LogWarning(ex, "Trade static data refresh failed; using cached icons if present");
        }

        // Stale cache beats no icons; nothing at all allows a retry on the next request.
        var staleCurrency = File.Exists(currencyPath) ? await ReadIconCacheAsync(currencyPath).ConfigureAwait(false) : null;
        var staleItems = File.Exists(itemsPath) ? await ReadIconCacheAsync(itemsPath).ConfigureAwait(false) : null;
        if (staleCurrency is { Count: > 0 } || staleItems is { Count: > 0 })
        {
            return new StaticIcons(staleCurrency ?? NoIcons, staleItems ?? NoIcons);
        }

        _staticIcons.TryRemove(game.Game, out _);
        return NoStaticIcons;
    }

    private static bool IsFresh(string path, DateTimeOffset now) =>
        File.Exists(path) && now - File.GetLastWriteTimeUtc(path) < StaticIconsMaxAge;

    public async Task<IReadOnlyDictionary<string, string[]>> GetUniquesByBaseAsync(IGameModule game, CancellationToken cancellationToken) =>
        (await GetItemDataAsync(game, cancellationToken).ConfigureAwait(false)).Uniques;

    public async Task<IReadOnlyDictionary<string, TradeTypeVariant>> GetGemVariantsAsync(IGameModule game, CancellationToken cancellationToken) =>
        (await GetItemDataAsync(game, cancellationToken).ConfigureAwait(false)).Gems;

    private Task<TradeItemData> GetItemDataAsync(IGameModule game, CancellationToken cancellationToken)
    {
        var lazy = _items.GetOrAdd(game.Game, _ => new Lazy<Task<TradeItemData>>(() => LoadItemDataAsync(game)));
        return lazy.Value.WaitAsync(cancellationToken);
    }

    /// <summary>
    /// The trade item list is large (every base and unique), so it is downloaded at most once a day and only two compact
    /// maps are kept on disk: base → unique names and transfigured gem → base + discriminator (a few dozen KB together).
    /// </summary>
    private async Task<TradeItemData> LoadItemDataAsync(IGameModule game)
    {
        var uniquesPath = Path.Combine(paths.CacheDirectory, $"trade-uniques-{game.NinjaSegment}.json");
        // "v2": the first release could write an empty map that would otherwise be trusted for a day.
        // "v3": the map also holds the Mercenary Warrant builds.
        var gemsPath = Path.Combine(paths.CacheDirectory, $"trade-gems-v3-{game.NinjaSegment}.json");
        var now = time.GetUtcNow();
        if (File.Exists(uniquesPath) && now - File.GetLastWriteTimeUtc(uniquesPath) < UniquesMaxAge
            && File.Exists(gemsPath) && now - File.GetLastWriteTimeUtc(gemsPath) < UniquesMaxAge
            && await ReadUniquesCacheAsync(uniquesPath).ConfigureAwait(false) is { Count: > 0 } cachedUniques
            && await ReadGemsCacheAsync(gemsPath).ConfigureAwait(false) is { } cachedGems)
        {
            return new TradeItemData(cachedUniques, cachedGems);
        }

        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var endpoint = $"{game.TradeApiSegment}:data";
            await limiter.AcquireAsync(endpoint, cts.Token).ConfigureAwait(false);
            using var response = await http.GetAsync($"{OfficialTradeClient.BaseUrl}/api/{game.TradeApiSegment}/data/items", HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false);
            limiter.Observe(endpoint, response.Headers, (int)response.StatusCode);
            if (response.IsSuccessStatusCode)
            {
                await using var stream = await response.Content.ReadAsStreamAsync(cts.Token).ConfigureAwait(false);
                using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cts.Token).ConfigureAwait(false);
                var data = ParseItems(doc.RootElement);
                if (data.Uniques.Count > 0)
                {
                    await WriteUniquesCacheAsync(uniquesPath, data.Uniques).ConfigureAwait(false);
                    await WriteGemsCacheAsync(gemsPath, data.Gems).ConfigureAwait(false);
                    return data;
                }
            }
            else
            {
                logger.LogWarning("Trade item data returned {Status}; using cached item data if present", (int)response.StatusCode);
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or TradeRateLimitedException or IOException or JsonException)
        {
            logger.LogWarning(ex, "Trade item data refresh failed; using cached item data if present");
        }

        // Stale cache beats nothing.
        var staleUniques = File.Exists(uniquesPath) ? await ReadUniquesCacheAsync(uniquesPath).ConfigureAwait(false) : null;
        var staleGems = File.Exists(gemsPath) ? await ReadGemsCacheAsync(gemsPath).ConfigureAwait(false) : null;
        if (staleUniques is { Count: > 0 })
        {
            return new TradeItemData(staleUniques, staleGems ?? NoGems);
        }

        _items.TryRemove(game.Game, out _); // allow a later retry
        return new TradeItemData(NoUniques, staleGems ?? NoGems);
    }

    private async Task<IReadOnlyDictionary<string, TradeTypeVariant>?> ReadGemsCacheAsync(string path)
    {
        try
        {
            await using var stream = File.OpenRead(path);
            using var doc = await JsonDocument.ParseAsync(stream).ConfigureAwait(false);
            var map = new Dictionary<string, TradeTypeVariant>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in doc.RootElement.EnumerateObject())
            {
                if (p.Value.ValueKind == JsonValueKind.Array && p.Value.GetArrayLength() == 2
                    && p.Value[0].GetString() is { Length: > 0 } type && p.Value[1].GetString() is { Length: > 0 } disc)
                {
                    map[p.Name] = new TradeTypeVariant(type, disc);
                }
            }

            return map.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            logger.LogDebug(ex, "Cached gem variants unreadable");
            return null;
        }
    }

    private async Task WriteGemsCacheAsync(string path, IReadOnlyDictionary<string, TradeTypeVariant> gems)
    {
        var temp = $"{path}.{Environment.ProcessId}.tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await using (var stream = File.Create(temp))
            await using (var writer = new Utf8JsonWriter(stream))
            {
                writer.WriteStartObject();
                foreach (var (name, variant) in gems)
                {
                    writer.WriteStartArray(name);
                    writer.WriteStringValue(variant.Type);
                    writer.WriteStringValue(variant.Discriminator);
                    writer.WriteEndArray();
                }

                writer.WriteEndObject();
            }

            File.Move(temp, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogDebug(ex, "Could not cache gem variants on disk");
        }
    }

    private async Task<IReadOnlyDictionary<string, string[]>?> ReadUniquesCacheAsync(string path)
    {
        try
        {
            await using var stream = File.OpenRead(path);
            using var doc = await JsonDocument.ParseAsync(stream).ConfigureAwait(false);
            var map = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in doc.RootElement.EnumerateObject())
            {
                if (p.Value.ValueKind != JsonValueKind.Array)
                {
                    continue;
                }

                var names = new string[p.Value.GetArrayLength()];
                var n = 0;
                foreach (var e in p.Value.EnumerateArray())
                {
                    if (e.GetString() is { Length: > 0 } name)
                    {
                        names[n++] = name;
                    }
                }

                if (n > 0)
                {
                    map[p.Name] = n == names.Length ? names : names[..n];
                }
            }

            return map.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            logger.LogDebug(ex, "Cached uniques unreadable");
            return null;
        }
    }

    private async Task WriteUniquesCacheAsync(string path, IReadOnlyDictionary<string, string[]> uniques)
    {
        var temp = $"{path}.{Environment.ProcessId}.tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await using (var stream = File.Create(temp))
            await using (var writer = new Utf8JsonWriter(stream))
            {
                writer.WriteStartObject();
                foreach (var (baseType, names) in uniques)
                {
                    writer.WriteStartArray(baseType);
                    foreach (var name in names)
                    {
                        writer.WriteStringValue(name);
                    }

                    writer.WriteEndArray();
                }

                writer.WriteEndObject();
            }

            File.Move(temp, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogDebug(ex, "Could not cache uniques on disk");
        }
    }

    private const string MercenaryWarrantPrefix = MercenaryInfo.WarrantBaseType + " (";

    /// <summary>Unique names per base from the trade item list (see <see cref="ParseItems"/>).</summary>
    internal static IReadOnlyDictionary<string, string[]> ParseUniques(JsonElement root) => ParseItems(root).Uniques;

    /// <summary>
    /// One pass over the trade item list:
    /// unique entries ({"name", "type", "flags": {"unique": true}}) → base → unique names (variants of one unique, legacy
    /// versions or "disc" discriminators, share a name and are listed once);
    /// entries "&lt;base&gt; of &lt;variant&gt;" with a discriminator ({"type": "Arc", "text": "Arc of Oscillating", "disc": "alt_y"})
    /// → transfigured gems; Mercenary Warrant builds ({"type": "EleBowRangerClonesNoble", "text": "Mercenary Warrant (Infamous
    /// Manyshot)", "disc": "mercenary_warrant"}) → the same map, keyed by their text.
    /// </summary>
    internal static TradeItemData ParseItems(JsonElement root)
    {
        if (!root.TryGetProperty("result", out var groups) || groups.ValueKind != JsonValueKind.Array)
        {
            return new TradeItemData(NoUniques, NoGems);
        }

        var sets = new Dictionary<string, SortedSet<string>>(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, TradeTypeVariant>? gems = null;
        foreach (var group in groups.EnumerateArray())
        {
            if (!group.TryGetProperty("entries", out var entries) || entries.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            foreach (var e in entries.EnumerateArray())
            {
                if (!e.TryGetProperty("type", out var typeEl) || typeEl.GetString() is not { Length: > 0 } type)
                {
                    continue;
                }

                // Transfigured gem: "<base> of <variant>" with a discriminator. Recognised by shape, not by the group id,
                // which is not a stable contract of the endpoint.
                if (e.TryGetProperty("disc", out var discEl) && discEl.GetString() is { Length: > 0 } disc
                    && !e.TryGetProperty("name", out _)
                    && e.TryGetProperty("text", out var textEl) && textEl.GetString() is { } text
                    && text.Length > type.Length + 4 && text.StartsWith(type, StringComparison.Ordinal)
                    && text.AsSpan(type.Length).StartsWith(" of ", StringComparison.Ordinal))
                {
                    (gems ??= new Dictionary<string, TradeTypeVariant>(StringComparer.OrdinalIgnoreCase)).TryAdd(text, new TradeTypeVariant(type, disc));
                    continue;
                }

                // Mercenary Warrant build: one internal type per build, all under one discriminator.
                if (e.TryGetProperty("disc", out var warrantDisc) && warrantDisc.GetString() is { Length: > 0 } wdisc
                    && e.TryGetProperty("text", out var warrantText) && warrantText.GetString() is { } wtext
                    && wtext.Length > MercenaryWarrantPrefix.Length + 1 && wtext.EndsWith(')')
                    && wtext.StartsWith(MercenaryWarrantPrefix, StringComparison.Ordinal))
                {
                    (gems ??= new Dictionary<string, TradeTypeVariant>(StringComparer.OrdinalIgnoreCase)).TryAdd(wtext, new TradeTypeVariant(type, wdisc));
                    continue;
                }

                if (!e.TryGetProperty("flags", out var flags) || flags.ValueKind != JsonValueKind.Object
                    || !flags.TryGetProperty("unique", out var unique) || unique.ValueKind != JsonValueKind.True
                    || !e.TryGetProperty("name", out var nameEl) || nameEl.GetString() is not { Length: > 0 } name)
                {
                    continue;
                }

                if (!sets.TryGetValue(type, out var names))
                {
                    names = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
                    sets[type] = names;
                }

                names.Add(name);
            }
        }

        var map = new Dictionary<string, string[]>(sets.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var (type, names) in sets)
        {
            map[type] = [.. names];
        }

        return new TradeItemData(
            map.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase),
            gems?.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase) ?? NoGems);
    }

    private async Task<IReadOnlyDictionary<string, string>?> ReadIconCacheAsync(string path)
    {
        try
        {
            await using var stream = File.OpenRead(path);
            using var doc = await JsonDocument.ParseAsync(stream).ConfigureAwait(false);
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in doc.RootElement.EnumerateObject())
            {
                if (p.Value.GetString() is { Length: > 0 } url)
                {
                    map[p.Name] = url;
                }
            }

            return map.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            logger.LogDebug(ex, "Cached static-data icons unreadable");
            return null;
        }
    }

    private async Task WriteIconCacheAsync(string path, Dictionary<string, string> icons)
    {
        var temp = $"{path}.{Environment.ProcessId}.tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await using (var stream = File.Create(temp))
            await using (var writer = new Utf8JsonWriter(stream))
            {
                writer.WriteStartObject();
                foreach (var (id, url) in icons)
                {
                    writer.WriteString(id, url);
                }

                writer.WriteEndObject();
            }

            File.Move(temp, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogDebug(ex, "Could not cache static-data icons on disk");
        }
    }

    internal static Dictionary<string, string> ParseCurrencyIcons(JsonElement root)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!root.TryGetProperty("result", out var groups) || groups.ValueKind != JsonValueKind.Array)
        {
            return map;
        }

        foreach (var group in groups.EnumerateArray())
        {
            if (!group.TryGetProperty("id", out var gid) || !string.Equals(gid.GetString(), "Currency", StringComparison.OrdinalIgnoreCase)
                || !group.TryGetProperty("entries", out var entries) || entries.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            foreach (var e in entries.EnumerateArray())
            {
                if (e.TryGetProperty("id", out var idEl) && idEl.GetString() is { Length: > 0 } id
                    && e.TryGetProperty("image", out var imgEl) && imgEl.GetString() is { Length: > 0 } image)
                {
                    map[id] = image.StartsWith('/') ? ImageHost + image : image;
                }
            }
        }

        return map;
    }

    /// <summary>
    /// Item name → icon across every static-data group (currency, fragments, cards, essences, scarabs, omens...). Entries
    /// without a name or art are skipped; the first art listed for a name is kept.
    /// </summary>
    internal static Dictionary<string, string> ParseItemIcons(JsonElement root)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!root.TryGetProperty("result", out var groups) || groups.ValueKind != JsonValueKind.Array)
        {
            return map;
        }

        foreach (var group in groups.EnumerateArray())
        {
            if (group.ValueKind != JsonValueKind.Object || !group.TryGetProperty("entries", out var entries) || entries.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            foreach (var e in entries.EnumerateArray())
            {
                if (e.ValueKind == JsonValueKind.Object
                    && e.TryGetProperty("text", out var textEl) && textEl.ValueKind == JsonValueKind.String && textEl.GetString() is { Length: > 0 } text
                    && e.TryGetProperty("image", out var imgEl) && imgEl.ValueKind == JsonValueKind.String && imgEl.GetString() is { Length: > 0 } image)
                {
                    map.TryAdd(text, image.StartsWith('/') ? ImageHost + image : image);
                }
            }
        }

        return map;
    }

    internal static List<LeagueInfo> ParseLeagues(JsonElement root, string realm)
    {
        var list = new List<LeagueInfo>();
        if (!root.TryGetProperty("result", out var result) || result.ValueKind != JsonValueKind.Array)
        {
            return list;
        }

        foreach (var l in result.EnumerateArray())
        {
            var r = l.TryGetProperty("realm", out var re) ? re.GetString() : null;
            if (r is not null && !string.Equals(r, realm, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var id = l.TryGetProperty("id", out var idEl) ? idEl.GetString() : null;
            if (string.IsNullOrEmpty(id))
            {
                continue;
            }

            var text = l.TryGetProperty("text", out var t) ? t.GetString() ?? id : id;
            list.Add(new LeagueInfo(id, text));
        }

        return list;
    }

    internal static IEnumerable<TradeStat> ParseStats(JsonElement root)
    {
        if (!root.TryGetProperty("result", out var groups) || groups.ValueKind != JsonValueKind.Array)
        {
            yield break;
        }

        foreach (var group in groups.EnumerateArray())
        {
            if (!group.TryGetProperty("entries", out var entries) || entries.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            foreach (var e in entries.EnumerateArray())
            {
                var id = e.TryGetProperty("id", out var idEl) ? idEl.GetString() : null;
                var text = e.TryGetProperty("text", out var tEl) ? tEl.GetString() : null;
                var type = e.TryGetProperty("type", out var tyEl) ? tyEl.GetString() : null;
                if (id is null || text is null)
                {
                    continue;
                }

                // Multi-line stats stay whole: StatIndex matches them against consecutive item lines.
                type ??= id.Split('.')[0];
                yield return new TradeStat(id, text, type);

                // Imbued gem supports are one option stat ("Supported by Level 1 #" + one option per support):
                // each option is listed on its own so the support named on the gem resolves to (stat id, option id).
                if (id.StartsWith(StatIndex.ImbuedType + ".", StringComparison.Ordinal)
                    && e.TryGetProperty("option", out var optionEl) && optionEl.ValueKind == JsonValueKind.Object
                    && optionEl.TryGetProperty("options", out var options) && options.ValueKind == JsonValueKind.Array)
                {
                    foreach (var o in options.EnumerateArray())
                    {
                        if (o.TryGetProperty("id", out var oid) && oid.ValueKind is JsonValueKind.Number or JsonValueKind.String
                            && o.TryGetProperty("text", out var ot) && ot.GetString() is { Length: > 0 } optionText)
                        {
                            var optionId = oid.ValueKind == JsonValueKind.String ? oid.GetString()! : oid.GetRawText();
                            yield return new TradeStat(id, optionText, StatIndex.ImbuedType, optionId);
                        }
                    }
                }
            }
        }
    }
}
