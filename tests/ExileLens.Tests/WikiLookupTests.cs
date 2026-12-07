using System.Text.Json;
using System.Xml.Linq;
using ExileLens.Application.Capture;
using ExileLens.Application.Chat;
using ExileLens.Application.Platform;
using ExileLens.Application.Settings;
using ExileLens.Application.Storage;
using ExileLens.Core.Items;

namespace ExileLens.Tests;

/// <summary>The wiki lookup shortcut: which page an item opens, its default binding and its settings.</summary>
[TestClass]
public sealed class WikiLookupTests
{
    private static readonly XNamespace Avalonia = "https://github.com/avaloniaui";

    [TestMethod]
    [DataRow("poe1/unique-amulet.txt", GameId.Poe1, "Astramentis")]
    [DataRow("poe1/foulborn-unique-belt-mutated.txt", GameId.Poe1, "Soul Tether")]
    [DataRow("poe1/unidentified-unique-bow.txt", GameId.Poe1, "Imperial Bow")]
    [DataRow("poe1/rare-gloves.txt", GameId.Poe1, "Sorcerer Gloves")]
    [DataRow("poe1/divination-card-doedres-madness.txt", GameId.Poe1, "Doedre's Madness")]
    [DataRow("poe1/imbued-transfigured-gem.txt", GameId.Poe1, "Arc of Oscillating")]
    [DataRow("poe2/exalted-orb.txt", GameId.Poe2, "Exalted Orb")]
    [DataRow("poe2/rare-ring-simple.txt", GameId.Poe2, "Gold Ring")]
    public void PageIsTheUniqueOrTheBaseType(string fixture, GameId game, string expected) =>
        Assert.AreEqual(expected, ItemReference.PageName(Fixture.Parse(fixture, game)));

    [TestMethod]
    public void WikiUrlsUseUnderscoresAndEncodeTheRest()
    {
        var card = Fixture.Parse("poe1/divination-card-doedres-madness.txt", GameId.Poe1);
        var orb = Fixture.Parse("poe2/exalted-orb.txt", GameId.Poe2);

        Assert.AreEqual("https://www.poewiki.net/wiki/Doedre%27s_Madness", ItemReference.Url(GameId.Poe1, card, ItemReferenceSite.Wiki));
        Assert.AreEqual("https://www.poe2wiki.net/wiki/Exalted_Orb", ItemReference.Url(GameId.Poe2, orb, ItemReferenceSite.Wiki));
    }

    [TestMethod]
    public void PoedbUrlsDropApostrophes()
    {
        var card = Fixture.Parse("poe1/divination-card-doedres-madness.txt", GameId.Poe1);
        var orb = Fixture.Parse("poe2/exalted-orb.txt", GameId.Poe2);

        Assert.AreEqual("https://poedb.tw/us/Doedres_Madness", ItemReference.Url(GameId.Poe1, card, ItemReferenceSite.PoeDb));
        Assert.AreEqual("https://poe2db.tw/us/Exalted_Orb", ItemReference.Url(GameId.Poe2, orb, ItemReferenceSite.PoeDb));
    }

    [TestMethod]
    public void UrlIsAbsoluteHttps()
    {
        var item = Fixture.Parse("poe1/foulborn-unique-belt-mutated.txt", GameId.Poe1);
        foreach (var site in Enum.GetValues<ItemReferenceSite>())
        {
            Assert.IsTrue(Uri.TryCreate(ItemReference.Url(GameId.Poe1, item, site), UriKind.Absolute, out var uri));
            Assert.AreEqual(Uri.UriSchemeHttps, uri!.Scheme);
            Assert.IsTrue(uri.AbsoluteUri.EndsWith("Soul_Tether", StringComparison.Ordinal), "a Foulborn copy opens the plain unique");
        }
    }

    [TestMethod]
    public void AltWIsTheDefaultAndCanBeCleared()
    {
        var g = new GameSettings();
        Assert.AreEqual("Alt+W", g.WikiLookupHotkey);
        var errors = GameActionCoordinator.Validate(g, out var chords);
        Assert.AreEqual(0, errors.Count, "the defaults do not clash");
        Assert.AreEqual(new KeyChord(HotkeyModifiers.Alt, "W"), chords[HotkeyAction.WikiLookup]);
        Assert.AreEqual(4, chords.Count);

        g.WikiLookupHotkey = "";
        GameActionCoordinator.Validate(g, out chords);
        Assert.IsFalse(chords.ContainsKey(HotkeyAction.WikiLookup));
        Assert.AreEqual("Wiki lookup", GameActionCoordinator.Describe(HotkeyAction.WikiLookup));
    }

    [TestMethod]
    public void ClashWithAnotherShortcutIsReported()
    {
        var g = new GameSettings { WikiLookupHotkey = "alt + d" };

        var errors = GameActionCoordinator.Validate(g, out var chords);

        StringAssert.Contains(errors[HotkeyAction.WikiLookup], "Map modifier check");
        Assert.IsFalse(chords.ContainsKey(HotkeyAction.WikiLookup));
    }

    [TestMethod]
    public void ChatCommandOnTheLookupKeyIsAConflict()
    {
        var settings = new AppSettings();
        var command = new ChatCommand { Text = "/hideout", Hotkey = "Alt+W" };
        settings.Chat.Commands = [.. settings.Chat.Commands, command];

        var errors = ChatCommandRules.Validate(settings, out _);

        StringAssert.Contains(errors[command], "Wiki lookup");
    }

    [TestMethod]
    public void SettingsKeepTheSiteAndOlderFilesGetTheDefaults()
    {
        var settings = new AppSettings();
        Assert.AreEqual(ItemReferenceSite.Wiki, settings.General.ReferenceSite);
        settings.General.ReferenceSite = ItemReferenceSite.PoeDb;

        var json = JsonSerializer.Serialize(settings, AppJsonContext.Default.AppSettings);
        StringAssert.Contains(json, "\"referenceSite\": \"PoeDb\"");
        Assert.AreEqual(ItemReferenceSite.PoeDb, JsonSerializer.Deserialize(json, AppJsonContext.Default.AppSettings)!.General.ReferenceSite);

        var old = JsonSerializer.Deserialize("""{ "schemaVersion": 1, "poe1": { "priceCheckHotkey": "Ctrl+D" } }""", AppJsonContext.Default.AppSettings)!;
        Assert.AreEqual("Alt+W", old.For(GameId.Poe1).WikiLookupHotkey);
        Assert.AreEqual(ItemReferenceSite.Wiki, old.General.ReferenceSite);
    }

    [TestMethod]
    public void SettingsPageOffersTheShortcutAndTheSite()
    {
        var view = XDocument.Load(Path.Combine(AppContext.BaseDirectory, "Views", "SettingsView.axaml"));

        var box = view.Descendants(Avalonia + "TextBox").Single(t => (string?)t.Attribute("Text") == "{Binding WikiLookupHotkey}");
        Assert.AreEqual("shortcut", (string?)box.Attribute("Classes"), "captures the key combination like the other shortcuts");
        Assert.IsTrue(view.Descendants(Avalonia + "ComboBox").Any(c =>
            (string?)c.Attribute("ItemsSource") == "{Binding ReferenceSites}" && (string?)c.Attribute("SelectedItem") == "{Binding ReferenceSite}"));
    }
}
