using ExileLens.Core.Items;
using ExileLens.Core.Trade;

namespace ExileLens.Tests;

/// <summary>Crucible, synthesis, Foulborn and corruption modifiers are selected by default in the price check.</summary>
[TestClass]
public sealed class SignatureModifierDefaultsTests
{
    private static StatIndex Stats() => new(
    [
        new TradeStat("explicit.stat_life", "+# to maximum Life", "explicit"),
        new TradeStat("implicit.stat_spell_damage", "#% increased Spell Damage", "implicit"),
        new TradeStat("mutated.stat_no_reflect", "Damage cannot be Reflected", "mutated"),
        new TradeStat("implicit.stat_max_life", "#% increased maximum Life", "implicit"),
        new TradeStat("implicit.stat_curse_ele_weakness", "Curse Enemies with Elemental Weakness on Hit", "implicit"),
        new TradeStat("explicit.stat_crit_multi", "+#% to Global Critical Strike Multiplier", "explicit"),
        new TradeStat("crucible.stat_added_phys", "Adds # to # Physical Damage", "crucible"),
        new TradeStat("implicit.stat_attack_speed", "#% increased Attack Speed", "implicit"),
        new TradeStat("explicit.stat_attack_speed", "#% increased Attack Speed", "explicit"),
        new TradeStat("enchant.stat_phys_magnitude", "#% increased Explicit Physical Modifier magnitudes", "enchant"),
        new TradeStat("implicit.stat_block_recover", "Recover #% of Life when you Block", "implicit"),
        new TradeStat("explicit.stat_spell_crit", "#% increased Spell Critical Strike Chance", "explicit"),
        new TradeStat("implicit.stat_all_attributes", "+# to all Attributes", "implicit"),
    ]);

    private static IReadOnlyList<SearchFilter> Filters(string fixture, bool enableModifiers = true)
    {
        var item = Fixture.Parse(fixture, GameId.Poe1);
        var options = new TradeQueryOptions(Games.Poe1.FilterLayout, EnableModifiersByDefault: enableModifiers);
        return new TradeQueryBuilder().CreateDefaultFilters(item, Stats(), options);
    }

    private static SearchFilter Stat(IReadOnlyList<SearchFilter> filters, string id, ModifierKind? kind = null) =>
        filters.Single(f => f.Kind == FilterKind.Stat && f.StatId == id && (kind is null || f.ModifierKind == kind));

    [TestMethod]
    public void AdvancedCorruptionHeaderFlagsCorruptionImplicits()
    {
        var item = Fixture.Parse("poe1/twice-corrupted-unique-gloves-advanced.txt", GameId.Poe1);

        var corruption = item.Modifiers.Where(m => m.IsCorruption).Select(m => m.Text).ToList();
        CollectionAssert.AreEqual(new[]
        {
            "Curse Enemies with Elemental Weakness on Hit",
            "5% increased maximum Life",
        }, corruption);
        Assert.IsTrue(item.Modifiers.Where(m => m.Kind != ModifierKind.Implicit).All(m => !m.IsCorruption));
    }

    [TestMethod]
    public void RegularImplicitHeaderIsNotCorruption()
    {
        var item = Fixture.Parse("poe1/foulborn-unique-shield-advanced.txt", GameId.Poe1);

        Assert.IsFalse(item.Modifiers.Any(m => m.IsCorruption));
    }

    [TestMethod]
    public void CorruptionImplicitsOfUniqueAreSelected()
    {
        var filters = Filters("poe1/twice-corrupted-unique-gloves-advanced.txt");

        Assert.IsTrue(Stat(filters, "implicit.stat_max_life").Enabled);
        Assert.IsTrue(Stat(filters, "implicit.stat_curse_ele_weakness").Enabled);
        Assert.IsFalse(Stat(filters, "explicit.stat_crit_multi").Enabled, "regular unique rolls stay off");
    }

    [TestMethod]
    public void FoulbornModifierOfUniqueIsSelected()
    {
        var filters = Filters("poe1/foulborn-unique-shield-advanced.txt");

        Assert.IsTrue(Stat(filters, "mutated.stat_no_reflect").Enabled);
        Assert.IsFalse(Stat(filters, "explicit.stat_life").Enabled);
        Assert.IsFalse(Stat(filters, "implicit.stat_spell_damage").Enabled, "a base implicit is not a signature modifier");
    }

    [TestMethod]
    public void CrucibleAndSynthesisedImplicitsAreSelectedEvenWithModifiersOffByDefault()
    {
        var filters = Filters("poe1/crucible-synthesised-bow-advanced.txt", enableModifiers: false);

        Assert.IsTrue(Stat(filters, "crucible.stat_added_phys").Enabled);
        Assert.IsTrue(Stat(filters, "implicit.stat_attack_speed").Enabled, "synthesised implicit");
        Assert.IsFalse(Stat(filters, "explicit.stat_attack_speed", ModifierKind.Explicit).Enabled, "the setting still governs regular modifiers");
        Assert.IsTrue(Stat(filters, "explicit.stat_attack_speed", ModifierKind.Crucible).Enabled, "a crucible line resolved via the explicit fallback");
        Assert.IsFalse(Stat(filters, "enchant.stat_phys_magnitude").Enabled);
    }

    [TestMethod]
    public void SimpleCopySynthesisedImplicitIsSelected()
    {
        var filters = Filters("poe1/synthesised-rare-shield.txt", enableModifiers: false);

        Assert.IsTrue(Stat(filters, "implicit.stat_block_recover").Enabled);
        Assert.IsFalse(Stat(filters, "explicit.stat_spell_crit").Enabled);
    }

    [TestMethod]
    public void PlainUniqueImplicitStaysOff()
    {
        var filters = Filters("poe1/unique-amulet.txt");

        Assert.IsFalse(Stat(filters, "implicit.stat_all_attributes").Enabled);
    }

    [TestMethod]
    public void SelectedSignatureModifierIsSearched()
    {
        var item = Fixture.Parse("poe1/foulborn-unique-shield-advanced.txt", GameId.Poe1);
        var builder = new TradeQueryBuilder();
        var options = new TradeQueryOptions(Games.Poe1.FilterLayout);

        var query = builder.Build(item, builder.CreateDefaultFilters(item, Stats(), options), options)["query"]!;

        var ids = query["stats"]![0]!["filters"]!.AsArray().Select(f => f!["id"]!.GetValue<string>()).ToList();
        CollectionAssert.AreEqual(new[] { "mutated.stat_no_reflect" }, ids);
    }
}
