using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using ExileLens.Core.Items;
using ExileLens.Core.Trade;
using ExileLens.Infrastructure.Trade;

namespace ExileLens.Tests;

/// <summary>Chronicle of Atzoatl: parsed rooms grouped as open / closed (obstructed) and searched by room and area level.</summary>
[TestClass]
public sealed class TempleChronicleTests
{
    // Shape of the live api/trade/data/stats "Pseudo" group: one "Has Room: …" stat per room, valued 1 (open) / 2 (obstructed).
    private const string StatsJson = """
        {"result":[{"id":"pseudo","label":"Pseudo","entries":[
          {"id":"pseudo.pseudo_temple_apex","text":"Has Room: Apex of Atzoatl","type":"pseudo"},
          {"id":"pseudo.pseudo_temple_gem_room_3","text":"Has Room: Doryani's Institute (Tier 3)","type":"pseudo"},
          {"id":"pseudo.pseudo_temple_corruption_room_3","text":"Has Room: Locus of Corruption (Tier 3)","type":"pseudo"},
          {"id":"pseudo.pseudo_temple_currency_vault_3","text":"Has Room: Wealth of the Vaal (Tier 3)","type":"pseudo"},
          {"id":"pseudo.pseudo_temple_boss_lightning_1","text":"Has Room: Lightning Workshop (Tier 1)","type":"pseudo"},
          {"id":"pseudo.pseudo_temple_torment_3","text":"Has Room: Sadist's Den (Tier 3)","type":"pseudo"},
          {"id":"pseudo.pseudo_temple_sacrifice_room_2","text":"Has Room: Hall of Offerings (Tier 2)","type":"pseudo"},
          {"id":"pseudo.pseudo_temple_banquet_hall","text":"Has Room: Banquet Hall","type":"pseudo"},
          {"id":"pseudo.pseudo_temple_strongbox_1","text":"Has Room: Strongbox Chamber (Tier 1)","type":"pseudo"},
          {"id":"pseudo.pseudo_logbook_area_vaal_temple","text":"Has Logbook Area: Vaal Temple","type":"pseudo"}
        ]},{"id":"explicit","label":"Explicit","entries":[
          {"id":"explicit.stat_life","text":"+# to maximum Life","type":"explicit"}
        ]}]}
        """;

    private static StatIndex Stats()
    {
        using var doc = JsonDocument.Parse(StatsJson);
        return new StatIndex(TradeDataProvider.ParseStats(doc.RootElement).ToList());
    }

    private static (ParsedItem Item, TradeQueryBuilder Builder, TradeQueryOptions Options, IReadOnlyList<SearchFilter> Filters) Build(string fixture)
    {
        var item = Fixture.Parse(fixture, GameId.Poe1);
        var builder = new TradeQueryBuilder();
        var options = new TradeQueryOptions(Games.Poe1.FilterLayout);
        return (item, builder, options, builder.CreateDefaultFilters(item, Stats(), options));
    }

    private static JsonArray StatFilters(JsonNode query) => query["stats"]![0]!["filters"]!.AsArray();

    [TestMethod]
    public void ChronicleParsesOpenRoomsTiersAndAreaLevel()
    {
        var item = Fixture.Parse("poe1/chronicle-of-atzoatl.txt", GameId.Poe1);

        Assert.AreEqual(ItemCategory.Temple, item.Category, "copies as a misc map item but is not exchange currency");
        Assert.AreEqual(ItemRarity.Currency, item.Rarity);
        Assert.AreEqual("Chronicle of Atzoatl", item.BaseType);
        Assert.AreEqual(83, item.AreaLevel);
        Assert.AreEqual(0, item.Modifiers.Count, "the room quote is flavour text");

        var rooms = item.TempleRooms;
        Assert.AreEqual(12, rooms.Count);
        Assert.IsTrue(rooms.All(r => r.IsOpen), "the copy lists open rooms only");
        Assert.AreEqual(new TempleRoom("Lightning Workshop (Tier 1)", "Lightning Workshop", 1, true), rooms[0]);
        Assert.AreEqual(new TempleRoom("Doryani's Institute (Tier 3)", "Doryani's Institute", 3, true), rooms[10]);
        Assert.AreEqual(new TempleRoom("Apex of Atzoatl", "Apex of Atzoatl", null, true), rooms[11], "the boss room has no tier");
        Assert.AreSame(rooms, item.WithName(null).TempleRooms, "copies share the parsed rooms");
    }

    [TestMethod]
    public void ChronicleSplitsOpenAndObstructedRooms()
    {
        var item = Fixture.Parse("poe1/chronicle-of-atzoatl-obstructed.txt", GameId.Poe1);

        Assert.AreEqual(75, item.AreaLevel);
        Assert.IsTrue(item.IsCorrupted);
        CollectionAssert.AreEqual(
            new[] { "Apex of Atzoatl", "Locus of Corruption", "Hall of Offerings", "Banquet Hall" },
            item.TempleRooms.Where(r => r.IsOpen).Select(r => r.Name).ToArray());
        CollectionAssert.AreEqual(
            new[] { "Doryani's Institute", "Strongbox Chamber" },
            item.TempleRooms.Where(r => !r.IsOpen).Select(r => r.Name).ToArray());
    }

    [TestMethod]
    public void ClosedRoomsHeaderInItsOwnSectionIsObstructed()
    {
        const string text = "Item Class: Misc Map Items\nRarity: Currency\nChronicle of Atzoatl\n--------\nArea Level: 80\n--------\n"
                            + "Open Rooms:\nApex of Atzoatl\n--------\nClosed Rooms:\nTreasury (Tier 2)\n";
        Assert.IsTrue(new ItemTextParser().TryParse(text, GameId.Poe1, out var item, out var error), error);

        Assert.AreEqual(2, item!.TempleRooms.Count);
        Assert.AreEqual(new TempleRoom("Treasury (Tier 2)", "Treasury", 2, false), item.TempleRooms[1]);
        Assert.AreEqual(0, item.UnparsedLines.Count);
    }

    [TestMethod]
    public void OtherItemsHaveNoRooms()
    {
        var item = Fixture.Parse("poe1/forbidden-tome.txt", GameId.Poe1);

        Assert.AreEqual(0, item.TempleRooms.Count);
        Assert.AreEqual(ItemCategory.Fragment, ItemTextParser.DetectCategory("Misc Map Items", "Mercenary's Map", ItemRarity.Currency),
            "other misc map items stay exchange fragments");
    }

    [TestMethod]
    public void ChronicleIsATradeSearchedPoe1Item()
    {
        Assert.IsTrue(Games.Poe1.SupportedCategories.Contains(ItemCategory.Temple));
        Assert.IsFalse(Games.Poe1.BulkPricedCategories.Contains(ItemCategory.Temple), "every temple has its own rooms");
        Assert.IsFalse(Games.Poe2.SupportedCategories.Contains(ItemCategory.Temple));
    }

    [TestMethod]
    public void StatIndexResolvesRoomsByTheCopiedLine()
    {
        var stats = Stats();

        Assert.IsTrue(stats.TryResolveTempleRoom("Doryani's Institute (Tier 3)", out var gem));
        Assert.AreEqual("pseudo.pseudo_temple_gem_room_3", gem);
        Assert.IsTrue(stats.TryResolveTempleRoom("apex of atzoatl", out var apex), "case-insensitive");
        Assert.AreEqual("pseudo.pseudo_temple_apex", apex);
        Assert.IsFalse(stats.TryResolveTempleRoom("Doryani's Institute (Tier 2)", out _), "tiers are separate rooms");
        Assert.IsFalse(stats.TryResolveTempleRoom("Vaal Temple", out _), "logbook areas are not rooms");
    }

    [TestMethod]
    public void DefaultFiltersListOpenRoomsThenClosedOnesAndSearchTheValuableOpenRooms()
    {
        var (_, _, _, filters) = Build("poe1/chronicle-of-atzoatl-obstructed.txt");
        var rooms = filters.Where(f => f.Kind == FilterKind.TempleRoom).ToList();

        CollectionAssert.AreEqual(
            new[] { "Apex of Atzoatl", "Locus of Corruption", "Hall of Offerings", "Banquet Hall", "Doryani's Institute", "Strongbox Chamber" },
            rooms.Select(r => r.Label).ToArray());
        CollectionAssert.AreEqual(new bool?[] { true, true, true, true, false, false }, rooms.Select(r => r.BoolValue).ToArray());
        CollectionAssert.AreEqual(new int?[] { null, 3, 2, null, 3, 1 }, rooms.Select(r => r.Tier).ToArray());

        CollectionAssert.AreEqual(
            new[] { "Apex of Atzoatl", "Locus of Corruption" },
            rooms.Where(r => r.Enabled).Select(r => r.Label).ToArray(),
            "the boss room and valuable tier 3 rooms when open; an obstructed Doryani's is not searched by default");
        Assert.IsTrue(rooms.All(r => r.StatId is not null));

        var areaLevel = filters.Single(f => f.Kind == FilterKind.AreaLevel);
        Assert.IsTrue(areaLevel.Enabled);
        Assert.AreEqual(75d, areaLevel.Min);
        var corrupted = filters.Single(f => f.Kind == FilterKind.Corrupted);
        Assert.IsTrue(corrupted.Enabled);
        Assert.AreEqual(true, corrupted.BoolValue);
        Assert.IsFalse(filters.Any(f => f.Kind == FilterKind.ItemLevel));
    }

    [TestMethod]
    public void RoomsUnknownToTheTradeDataAreListedButNotSearched()
    {
        var (_, _, _, filters) = Build("poe1/chronicle-of-atzoatl.txt");
        var rooms = filters.Where(f => f.Kind == FilterKind.TempleRoom).ToList();

        Assert.AreEqual(12, rooms.Count, "every room is listed");
        var toxicGrove = rooms.Single(r => r.Label == "Toxic Grove");
        Assert.IsNull(toxicGrove.StatId);
        Assert.IsFalse(toxicGrove.Enabled);

        CollectionAssert.AreEqual(
            new[] { "Wealth of the Vaal", "Doryani's Institute", "Apex of Atzoatl" },
            rooms.Where(r => r.Enabled).Select(r => r.Label).ToArray());
        Assert.AreEqual(80d, filters.Single(f => f.Kind == FilterKind.AreaLevel).Min, "83 is searched from its 80 band");
    }

    [TestMethod]
    public void RoomsWithoutStatDataAreNeverSearched()
    {
        var item = Fixture.Parse("poe1/chronicle-of-atzoatl.txt", GameId.Poe1);
        var builder = new TradeQueryBuilder();
        var options = new TradeQueryOptions(Games.Poe1.FilterLayout);
        var filters = builder.CreateDefaultFilters(item, null, options);

        Assert.AreEqual(12, filters.Count(f => f.Kind == FilterKind.TempleRoom));
        Assert.IsFalse(filters.Any(f => f.Kind == FilterKind.TempleRoom && f.Enabled));
        Assert.AreEqual(0, StatFilters(builder.Build(item, filters, options)["query"]!).Count);
    }

    [TestMethod]
    public void QuerySearchesOpenRoomsAsOpenAndClosedRoomsInAnyState()
    {
        var (item, builder, options, filters) = Build("poe1/chronicle-of-atzoatl-obstructed.txt");
        filters.Single(f => f.Label == "Doryani's Institute").Enabled = true;

        var query = builder.Build(item, filters, options)["query"]!;

        Assert.AreEqual("Chronicle of Atzoatl", query["type"]!.GetValue<string>());
        var stats = StatFilters(query);
        CollectionAssert.AreEqual(
            new[] { "pseudo.pseudo_temple_apex", "pseudo.pseudo_temple_corruption_room_3", "pseudo.pseudo_temple_gem_room_3" },
            stats.Select(s => s!["id"]!.GetValue<string>()).ToArray());
        Assert.AreEqual(1L, stats[0]!["value"]!["option"]!.GetValue<long>(), "open rooms match open copies only");
        Assert.AreEqual(1L, stats[1]!["value"]!["option"]!.GetValue<long>());
        Assert.IsNull(stats[2]!["value"], "an obstructed room matches open or obstructed copies");

        var misc = query["filters"]!["misc_filters"]!["filters"]!;
        Assert.AreEqual(75d, misc["area_level"]!["min"]!.GetValue<double>());
        Assert.AreEqual("true", misc["corrupted"]!["option"]!.GetValue<string>());
    }

    [TestMethod]
    [DataRow(84, 84)]
    [DataRow(83, 80)]
    [DataRow(80, 80)]
    [DataRow(79, 78)]
    [DataRow(76, 75)]
    [DataRow(74, 73)]
    [DataRow(70, 68)]
    [DataRow(60, 60)]
    public void TempleAreaLevelIsSearchedFromItsBand(int areaLevel, int expected) =>
        Assert.AreEqual(expected, TradeQueryBuilder.TempleAreaLevelBand(areaLevel));

    [TestMethod]
    public void OverlayGroupsRoomsUnderTheirHeading()
    {
        XNamespace avalonia = "https://github.com/avaloniaui";
        XNamespace views = "using:ExileLens.App.Views";
        var view = XDocument.Load(Path.Combine(AppContext.BaseDirectory, "Views", "PriceCheckOverlayView.axaml"));

        var template = view.Descendants(views + "FilterRowTemplateSelector.TempleRoom").Single();
        Assert.IsTrue(template.Descendants(avalonia + "TextBlock").Any(t =>
                (string?)t.Attribute("Text") == "{Binding RoomGroupTitle}" && (string?)t.Attribute("IsVisible") == "{Binding HasRoomGroupTitle}"),
            "the first room of each group shows \"Open rooms\" / \"Closed rooms\"");
        Assert.IsTrue(template.Descendants(avalonia + "TextBlock").Any(t => (string?)t.Attribute("Classes.closed") == "{Binding IsClosedRoom}"),
            "obstructed rooms are dimmed");
        Assert.IsTrue(template.Descendants(avalonia + "CheckBox").Any(c => (string?)c.Attribute("IsEnabled") == "{Binding IsSearchable}"),
            "rooms unknown to the trade data cannot be ticked");
    }
}
