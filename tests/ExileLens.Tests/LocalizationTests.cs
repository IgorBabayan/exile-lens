using System.Reflection;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using ExileLens.Application.Localization;

namespace ExileLens.Tests;

/// <summary>UI string tables (English, Ukrainian, Russian), plural rules and the views translated so far.</summary>
[TestClass]
public sealed partial class LocalizationTests
{
    private static readonly XNamespace Avalonia = "https://github.com/avaloniaui";

    /// <summary>Views whose every user-facing text comes from the string tables.</summary>
    private static readonly string[] TranslatedViews = ["PriceCheckOverlayView.axaml", "MapOverlayView.axaml", "TradeToastWindow.axaml"];

    private static XDocument View(string name) => XDocument.Load(Path.Combine(AppContext.BaseDirectory, "Views", name));

    [TestMethod]
    public void EveryLanguageHasEveryEnglishKeyAndNothingElse()
    {
        var english = Localizer.Table("en");
        Assert.IsTrue(english.Count > 100);
        foreach (var language in Localizer.Languages)
        {
            var table = Localizer.Table(language.Code);
            CollectionAssert.AreEquivalent(english.Keys.ToArray(), table.Keys.ToArray(), language.Code);
            Assert.IsTrue(table.Values.All(v => v.Trim().Length > 0), $"{language.Code}: empty string");
        }
    }

    [TestMethod]
    public void TranslationsKeepThePlaceholders()
    {
        var english = Localizer.Table("en");
        foreach (var language in Localizer.Languages)
        {
            foreach (var (key, text) in Localizer.Table(language.Code))
            {
                CollectionAssert.AreEquivalent(Placeholders(english[key]), Placeholders(text), $"{language.Code}: {key}");
                _ = string.Format(System.Globalization.CultureInfo.InvariantCulture, text, 1, 2, 3); // well-formed
            }
        }
    }

    private static string[] Placeholders(string text) => Placeholder().Matches(text).Select(m => m.Value).Distinct().Order(StringComparer.Ordinal).ToArray();

    [GeneratedRegex(@"\{\d+\}")]
    private static partial Regex Placeholder();

    [TestMethod]
    public void EveryKeyUsedInCodeExists()
    {
        var english = Localizer.Table("en");
        var keys = typeof(Texts).GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(f => f.IsLiteral)
            .Select(f => (string)f.GetRawConstantValue()!)
            .ToList();
        Assert.IsTrue(keys.Count > 100);
        foreach (var key in keys)
        {
            Assert.IsTrue(english.ContainsKey(key) || english.ContainsKey(key + ".one"), key);
            if (english.ContainsKey(key + ".one"))
            {
                Assert.IsTrue(english.ContainsKey(key + ".few") && english.ContainsKey(key + ".many"), key + ": every plural form");
            }
        }
    }

    [TestMethod]
    public void EveryKeyUsedInViewsExists()
    {
        var english = Localizer.Table("en");
        var used = 0;
        foreach (var name in TranslatedViews.Append("MainWindow.axaml"))
        {
            foreach (var attribute in View(name).Descendants().Attributes())
            {
                foreach (Match m in TrKey().Matches(attribute.Value))
                {
                    Assert.IsTrue(english.ContainsKey(m.Groups["key"].Value), $"{name}: {m.Groups["key"].Value}");
                    used++;
                }
            }
        }

        Assert.IsTrue(used > 40);
    }

    [GeneratedRegex(@"\{loc:Tr (?<key>[A-Za-z0-9_.]+)\}")]
    private static partial Regex TrKey();

    [TestMethod]
    public void TranslatedViewsHaveNoHardCodedText()
    {
        string[] userFacing = ["Text", "Content", "ToolTip.Tip", "PlaceholderText", "Header", "OnContent", "OffContent"];
        foreach (var name in TranslatedViews)
        {
            foreach (var element in View(name).Descendants())
            {
                foreach (var attribute in element.Attributes().Where(a => userFacing.Contains(a.Name.LocalName)))
                {
                    var value = attribute.Value;
                    Assert.IsTrue(value.Length == 0 || value.StartsWith('{'), $"{name}: <{element.Name.LocalName} {attribute.Name.LocalName}=\"{value}\"> is not translated");
                }
            }
        }
    }

    [TestMethod]
    [DataRow("uk", 1, PluralForm.One)]
    [DataRow("uk", 2, PluralForm.Few)]
    [DataRow("uk", 4, PluralForm.Few)]
    [DataRow("uk", 5, PluralForm.Many)]
    [DataRow("uk", 11, PluralForm.Many)]
    [DataRow("uk", 12, PluralForm.Many)]
    [DataRow("uk", 21, PluralForm.One)]
    [DataRow("ru", 22, PluralForm.Few)]
    [DataRow("ru", 111, PluralForm.Many)]
    [DataRow("ru", 0, PluralForm.Many)]
    [DataRow("en", 1, PluralForm.One)]
    [DataRow("en", 2, PluralForm.Many)]
    [DataRow("en", 0, PluralForm.Many)]
    public void PluralRules(string code, int count, PluralForm expected) =>
        Assert.AreEqual(expected, Localizer.FormOf(code, count));

    [TestMethod]
    public void PluralTextsPickTheRightForm()
    {
        var uk = Localizer.Load("uk");
        Assert.AreEqual("1 відповідний лот · x", uk.Plural(Texts.PriceMatchingListings, 1, "x"));
        Assert.AreEqual("3 відповідні лоти · x", uk.Plural(Texts.PriceMatchingListings, 3, "x"));
        Assert.AreEqual("25 відповідних лотів · x", uk.Plural(Texts.PriceMatchingListings, 25, "x"));
        Assert.AreEqual("7 дней", Localizer.Load("ru").Plural(Texts.PriceTrendDays, 7));
        Assert.AreEqual("7 days", Localizer.Load("en").Plural(Texts.PriceTrendDays, 7));
        Assert.AreEqual("1 day", Localizer.Load("en").Plural(Texts.PriceTrendDays, 1));
    }

    [TestMethod]
    public void UnknownLanguageIsEnglishAndMissingKeysShowTheKey()
    {
        var localizer = Localizer.Load("xx");
        Assert.AreEqual("en", localizer.Code);
        Assert.AreEqual("Price check", localizer[Texts.PriceTitle]);
        Assert.AreEqual("no.such.key", localizer["no.such.key"]);
        Assert.AreEqual("Перевірка ціни", Localizer.Load("UK")[Texts.PriceTitle], "codes are case-insensitive");
        Assert.AreEqual("Не удалось открыть браузер", Localizer.Load("ru")[Texts.NoticeBrowserTitle]);
        Assert.AreEqual("Тир 16 · Cemetery Map", Localizer.Load("ru").Format(Texts.MapTierOf, 16, "Cemetery Map"));
    }

    [TestMethod]
    public void LanguagesAreListedByTheirOwnNames()
    {
        CollectionAssert.AreEqual(new[] { "en", "uk", "ru" }, Localizer.Languages.Select(l => l.Code).ToArray());
        CollectionAssert.AreEqual(new[] { "English", "Українська", "Русский" }, Localizer.Languages.Select(l => l.NativeName).ToArray());
    }

    [TestMethod]
    public void OverlaysDeclareTheMarkupExtensionNamespace()
    {
        foreach (var name in TranslatedViews.Append("MainWindow.axaml"))
        {
            var root = View(name).Root!;
            Assert.AreEqual("using:ExileLens.App.Localization", (string?)root.Attribute(XNamespace.Xmlns + "loc"), name);
        }
    }
}
