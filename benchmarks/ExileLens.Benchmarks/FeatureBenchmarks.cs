using BenchmarkDotNet.Attributes;
using ExileLens.Application.Storage;
using ExileLens.Core.Items;
using ExileLens.Core.Maps;
using ExileLens.Core.Trade;
using ExileLens.Game.Poe1;
using ExileLens.Game.Poe2;

namespace ExileLens.Benchmarks;

/// <summary>Rare price check: default filters with trade-site totals (pseudo stats), then the query JSON.</summary>
[MemoryDiagnoser]
public class TradeQueryBenchmarks
{
    private readonly TradeQueryBuilder _builder = new();
    private ParsedItem _ring = null!;
    private StatIndex _stats = null!;
    private TradeQueryOptions _options = null!;
    private IReadOnlyList<SearchFilter> _filters = null!;

    [GlobalSetup]
    public void Setup()
    {
        new ItemTextParser().TryParse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "poe2", "rare-ring-simple.txt")), GameId.Poe2, out var ring, out _);
        _ring = ring!;
        var module = new Poe2GameModule(new AppPaths(Path.Combine(Path.GetTempPath(), "exilelens-bench")));
        _options = new TradeQueryOptions(module.FilterLayout);
        _stats = new StatIndex(
        [
            new TradeStat("explicit.stat_life", "+# to maximum Life", "explicit"),
            new TradeStat("explicit.stat_fire", "+#% to Fire Resistance", "explicit"),
            new TradeStat("explicit.stat_cold", "+#% to Cold Resistance", "explicit"),
            new TradeStat("explicit.stat_lightning", "+#% to Lightning Resistance", "explicit"),
            new TradeStat("implicit.stat_rarity", "#% increased Rarity of Items found", "implicit"),
            new TradeStat("pseudo.pseudo_total_life", "+# total maximum Life", "pseudo"),
            new TradeStat("pseudo.pseudo_total_elemental_resistance", "+#% total Elemental Resistance", "pseudo"),
        ]);
        _filters = _builder.CreateDefaultFilters(_ring, _stats, _options);
    }

    [Benchmark]
    public IReadOnlyList<SearchFilter> CreateFiltersWithTotals() => _builder.CreateDefaultFilters(_ring, _stats, _options);

    [Benchmark]
    public object BuildQuery() => _builder.Build(_ring, _filters, _options);
}

/// <summary>Stash search of a typical PoE 1 profile (every 15th modifier dangerous), rebuilt on each level click.</summary>
[MemoryDiagnoser]
public class MapSearchBenchmarks
{
    private (MapModifierDefinition, DangerLevel)[] _classified = [];

    [GlobalSetup]
    public void Setup()
    {
        var module = new Poe1GameModule(new AppPaths(Path.Combine(Path.GetTempPath(), "exilelens-bench")));
        _classified = module.MapModifiers.Select((d, i) => (d, i % 15 == 0 ? DangerLevel.Dangerous : DangerLevel.Safe)).ToArray();
    }

    [Benchmark]
    public MapSearchRegexResult BuildStashSearch() => MapSearchRegex.Build(_classified);
}

/// <summary>Client.txt lines: most are ignored and must cost nothing; trade whispers are parsed in full.</summary>
[MemoryDiagnoser]
public class WhisperBenchmarks
{
    private const string Ignored = "2026/12/07 08:51:23 123456789 cffb0734 [INFO Client 1234] Connecting to instance server at 1.2.3.4:6112";

    private const string Whisper = "2026/12/07 08:51:23 123456789 cffb0734 [INFO Client 1234] @From <GGG> Buyer_Name: Hi, I would like to buy your "
        + "Tabula Rasa Simple Robe listed for 5 chaos in Settlers (stash tab \"~price 5 chaos\"; position: left 3, top 5)";

    [Benchmark]
    public bool IgnoreLine() => ClientLogParser.TryParse(Ignored, out _);

    [Benchmark]
    public TradeRequest? ParseTradeWhisper() =>
        ClientLogParser.TryParse(Whisper, out var e) && TradeWhisperParser.TryParse(e!, out var request) ? request : null;
}
