using System.Globalization;
using System.Xml.Linq;
using ExileLens.Core.Items;
using ExileLens.Core.Trade;

namespace ExileLens.Tests;

/// <summary>The overlay's roll range: every modifier minimum as a share of its roll, changed for all rows at once.</summary>
[TestClass]
public sealed class RollRangeTests
{
    private static readonly XNamespace Avalonia = "https://github.com/avaloniaui";

    private static StatIndex Stats() => new(
    [
        new TradeStat("explicit.stat_life", "+# to maximum Life", "explicit"),
        new TradeStat("explicit.stat_fire", "+#% to Fire Resistance", "explicit"),
        new TradeStat("explicit.stat_cold", "+#% to Cold Resistance", "explicit"),
        new TradeStat("explicit.stat_lightning", "+#% to Lightning Resistance", "explicit"),
        new TradeStat("implicit.stat_rarity", "#% increased Rarity of Items found", "implicit"),
        new TradeStat("explicit.stat_evasion", "#% increased Evasion Rating (Local)", "explicit"),
        new TradeStat("explicit.stat_stun_recovery", "#% increased Stun and Block Recovery", "explicit"),
        new TradeStat("pseudo.pseudo_total_life", "+# total maximum Life", "pseudo"),
    ]);

    [TestMethod]
    [DataRow(90d, 90d)]
    [DataRow(87d, 85d)]
    [DataRow(88d, 90d)]
    [DataRow(30d, 50d)]
    [DataRow(120d, 100d)]
    [DataRow(double.NaN, 100d)]
    public void PercentIsClampedAndSnappedToTheStep(double setting, double expected) =>
        Assert.AreEqual(expected, RollRange.Snap(setting));

    [TestMethod]
    public void UniquesStartFromTheirExactRollsOthersFromTheSetting()
    {
        Assert.AreEqual(100d, RollRange.DefaultPercent(Fixture.Parse("poe1/unique-amulet.txt", GameId.Poe1), 80));
        Assert.AreEqual(80d, RollRange.DefaultPercent(Fixture.Parse("poe2/rare-ring-simple.txt", GameId.Poe2), 80));
    }

    [TestMethod]
    public void LoweringTheRangeLowersEveryMinimumAndTheQuery()
    {
        var item = Fixture.Parse("poe2/rare-ring-simple.txt", GameId.Poe2);
        var builder = new TradeQueryBuilder();
        var options = new TradeQueryOptions(Games.Poe2.FilterLayout, 90);
        var filters = builder.CreateDefaultFilters(item, Stats(), options);
        Assert.AreEqual(76d, filters.Single(f => f.Key == "pseudo:life").Min);

        Assert.IsTrue(RollRange.Apply(filters, 70), "searched minimums changed: search again");

        Assert.AreEqual(59d, filters.Single(f => f.Key == "pseudo:life").Min, "70% of 85, floored");
        Assert.AreEqual(22d, filters.Single(f => f.StatId == "explicit.stat_fire").Min, "70% of 32: unticked rows follow too");
        Assert.AreEqual(5d, filters.Single(f => f.StatId == "implicit.stat_rarity").Min, "70% of 8, floored like the defaults");

        var stats = builder.Build(item, filters, options)["query"]!["stats"]![0]!["filters"]!.AsArray();
        var life = stats.Single(s => s!["id"]!.GetValue<string>() == "pseudo.pseudo_total_life")!;
        Assert.AreEqual(59d, life["value"]!["min"]!.GetValue<double>());
    }

    [TestMethod]
    public void FullRangeSearchesTheExactRolls()
    {
        var item = Fixture.Parse("poe2/rare-ring-simple.txt", GameId.Poe2);
        var filters = new TradeQueryBuilder().CreateDefaultFilters(item, Stats(), new TradeQueryOptions(Games.Poe2.FilterLayout, 90));

        RollRange.Apply(filters, 100);

        Assert.AreEqual(85d, filters.Single(f => f.Key == "pseudo:life").Min);
        Assert.AreEqual(8d, filters.Single(f => f.StatId == "implicit.stat_rarity").Min);
        Assert.AreEqual(24d, filters.Single(f => f.StatId == "explicit.stat_lightning").Min);
    }

    [TestMethod]
    public void HybridLinesFollowTheRange()
    {
        var item = Fixture.Parse("poe1/fractured-hybrid-boots-advanced.txt", GameId.Poe1);
        var filters = new TradeQueryBuilder().CreateDefaultFilters(item, Stats(), new TradeQueryOptions(Games.Poe1.FilterLayout));
        var hybrid = filters.Single(f => f.StatId == "explicit.stat_evasion");
        Assert.AreEqual(1, hybrid.Extra.Count);

        RollRange.Apply(filters, 50);

        Assert.AreEqual(20d, hybrid.Min, "50% of 40");
        Assert.AreEqual(8d, hybrid.Extra[0].Min, "50% of 17, floored");
    }

    [TestMethod]
    public void TypedMinimumsAreReplacedButOtherFiltersAreLeftAlone()
    {
        var item = Fixture.Parse("poe2/rare-ring-simple.txt", GameId.Poe2);
        var filters = new TradeQueryBuilder().CreateDefaultFilters(item, Stats(), new TradeQueryOptions(Games.Poe2.FilterLayout, 90));
        var fire = filters.Single(f => f.StatId == "explicit.stat_fire");
        fire.Min = 1;
        var ilvl = filters.Single(f => f.Kind == FilterKind.ItemLevel);
        var before = ilvl.Min;

        RollRange.Apply(filters, 90);

        Assert.AreEqual(28d, fire.Min, "90% of 32");
        Assert.AreEqual(before, ilvl.Min, "item level is not a roll");
    }

    [TestMethod]
    public void NoSearchWhenOnlyUntickedRowsOrNothingChanged()
    {
        var item = Fixture.Parse("poe2/rare-ring-simple.txt", GameId.Poe2);
        var filters = new TradeQueryBuilder().CreateDefaultFilters(item, Stats(), new TradeQueryOptions(Games.Poe2.FilterLayout, 90));

        Assert.IsFalse(RollRange.Apply(filters, 90), "same range: nothing to search");

        foreach (var f in filters)
        {
            f.Enabled = false;
        }

        Assert.IsFalse(RollRange.Apply(filters, 60), "only unticked rows changed");
        Assert.AreEqual(51d, filters.Single(f => f.Key == "pseudo:life").Min, "they still follow the range");
    }

    [TestMethod]
    public void OptionStatsAndItemsWithoutRollsHaveNoRange()
    {
        var supported = new SearchFilter
        {
            Key = "imbued_support", Kind = FilterKind.Stat, Label = "Supported by Lifetap", StatId = "imbued.x", OptionId = "1", RolledValue = 1,
        };
        var corrupted = new SearchFilter { Key = "corrupted", Kind = FilterKind.Corrupted, Label = "Corrupted", BoolValue = true };

        Assert.IsFalse(RollRange.Applies(supported));
        Assert.IsFalse(RollRange.Any([supported, corrupted]));
        Assert.IsTrue(RollRange.Any(new TradeQueryBuilder().CreateDefaultFilters(
            Fixture.Parse("poe2/rare-ring-simple.txt", GameId.Poe2), Stats(), new TradeQueryOptions(Games.Poe2.FilterLayout))));
    }

    [TestMethod]
    public void OverlaySliderMatchesTheRangeBounds()
    {
        var view = XDocument.Load(Path.Combine(AppContext.BaseDirectory, "Views", "PriceCheckOverlayView.axaml"));

        var slider = view.Descendants(Avalonia + "Slider").Single(s => (string?)s.Attribute("Value") == "{Binding RollPercent}");
        Assert.AreEqual(RollRange.MinPercent.ToString(CultureInfo.InvariantCulture), (string?)slider.Attribute("Minimum"));
        Assert.AreEqual(RollRange.MaxPercent.ToString(CultureInfo.InvariantCulture), (string?)slider.Attribute("Maximum"));
        Assert.AreEqual(RollRange.StepPercent.ToString(CultureInfo.InvariantCulture), (string?)slider.Attribute("TickFrequency"));
        Assert.AreEqual("True", (string?)slider.Attribute("IsSnapToTickEnabled"));
        Assert.AreEqual("{Binding HasRollRange}", (string?)slider.Parent!.Attribute("IsVisible"));
    }
}
