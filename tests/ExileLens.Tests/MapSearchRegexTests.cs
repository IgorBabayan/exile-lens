using System.Xml.Linq;
using ExileLens.Core.Items;
using ExileLens.Core.Maps;

namespace ExileLens.Tests;

/// <summary>The stash / map device search that hides maps with a profile's dangerous modifiers.</summary>
[TestClass]
public sealed class MapSearchRegexTests
{
    private static readonly XNamespace Avalonia = "https://github.com/avaloniaui";

    private static MapModifierDefinition Def(string id, string pattern) => new(id, GameId.Poe1, pattern, "Test");

    private static ModifierProfile Profile(params (string Id, DangerLevel Level)[] rules)
    {
        var profile = new ModifierProfile { Game = GameId.Poe1 };
        foreach (var (id, level) in rules)
        {
            profile.Rules[id] = new ModifierRule { ModifierId = id, Level = level };
        }

        return profile;
    }

    private static IEnumerable<string> KeptTexts(IReadOnlyList<MapModifierDefinition> all, ModifierProfile profile, DangerLevel minimum) =>
        all.Where(d => (profile.Rules.GetValueOrDefault(d.Id)?.Level ?? DangerLevel.Unclassified) < minimum)
            .Select(d => d.Pattern.ToLowerInvariant())
            .Concat(MapSearchRegex.CommonMapText.Select(t => t.ToLowerInvariant()));

    [TestMethod]
    public void EveryCatalogModifierAloneGetsAFragmentNoOtherTextContains()
    {
        foreach (var catalog in new[] { Games.Poe1.MapModifiers, Games.Poe2.MapModifiers })
        {
            var unmatchable = 0;
            foreach (var target in catalog)
            {
                var profile = Profile((target.Id, DangerLevel.Dangerous));
                var result = MapSearchRegex.Build(catalog, profile);
                if (result.IsEmpty)
                {
                    unmatchable++;
                    Assert.AreSame(target, result.Unmatchable.Single());
                    continue;
                }

                var token = result.Included.Single().Token;
                StringAssert.Contains(target.Pattern.ToLowerInvariant(), token);
                Assert.IsFalse(KeptTexts(catalog, profile, DangerLevel.Dangerous).Any(t => t.Contains(token, StringComparison.Ordinal)),
                    $"\"{token}\" for \"{target.Pattern}\" would also hide maps with a kept modifier");
                Assert.IsTrue(token.Count(char.IsAsciiLetter) >= MapSearchRegex.MinTokenLength);
                Assert.IsTrue(token.All(c => char.IsAsciiLetterLower(c) || c is ' ' or '\''), "no regex metacharacters or digits");
                Assert.AreEqual(token.Trim(), token);
            }

            Assert.IsTrue(unmatchable <= 2, $"{unmatchable} modifiers cannot be told apart");
        }
    }

    [TestMethod]
    public void SearchHidesTheMapCarryingADangerousModifier()
    {
        var catalog = Games.Poe1.MapModifiers;
        var target = catalog.Single(d => d.Pattern.Contains("Cursed with Elemental Weakness", StringComparison.OrdinalIgnoreCase));
        var result = MapSearchRegex.Build(catalog, Profile((target.Id, DangerLevel.Dangerous)));

        Assert.IsTrue(result.Text.StartsWith("\"!", StringComparison.Ordinal) && result.Text.EndsWith('"'));
        var map = Fixture.Load("poe1/cemetery-map.txt").ToLowerInvariant();
        StringAssert.Contains(map, result.Included.Single().Token, "the stash search matches this map, so the '!' hides it");
    }

    [TestMethod]
    public void SearchKeepsAMapWithoutTheDangerousModifiers()
    {
        var catalog = Games.Poe2.MapModifiers;
        var waystone = Fixture.Load("poe2/waystone-t15.txt").ToLowerInvariant();
        var absent = catalog.Where(d => !waystone.Contains(ModifierStem(d.Pattern), StringComparison.Ordinal)).Take(4).ToArray();
        Assert.AreEqual(4, absent.Length);

        var result = MapSearchRegex.Build(catalog, Profile(absent.Select(d => (d.Id, DangerLevel.Dangerous)).ToArray()));

        Assert.AreEqual(4, result.Included.Count);
        foreach (var term in result.Included)
        {
            Assert.IsFalse(waystone.Contains(term.Token, StringComparison.Ordinal), $"\"{term.Token}\" would hide a waystone without {term.Description}");
        }
    }

    private static string ModifierStem(string pattern) => pattern.ToLowerInvariant().Split('#').MaxBy(p => p.Length)!.Trim();

    [TestMethod]
    public void LongSearchesKeepDangerousFirstAndReportWhatDidNotFit()
    {
        var catalog = Games.Poe1.MapModifiers;
        var rules = catalog.Select((d, i) => (d.Id, i % 2 == 0 ? DangerLevel.Dangerous : DangerLevel.Warning)).ToArray();

        var result = MapSearchRegex.Build(catalog, Profile(rules), DangerLevel.Warning);

        Assert.IsTrue(result.Text.Length <= MapSearchRegex.MaxLength);
        Assert.IsTrue(result.Skipped.Count > 0, "122 modifiers do not fit in 50 characters");
        var dangerousLeft = result.Skipped.Where(t => t.Level == DangerLevel.Dangerous).ToList();
        var free = MapSearchRegex.MaxLength - result.Text.Length;
        Assert.IsTrue(dangerousLeft.All(t => t.Token.Length + 1 > free), "a dangerous modifier is left out only when it no longer fits");
        Assert.IsTrue(result.Included.Count(t => t.Level == DangerLevel.Dangerous) > dangerousLeft.Count, "dangerous modifiers are covered first");

        var tokens = result.Text.Trim('"').TrimStart('!').Split('|');
        Assert.AreEqual(tokens.Length, tokens.Distinct().Count(), "no fragment twice");
        Assert.IsTrue(result.Included.All(t => tokens.Contains(t.Token)));
        Assert.AreEqual(catalog.Count, result.Included.Count + result.Skipped.Count + result.Unmatchable.Count);
    }

    [TestMethod]
    public void WarningsAreHiddenOnlyWhenAsked()
    {
        var defs = new[] { Def("a", "Monsters reflect #% of Physical Damage"), Def("b", "Players have #% less Armour"), Def("c", "Area contains many Totems") };
        var profile = Profile(("a", DangerLevel.Dangerous), ("b", DangerLevel.Warning), ("c", DangerLevel.Safe));

        CollectionAssert.AreEqual(new[] { "a" }, MapSearchRegex.Build(defs, profile).Included.Select(t => t.ModifierId).ToArray());
        CollectionAssert.AreEquivalent(new[] { "a", "b" }, MapSearchRegex.Build(defs, profile, DangerLevel.Warning).Included.Select(t => t.ModifierId).ToArray());
    }

    [TestMethod]
    public void ModifiersSharingAFragmentShareOneTerm()
    {
        var defs = new[]
        {
            Def("ele", "Rare Monsters have Elemental Thorns reflecting # Elemental Damage"),
            Def("phys", "Rare Monsters have Physical Thorns reflecting # Physical Damage"),
            Def("life", "Monsters have #% increased maximum Life"),
        };

        var result = MapSearchRegex.Build(defs, Profile(("ele", DangerLevel.Dangerous), ("phys", DangerLevel.Dangerous)));

        Assert.AreEqual(2, result.Included.Count);
        Assert.AreEqual(result.Included[0].Token, result.Included[1].Token, "one fragment covers both");
        Assert.AreEqual($"\"!{result.Included[0].Token}\"", result.Text);
    }

    [TestMethod]
    public void TextContainedInAKeptModifierCannotBeSearched()
    {
        var defs = new[] { Def("blind", "Monsters Blind on Hit"), Def("blind_spells", "Monsters Blind on Hit with Spells") };

        var result = MapSearchRegex.Build(defs, Profile(("blind", DangerLevel.Dangerous)));

        Assert.IsTrue(result.IsEmpty);
        Assert.AreEqual(string.Empty, result.Text);
        Assert.AreEqual("blind", result.Unmatchable.Single().Id);
    }

    [TestMethod]
    public void NothingDangerousIsAnEmptySearch()
    {
        var result = MapSearchRegex.Build(Games.Poe2.MapModifiers, Profile());

        Assert.IsTrue(result.IsEmpty);
        Assert.AreEqual(0, result.Skipped.Count + result.Unmatchable.Count);
    }

    [TestMethod]
    public void OnlyWarningOrDangerousCanBeHidden() =>
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => MapSearchRegex.Build(Games.Poe2.MapModifiers, Profile(), DangerLevel.Safe));

    [TestMethod]
    public void CommonMapTextIsNeverATerm()
    {
        var defs = new[] { Def("qty", "#% increased Quantity of Items found in this Area"), Def("other", "Monsters have #% increased Accuracy Rating") };

        var token = MapSearchRegex.Build(defs, Profile(("qty", DangerLevel.Dangerous))).Included.Single().Token;

        Assert.IsFalse(MapSearchRegex.CommonMapText.Any(t => t.Contains(token, StringComparison.OrdinalIgnoreCase)),
            $"\"{token}\" would match every map's properties");
    }

    [TestMethod]
    public void MapModifiersPageShowsTheSearchWithCopy()
    {
        var view = XDocument.Load(Path.Combine(AppContext.BaseDirectory, "Views", "MapModifiersView.axaml"));

        var box = view.Descendants(Avalonia + "TextBox").Single(t => (string?)t.Attribute("Text") == "{Binding StashSearch}");
        Assert.AreEqual("True", (string?)box.Attribute("IsReadOnly"));
        Assert.IsTrue(view.Descendants(Avalonia + "Button").Any(b => (string?)b.Attribute("Command") == "{Binding CopyStashSearchCommand}"));
        Assert.IsTrue(view.Descendants(Avalonia + "CheckBox").Any(c => (string?)c.Attribute("IsChecked") == "{Binding SearchIncludesWarnings}"));
    }
}
