using System.Xml.Linq;
using ExileLens.Core.Items;

namespace ExileLens.Tests;

/// <summary>PoE 1 crucible passives: parsed as their own modifier origin and drawn in the in-game crucible color.</summary>
[TestClass]
public sealed class CrucibleModifierTests
{
    private static readonly XNamespace Avalonia = "https://github.com/avaloniaui";
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";

    [TestMethod]
    public void AdvancedCrucibleHeaderMarksCrucibleModifiers()
    {
        var item = Fixture.Parse("poe1/crucible-synthesised-bow-advanced.txt", GameId.Poe1);

        var crucible = item.Modifiers.Where(m => m.Kind == ModifierKind.Crucible).Select(m => m.Text).ToList();
        CollectionAssert.AreEqual(new[]
        {
            "Adds 11 to 26 Physical Damage",
            "30% increased Attack Speed",
            "15% less Global Damage",
            "15% increased Explicit Physical and Chaos Damage Modifier magnitudes",
            "Rampage",
            "Trigger Level 20 Tornado when you Attack with Split Arrow or Tornado Shot",
        }, crucible, "reminder text and the Unscalable Value note are not modifiers");
    }

    [TestMethod]
    public void CrucibleAffixesKeepTheirTierAndOtherSlot()
    {
        var item = Fixture.Parse("poe1/crucible-synthesised-bow-advanced.txt", GameId.Poe1);

        var affixes = item.Affixes.Where(a => a.Kind == ModifierKind.Crucible).ToList();
        CollectionAssert.AreEqual(new int?[] { 5, 3, 2, 1, 1 }, affixes.Select(a => a.Tier).ToArray());
        Assert.IsTrue(affixes.All(a => a.Slot == AffixSlot.Other));
        Assert.AreEqual(2, affixes[1].LineIndexes.Count, "a two-line crucible node stays one affix");
    }

    [TestMethod]
    public void CrucibleItemKeepsRegularModifierOrigins()
    {
        var item = Fixture.Parse("poe1/crucible-synthesised-bow-advanced.txt", GameId.Poe1);

        Assert.AreEqual(2, item.Modifiers.Count(m => m.Kind == ModifierKind.Enchant));
        Assert.AreEqual(3, item.Modifiers.Count(m => m.Kind == ModifierKind.Implicit));
        Assert.AreEqual(ModifierKind.Explicit, item.Modifiers.Single(m => m.Text == "179% increased Physical Damage").Kind);
        Assert.AreEqual(ModifierKind.Explicit, item.Modifiers.Single(m => m.Text == "19% increased Attack Speed").Kind);
        Assert.IsTrue(item.IsSynthesised);
        Assert.AreEqual("Spine Bow", item.BaseType);
    }

    [TestMethod]
    public void SimpleCopyCrucibleSuffixMarksCrucibleModifier()
    {
        var body = ModifierText.StripKindSuffix("30% increased Attack Speed (crucible)", out var kind).ToString();

        Assert.AreEqual("30% increased Attack Speed", body);
        Assert.AreEqual(ModifierKind.Crucible, kind);
    }

    [TestMethod]
    public void DarkThemeUsesInGameCrucibleColor()
    {
        Assert.AreEqual("#FF7339", BrushColor("Dark", "ModCrucibleBrush"), "rgb(255, 115, 57) as in the game tooltip");
        Assert.AreEqual(BrushColor("Dark", "ModCrucibleBrush"), ThemeColor("Dark", "ModCrucibleColor"));
    }

    [TestMethod]
    public void LightThemeDefinesCrucibleBrush()
    {
        Assert.IsNotNull(BrushColor("Light", "ModCrucibleBrush"));
        Assert.AreEqual(BrushColor("Light", "ModCrucibleBrush"), ThemeColor("Light", "ModCrucibleColor"));
    }

    [TestMethod]
    public void OverlayStylesCrucibleModifierLinesAndTags()
    {
        var view = XDocument.Load(Path.Combine(AppContext.BaseDirectory, "Views", "PriceCheckOverlayView.axaml"));

        var selectors = view.Descendants(Avalonia + "Style").Select(s => (string?)s.Attribute("Selector")).ToList();
        CollectionAssert.Contains(selectors, "TextBlock.mod.crucible");
        CollectionAssert.Contains(selectors, "TextBlock.mod.crucible Run.tag");

        // Every element tinted by origin (single-line row, multi-line tag and each multi-line line) gets the crucible class.
        var tinted = view.Descendants().Where(e => e.Attribute("Classes.foulborn") is not null).ToList();
        Assert.AreEqual(3, tinted.Count);
        Assert.IsTrue(tinted.All(e => (string?)e.Attribute("Classes.crucible") == "{Binding IsCrucible}"));
    }

    private static XElement ThemeDictionary(string theme)
    {
        var tokens = XDocument.Load(Path.Combine(AppContext.BaseDirectory, "Themes", "Tokens.axaml"));
        return tokens.Descendants(Avalonia + "ResourceDictionary").Single(d => (string?)d.Attribute(Xaml + "Key") == theme);
    }

    private static string? BrushColor(string theme, string key) =>
        (string?)ThemeDictionary(theme).Elements(Avalonia + "SolidColorBrush")
            .SingleOrDefault(b => (string?)b.Attribute(Xaml + "Key") == key)?.Attribute("Color");

    private static string? ThemeColor(string theme, string key) =>
        ThemeDictionary(theme).Elements(Avalonia + "Color").SingleOrDefault(c => (string?)c.Attribute(Xaml + "Key") == key)?.Value;
}
