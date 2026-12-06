using System.Text;
using System.Text.Json;
using ExileLens.Application.Games;
using ExileLens.Application.Settings;
using ExileLens.Core.Items;
using ExileLens.Infrastructure.Market;
using Microsoft.Extensions.Logging.Abstractions;

namespace ExileLens.Tests;

/// <summary>
/// Live coverage check, opt-in: set EXILELENS_LIVE=1 (optionally EXILELENS_LEAGUE=&lt;league&gt;) and run this class.
/// Every bulk item the trade site knows (its static data: currency, fragments, cards, oils, scarabs, essences...) is
/// looked up through the real poe.ninja provider, exactly as a price check does. Names poe.ninja does not price are
/// written to a report: they are priced from trade listings instead (one trade request each), and a new poe.ninja
/// category or a better route in <see cref="PoeNinjaMarketDataProvider"/> may cover them. Exchange categories the game
/// module asks for that come back empty are reported too (a category poe.ninja dropped or renamed).
/// Without the variable the test is inconclusive and makes no request, so CI never touches the network.
/// </summary>
[TestClass]
public sealed class MarketCoverageTests
{
    private const string LiveVariable = "EXILELENS_LIVE";

    /// <summary>Static-data groups that are single items (maps by tier, uniques, gems...), not bulk: not checked.</summary>
    private static readonly HashSet<string> SkippedGroups = new(StringComparer.OrdinalIgnoreCase)
    {
        "Maps", "MapsUnique", "MapsBlighted", "MapsBlightRavaged", "Misc", "Heist", "Sentinel", "Expedition Logbooks", "Waystones",
    };

    [TestMethod]
    [DataRow(GameId.Poe1)]
    [DataRow(GameId.Poe2)]
    public async Task ReportBulkItemsPoeNinjaDoesNotPrice(GameId gameId)
    {
        if (Environment.GetEnvironmentVariable(LiveVariable) != "1")
        {
            Assert.Inconclusive($"Live check: set {LiveVariable}=1 to download the trade static data and poe.ninja overviews.");
            return;
        }

        var game = gameId == GameId.Poe1 ? Games.Poe1 : Games.Poe2;
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("ExileLens-coverage-check/1.0");

        var league = Environment.GetEnvironmentVariable("EXILELENS_LEAGUE") is { Length: > 0 } configured
            ? configured
            : await CurrentLeagueAsync(http, game);
        var groups = await StaticGroupsAsync(http, game);

        using var paths = new TempPaths();
        var settings = new SettingsService(paths, NullLogger<SettingsService>.Instance);
        await settings.LoadAsync();
        var provider = new PoeNinjaMarketDataProvider(http, settings, paths, TimeProvider.System, NullLogger<PoeNinjaMarketDataProvider>.Instance);

        var report = new StringBuilder();
        report.AppendLine($"{game.DisplayName} · league {league} · {DateTimeOffset.UtcNow:u}");

        var emptyTypes = new List<string>();
        foreach (var type in game.NinjaExchangeTypes)
        {
            var overview = await provider.GetOverviewAsync(game, league, type, CancellationToken.None);
            if (overview is null || overview.Lines.Count == 0)
            {
                emptyTypes.Add(type);
            }
        }

        report.AppendLine(emptyTypes.Count == 0
            ? "Every poe.ninja exchange category returned data."
            : $"Empty poe.ninja exchange categories (dropped, renamed or out of season): {string.Join(", ", emptyTypes)}");

        int checkedCount = 0, missingCount = 0;
        foreach (var (group, names) in groups)
        {
            if (SkippedGroups.Contains(group))
            {
                continue;
            }

            var missing = new List<string>();
            foreach (var name in names)
            {
                checkedCount++;
                var price = await provider.GetBulkPriceAsync(game, league, Bulk(game.Game, name), game.DefaultValuationCurrency, CancellationToken.None);
                if (price is null)
                {
                    missing.Add(name);
                }
            }

            missingCount += missing.Count;
            if (missing.Count > 0)
            {
                report.AppendLine().AppendLine($"[{group}] {missing.Count}/{names.Count} not priced by poe.ninja (priced from trade listings):");
                foreach (var name in missing)
                {
                    report.AppendLine("  " + name);
                }
            }
        }

        report.AppendLine().AppendLine($"Checked {checkedCount} bulk items; {missingCount} fall back to the trade site.");
        var file = Path.Combine(Path.GetTempPath(), $"exile-lens-coverage-{game.NinjaSegment}.txt");
        await File.WriteAllTextAsync(file, report.ToString());
        Console.WriteLine(report);
        Console.WriteLine($"Report written to {file}");

        Assert.IsTrue(checkedCount > 0, "the trade static data listed no bulk items");
    }

    /// <summary>poe.ninja's league list: the first entry is the current challenge league.</summary>
    private static async Task<string> CurrentLeagueAsync(HttpClient http, IGameModule game)
    {
        using var doc = JsonDocument.Parse(await http.GetStringAsync($"{PoeNinjaMarketDataProvider.DefaultBaseUrl}/{game.NinjaSegment}/api/economy/leagues"));
        var root = doc.RootElement;
        var list = root.ValueKind == JsonValueKind.Array ? root : root.TryGetProperty("leagues", out var l) ? l : default;
        foreach (var entry in list.EnumerateArray())
        {
            var id = entry.ValueKind == JsonValueKind.String ? entry.GetString()
                : entry.TryGetProperty("id", out var idEl) ? idEl.GetString()
                : entry.TryGetProperty("name", out var nameEl) ? nameEl.GetString()
                : null;
            if (id is { Length: > 0 })
            {
                return id;
            }
        }

        throw new InvalidOperationException("poe.ninja returned no leagues.");
    }

    /// <summary>Trade static data: group id → item names, in site order.</summary>
    private static async Task<List<(string Group, List<string> Names)>> StaticGroupsAsync(HttpClient http, IGameModule game)
    {
        using var doc = JsonDocument.Parse(await http.GetStringAsync($"https://www.pathofexile.com/api/{game.TradeApiSegment}/data/static"));
        var result = new List<(string, List<string>)>();
        foreach (var group in doc.RootElement.GetProperty("result").EnumerateArray())
        {
            var id = group.TryGetProperty("id", out var idEl) ? idEl.GetString() ?? string.Empty : string.Empty;
            var names = new List<string>();
            if (group.TryGetProperty("entries", out var entries))
            {
                foreach (var e in entries.EnumerateArray())
                {
                    if (e.TryGetProperty("text", out var text) && text.GetString() is { Length: > 0 } name)
                    {
                        names.Add(name);
                    }
                }
            }

            result.Add((id, names));
        }

        return result;
    }

    private static ParsedItem Bulk(GameId game, string name) => new()
    {
        Game = game,
        RawText = name,
        Rarity = ItemRarity.Currency,
        Category = ItemCategory.Currency,
        BaseType = name,
    };
}
