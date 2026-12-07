using ExileLens.Core.Items;
using ExileLens.Core.Trade;

namespace ExileLens.Tests;

/// <summary>Trade-site totals ("+# total maximum Life", "+#% total Elemental Resistance") on rare and magic gear.</summary>
[TestClass]
public sealed class PseudoStatTests
{
    private static StatIndex Stats(bool withPseudo = true, bool withChaosPseudo = true)
    {
        var stats = new List<TradeStat>
        {
            new("explicit.stat_life", "+# to maximum Life", "explicit"),
            new("explicit.stat_mana", "+# to maximum Mana", "explicit"),
            new("explicit.stat_fire", "+#% to Fire Resistance", "explicit"),
            new("explicit.stat_cold", "+#% to Cold Resistance", "explicit"),
            new("explicit.stat_lightning", "+#% to Lightning Resistance", "explicit"),
            new("explicit.stat_chaos", "+#% to Chaos Resistance", "explicit"),
            new("explicit.stat_fire_chaos", "+#% to Fire and Chaos Resistances", "explicit"),
            new("explicit.stat_all_ele", "+#% to all Elemental Resistances", "explicit"),
            new("implicit.stat_all_ele", "+#% to all Elemental Resistances", "implicit"),
            new("explicit.stat_str", "+# to Strength", "explicit"),
            new("implicit.stat_str", "+# to Strength", "implicit"),
            new("explicit.stat_str_dex", "+# to Strength and Dexterity", "explicit"),
            new("explicit.stat_armour", "+# to Armour (Local)", "explicit"),
            new("explicit.stat_ms", "#% increased Movement Speed", "explicit"),
            new("implicit.stat_rarity", "#% increased Rarity of Items found", "implicit"),
        };

        if (withPseudo)
        {
            stats.Add(new("pseudo.pseudo_total_life", "+# total maximum Life", "pseudo"));
            stats.Add(new("pseudo.pseudo_total_mana", "+# total maximum Mana", "pseudo"));
            stats.Add(new("pseudo.pseudo_total_elemental_resistance", "+#% total Elemental Resistance", "pseudo"));
            stats.Add(new("pseudo.pseudo_total_fire_resistance", "+#% total to Fire Resistance", "pseudo"));
            stats.Add(new("pseudo.pseudo_total_cold_resistance", "+#% total to Cold Resistance", "pseudo"));
            stats.Add(new("pseudo.pseudo_total_lightning_resistance", "+#% total to Lightning Resistance", "pseudo"));
            stats.Add(new("pseudo.pseudo_total_strength", "+# total to Strength", "pseudo"));
            stats.Add(new("pseudo.pseudo_total_dexterity", "+# total to Dexterity", "pseudo"));
            if (withChaosPseudo)
            {
                stats.Add(new("pseudo.pseudo_total_chaos_resistance", "+#% total to Chaos Resistance", "pseudo"));
            }
        }

        return new StatIndex(stats);
    }

    private static ParsedItem Parse(string text, GameId game)
    {
        Assert.IsTrue(new ItemTextParser().TryParse(text, game, out var item, out var error), error);
        return item!;
    }

    private static List<string> QueriedStatIds(ParsedItem item, IReadOnlyList<SearchFilter> filters, TradeQueryOptions options) =>
        new TradeQueryBuilder().Build(item, filters, options)["query"]!["stats"]![0]!["filters"]!.AsArray()
            .Select(f => f!["id"]!.GetValue<string>()).ToList();

    [TestMethod]
    public void RareSearchesTotalLifeAndElementalResistanceInsteadOfTheLines()
    {
        var item = Fixture.Parse("poe2/rare-ring-simple.txt", GameId.Poe2);
        var options = new TradeQueryOptions(Games.Poe2.FilterLayout, 90);
        var filters = new TradeQueryBuilder().CreateDefaultFilters(item, Stats(), options);

        var life = filters.Single(f => f.Key == "pseudo:life");
        Assert.IsTrue(life.IsPseudo);
        Assert.IsTrue(life.Enabled);
        Assert.AreEqual("pseudo.pseudo_total_life", life.StatId);
        Assert.AreEqual(85d, life.RolledValue);
        Assert.AreEqual(76d, life.Min, "90% of 85 floored");
        Assert.AreEqual("+85 total maximum Life", life.Label);
        Assert.IsNull(life.ModifierKind);

        var res = filters.Single(f => f.Key == "pseudo:ele_res");
        Assert.IsTrue(res.Enabled);
        Assert.AreEqual(84d, res.RolledValue, "32 + 28 + 24");
        Assert.AreEqual(75d, res.Min);
        Assert.AreEqual("+84% total Elemental Resistance", res.Label);

        Assert.AreSame(life, filters[0], "totals are listed above the modifier lines");
        Assert.IsFalse(filters.Any(f => f.Key is "pseudo:fire_res" or "pseudo:cold_res" or "pseudo:lightning_res"),
            "a per-element total that repeats a single line is not listed");

        foreach (var id in new[] { "explicit.stat_life", "explicit.stat_fire", "explicit.stat_cold", "explicit.stat_lightning" })
        {
            Assert.IsFalse(filters.Single(f => f.StatId == id).Enabled, id + " is covered by a searched total");
        }

        Assert.IsTrue(filters.Single(f => f.StatId == "implicit.stat_rarity").Enabled, "lines outside the totals are untouched");

        var ids = QueriedStatIds(item, filters, options);
        CollectionAssert.AreEquivalent(
            new[] { "pseudo.pseudo_total_life", "pseudo.pseudo_total_elemental_resistance", "implicit.stat_rarity" }, ids);
    }

    [TestMethod]
    public void Poe1TotalLifeAddsHalfOfStrength()
    {
        var item = Parse("""
            Item Class: Belts
            Rarity: Rare
            Damnation Cord
            Leather Belt
            --------
            Item Level: 84
            --------
            +35 to maximum Life (implicit)
            --------
            +70 to maximum Life
            +31 to Strength
            """, GameId.Poe1);
        var options = new TradeQueryOptions(Games.Poe1.FilterLayout);
        var filters = new TradeQueryBuilder().CreateDefaultFilters(item, Stats(), options);

        var life = filters.Single(f => f.Key == "pseudo:life");
        Assert.AreEqual(120.5, life.RolledValue, "35 + 70 + 31 / 2");
        Assert.AreEqual(108d, life.Min);
        Assert.AreEqual("+120.5 total maximum Life", life.Label);
        Assert.IsTrue(filters.Single(f => f.StatId == "explicit.stat_str").Enabled, "Strength is more than life: its line stays searched");
    }

    [TestMethod]
    public void Poe2TotalLifeAddsTwiceTheStrength()
    {
        var item = Parse("""
            Item Class: Belts
            Rarity: Rare
            Damnation Cord
            Heavy Belt
            --------
            Item Level: 80
            --------
            +100 to maximum Life
            +20 to Strength
            """, GameId.Poe2);
        var filters = new TradeQueryBuilder().CreateDefaultFilters(item, Stats(), new TradeQueryOptions(Games.Poe2.FilterLayout));

        Assert.AreEqual(140d, filters.Single(f => f.Key == "pseudo:life").RolledValue, "100 + 20 × 2");
    }

    [TestMethod]
    public void TotalLifeNeedsALifeLine()
    {
        var item = Parse("""
            Item Class: Rings
            Rarity: Rare
            Storm Loop
            Iron Ring
            --------
            Item Level: 80
            --------
            +12 to Strength (implicit)
            --------
            +40 to Strength
            +20 to Strength and Dexterity
            """, GameId.Poe1);
        var filters = new TradeQueryBuilder().CreateDefaultFilters(item, Stats(), new TradeQueryOptions(Games.Poe1.FilterLayout));

        Assert.IsFalse(filters.Any(f => f.Key == "pseudo:life"));
        var str = filters.Single(f => f.Key == "pseudo:str");
        Assert.AreEqual(72d, str.RolledValue, "12 + 40 + 20");
        Assert.IsFalse(str.Enabled, "attribute totals are offered, not searched");
        Assert.IsFalse(filters.Any(f => f.Key == "pseudo:dex"), "one Dexterity line: nothing to add up");
        Assert.IsTrue(filters.Single(f => f.StatId == "explicit.stat_str").Enabled);
    }

    [TestMethod]
    public void AllResistancesCountOncePerElementAndListPerElementTotals()
    {
        var item = Parse("""
            Item Class: Rings
            Rarity: Rare
            Storm Loop
            Two-Stone Ring
            --------
            Item Level: 84
            --------
            +12% to all Elemental Resistances (implicit)
            --------
            +40% to Fire Resistance
            +30% to Cold Resistance
            """, GameId.Poe1);
        var filters = new TradeQueryBuilder().CreateDefaultFilters(item, Stats(), new TradeQueryOptions(Games.Poe1.FilterLayout));

        Assert.AreEqual(106d, filters.Single(f => f.Key == "pseudo:ele_res").RolledValue, "12 × 3 + 40 + 30");

        var fire = filters.Single(f => f.Key == "pseudo:fire_res");
        Assert.AreEqual(52d, fire.RolledValue);
        Assert.IsFalse(fire.Enabled);
        Assert.AreEqual(42d, filters.Single(f => f.Key == "pseudo:cold_res").RolledValue);
        Assert.IsFalse(filters.Any(f => f.Key == "pseudo:lightning_res"), "only the implicit adds lightning: nothing to add up");
    }

    [TestMethod]
    public void FireAndChaosLineIsLeftOffOnlyWhenBothTotalsAreSearched()
    {
        const string text = """
            Item Class: Boots
            Rarity: Rare
            Gale Track
            Sharkskin Boots
            --------
            Item Level: 84
            --------
            +18% to Fire and Chaos Resistances
            +36% to Cold Resistance
            """;
        var builder = new TradeQueryBuilder();
        var options = new TradeQueryOptions(Games.Poe1.FilterLayout);

        var item = Parse(text, GameId.Poe1);
        var filters = builder.CreateDefaultFilters(item, Stats(), options);
        Assert.AreEqual(18d, filters.Single(f => f.Key == "pseudo:chaos_res").RolledValue);
        Assert.IsTrue(filters.Single(f => f.Key == "pseudo:chaos_res").Enabled);
        Assert.IsFalse(filters.Single(f => f.StatId == "explicit.stat_fire_chaos").Enabled);

        var withoutChaos = builder.CreateDefaultFilters(Parse(text, GameId.Poe1), Stats(withChaosPseudo: false), options);
        Assert.IsFalse(withoutChaos.Any(f => f.Key == "pseudo:chaos_res"));
        Assert.IsTrue(withoutChaos.Single(f => f.StatId == "explicit.stat_fire_chaos").Enabled, "its chaos part would not be searched");
        Assert.IsFalse(withoutChaos.Single(f => f.StatId == "explicit.stat_cold").Enabled);
    }

    [TestMethod]
    public void NegativeTotalIsNotSearched()
    {
        var item = Parse("""
            Item Class: Amulets
            Rarity: Rare
            Woe Charm
            Jade Amulet
            --------
            Item Level: 84
            --------
            -13% to Chaos Resistance
            +42% to Lightning Resistance
            """, GameId.Poe1);
        var filters = new TradeQueryBuilder().CreateDefaultFilters(item, Stats(), new TradeQueryOptions(Games.Poe1.FilterLayout));

        Assert.IsFalse(filters.Any(f => f.Key == "pseudo:chaos_res"));
        Assert.IsTrue(filters.Single(f => f.Key == "pseudo:ele_res").Enabled);
    }

    [TestMethod]
    public void HybridRowStaysSearchedWhenOnlyPartOfItIsCovered()
    {
        var item = Parse("""
            Item Class: Body Armours
            Rarity: Rare
            Rapture Shell
            Astral Plate
            --------
            Armour: 900 (augmented)
            --------
            Item Level: 84
            --------
            { Prefix Modifier "Rhino's" (Tier: 2) — Life, Defences, Armour }
            +120(101-150) to Armour
            +23(19-23) to maximum Life
            { Prefix Modifier "Rotund" (Tier: 3) — Life }
            +71(70-79) to maximum Life
            { Suffix Modifier "of the Volcano" (Tier: 4) — Elemental, Fire, Resistance }
            +33(30-35)% to Fire Resistance
            """, GameId.Poe1);
        var filters = new TradeQueryBuilder().CreateDefaultFilters(item, Stats(), new TradeQueryOptions(Games.Poe1.FilterLayout));

        Assert.AreEqual(94d, filters.Single(f => f.Key == "pseudo:life").RolledValue, "23 + 71");
        var hybrid = filters.Single(f => f.StatId == "explicit.stat_armour");
        Assert.AreEqual(1, hybrid.Extra.Count);
        Assert.IsTrue(hybrid.Enabled, "the armour line is not part of any total");
        Assert.IsFalse(filters.Single(f => f.StatId == "explicit.stat_life").Enabled);
        Assert.IsFalse(filters.Single(f => f.StatId == "explicit.stat_fire").Enabled);
    }

    [TestMethod]
    public void UniquesGetNoTotals()
    {
        var item = Fixture.Parse("poe1/unique-amulet.txt", GameId.Poe1);
        var filters = new TradeQueryBuilder().CreateDefaultFilters(item, Stats(), new TradeQueryOptions(Games.Poe1.FilterLayout));

        Assert.IsFalse(filters.Any(f => f.IsPseudo));
    }

    [TestMethod]
    public void TotalsAreOfferedUntickedWhenModifiersAreOffByDefault()
    {
        var item = Fixture.Parse("poe2/rare-ring-simple.txt", GameId.Poe2);
        var options = new TradeQueryOptions(Games.Poe2.FilterLayout, EnableModifiersByDefault: false);
        var filters = new TradeQueryBuilder().CreateDefaultFilters(item, Stats(), options);

        Assert.IsTrue(filters.Any(f => f.Key == "pseudo:life"));
        Assert.IsTrue(filters.Where(f => f.IsPseudo).All(f => !f.Enabled));
        Assert.AreEqual(0, QueriedStatIds(item, filters, options).Count(id => id.StartsWith("pseudo.", StringComparison.Ordinal)));
    }

    [TestMethod]
    public void WithoutPseudoStatsInTheTradeDataTheLinesAreSearched()
    {
        var item = Fixture.Parse("poe2/rare-ring-simple.txt", GameId.Poe2);
        var filters = new TradeQueryBuilder().CreateDefaultFilters(item, Stats(withPseudo: false), new TradeQueryOptions(Games.Poe2.FilterLayout));

        Assert.IsFalse(filters.Any(f => f.IsPseudo));
        Assert.IsTrue(filters.Single(f => f.StatId == "explicit.stat_life").Enabled);
        Assert.IsTrue(filters.Single(f => f.StatId == "explicit.stat_fire").Enabled);
    }
}
