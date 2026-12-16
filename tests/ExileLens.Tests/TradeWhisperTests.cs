using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using ExileLens.Application.Settings;
using ExileLens.Application.Storage;
using ExileLens.Application.Whispers;
using ExileLens.Core.Items;
using ExileLens.Core.Trade;
using Microsoft.Extensions.Logging.Abstractions;

namespace ExileLens.Tests;

/// <summary>Trade whispers read from Client.txt: parsing, following the log, replies and the toast list.</summary>
[TestClass]
public sealed class TradeWhisperTests
{
    private static readonly XNamespace Avalonia = "https://github.com/avaloniaui";

    private const string Prefix = "2026/12/07 08:51:23 123456789 cffb0734 [INFO Client 1234] ";

    private static TradeRequest Request(string message, string buyer = "BuyerName")
    {
        Assert.IsTrue(ClientLogParser.TryParse(Prefix + "@From " + buyer + ": " + message, out var e));
        Assert.IsTrue(TradeWhisperParser.TryParse(e!, out var request), message);
        return request!;
    }

    // ---------- Client.txt lines ----------

    [TestMethod]
    public void WhisperLineGivesPlayerGuildMessageAndTime()
    {
        Assert.IsTrue(ClientLogParser.TryParse(Prefix + "@From <GGG> Some_Player: hello there", out var e));

        Assert.AreEqual(ClientLogEventKind.WhisperFrom, e!.Kind);
        Assert.AreEqual("Some_Player", e.Player);
        Assert.AreEqual("GGG", e.Guild);
        Assert.AreEqual("hello there", e.Message);
        Assert.AreEqual(new DateTime(2026, 12, 7, 8, 51, 23), e.At!.Value.DateTime);
    }

    [TestMethod]
    public void AreaJoinIsRecognised()
    {
        Assert.IsTrue(ClientLogParser.TryParse(Prefix + ": BuyerName has joined the area.", out var e));

        Assert.AreEqual(ClientLogEventKind.JoinedArea, e!.Kind);
        Assert.AreEqual("BuyerName", e.Player);
    }

    [TestMethod]
    [DataRow("@To BuyerName: sold")]
    [DataRow("#Global_Guy: @From fake: Hi, I would like to buy your x")]
    [DataRow(": BuyerName has left the area.")]
    [DataRow(": AFK mode is now ON. Autoreply \"This player is AFK.\"")]
    [DataRow("Connecting to instance server at 1.2.3.4:6112")]
    public void OtherLinesAreIgnored(string text) =>
        Assert.IsFalse(ClientLogParser.TryParse(Prefix + text, out _));

    // ---------- Trade site templates ----------

    [TestMethod]
    public void Poe1SingleItemRequest()
    {
        var r = Request("Hi, I would like to buy your Tabula Rasa Simple Robe listed for 5 chaos in Settlers (stash tab \"~price 5 chaos\"; position: left 3, top 5)");

        Assert.AreEqual("BuyerName", r.Buyer);
        Assert.AreEqual("Tabula Rasa Simple Robe", r.Item);
        Assert.AreEqual(5m, r.Amount);
        Assert.AreEqual("chaos", r.Currency);
        Assert.AreEqual("Settlers", r.League);
        Assert.AreEqual("~price 5 chaos", r.StashTab);
        Assert.AreEqual(3, r.Left);
        Assert.AreEqual(5, r.Top);
        Assert.IsFalse(r.IsBulk);
        Assert.IsNull(r.Note);
        Assert.AreEqual("5 chaos", r.PriceText);
        Assert.AreEqual("Tab \"~price 5 chaos\" · left 3, top 5", r.LocationText);
    }

    [TestMethod]
    public void Poe2RequestWithLeagueSpacesDecimalPriceAndNote()
    {
        var r = Request("Hi, I would like to buy your Doom Circle, Gold Ring listed for 1.5 divine in Hardcore Dawn of the Hunt (stash tab \"Sale\"; position: left 11, top 2) can you do 1?");

        Assert.AreEqual("Doom Circle, Gold Ring", r.Item);
        Assert.AreEqual(1.5m, r.Amount);
        Assert.AreEqual("divine", r.Currency);
        Assert.AreEqual("Hardcore Dawn of the Hunt", r.League);
        Assert.AreEqual(11, r.Left);
        Assert.AreEqual("can you do 1?", r.Note);
    }

    [TestMethod]
    public void UnpricedItemKeepsTheLastInForTheLeague()
    {
        var r = Request("Hi, I would like to buy your Watcher's Eye in Prismatic Jewel in Settlers (stash tab \"dump\"; position: left 1, top 1)");

        Assert.AreEqual("Watcher's Eye in Prismatic Jewel", r.Item);
        Assert.AreEqual("Settlers", r.League);
        Assert.IsNull(r.Amount);
        Assert.IsNull(r.PriceText);
    }

    [TestMethod]
    public void BulkExchangeRequest()
    {
        var r = Request("Hi, I'd like to buy your 10 Chaos Orb for my 1 Divine Orb in Settlers. quick pls");

        Assert.IsTrue(r.IsBulk);
        Assert.AreEqual("Chaos Orb", r.Item);
        Assert.AreEqual(10m, r.Quantity);
        Assert.AreEqual(1m, r.Amount);
        Assert.AreEqual("Divine Orb", r.Currency);
        Assert.AreEqual("Settlers", r.League);
        Assert.AreEqual("quick pls", r.Note);
        Assert.IsNull(r.LocationText);
    }

    [TestMethod]
    [DataRow("hi, still selling?")]
    [DataRow("Hi, I would like to buy your")]
    [DataRow("Hi, I would like to buy your thing listed for lots of chaos in Settlers")]
    public void OrdinaryWhispersAreNotTradeRequests(string message)
    {
        Assert.IsTrue(ClientLogParser.TryParse(Prefix + "@From Someone: " + message, out var e));
        Assert.IsFalse(TradeWhisperParser.TryParse(e!, out _));
    }

    // ---------- Following the log ----------

    [TestMethod]
    public void TailStartsAtTheEndAndReturnsOnlyNewCompleteLines()
    {
        using var dir = new TempPaths();
        var path = Path.Combine(dir.DataDirectory, "Client.txt");
        File.WriteAllText(path, "old line 1\r\nold line 2\r\n");
        using var tail = new ClientLogTail(path);
        var lines = new List<string>();

        Assert.IsTrue(tail.ReadNewLines(lines));
        Assert.AreEqual(0, lines.Count, "history is not news");

        Append(path, "new 1\r\nnew 2 start");
        tail.ReadNewLines(lines);
        CollectionAssert.AreEqual(new[] { "new 1" }, lines, "a half-written line waits");

        lines.Clear();
        Append(path, " and end\r");
        tail.ReadNewLines(lines);
        Append(path, "\nnext ü\r\n");
        tail.ReadNewLines(lines);
        CollectionAssert.AreEqual(new[] { "new 2 start and end", "next ü" }, lines, "a CRLF split across writes and UTF-8 text");
    }

    [TestMethod]
    public void TailFollowsAClearedLogFromItsStartAndSkipsFilteredLines()
    {
        using var dir = new TempPaths();
        var path = Path.Combine(dir.DataDirectory, "Client.txt");
        File.WriteAllText(path, new string('x', 200) + "\n");
        using var tail = new ClientLogTail(path);
        var lines = new List<string>();
        tail.ReadNewLines(lines);

        File.WriteAllText(path, "keep me\nskip me\n");
        tail.ReadNewLines(lines, static l => l.StartsWith("keep", StringComparison.Ordinal));

        CollectionAssert.AreEqual(new[] { "keep me" }, lines);
    }

    [TestMethod]
    public void MissingLogIsReportedUntilItAppears()
    {
        using var dir = new TempPaths();
        var path = Path.Combine(dir.DataDirectory, "Client.txt");
        using var tail = new ClientLogTail(path);
        var lines = new List<string>();

        Assert.IsFalse(tail.ReadNewLines(lines));
        Assert.IsFalse(tail.IsOpen);

        File.WriteAllText(path, "first\n");
        Assert.IsTrue(tail.ReadNewLines(lines));
        Assert.IsTrue(tail.IsOpen);
        Append(path, "second\n");
        tail.ReadNewLines(lines);
        CollectionAssert.AreEqual(new[] { "second" }, lines);
    }

    private static void Append(string path, string text)
    {
        using var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
        var bytes = Encoding.UTF8.GetBytes(text);
        stream.Write(bytes);
    }

    // ---------- Finding Client.txt ----------

    [TestMethod]
    public void DefaultLocationsCoverStandaloneSteamAndLinux()
    {
        var poe2 = ClientLogLocator.DefaultCandidates(GameId.Poe2, @"C:\Program Files (x86)", "/home/igor");

        Assert.IsTrue(poe2.Contains(Path.Combine(@"C:\Program Files (x86)", "Grinding Gear Games", "Path of Exile 2", "logs", "Client.txt")));
        Assert.IsTrue(poe2.Contains(Path.Combine(@"C:\Program Files (x86)", "Steam", "steamapps", "common", "Path of Exile 2", "logs", "Client.txt")));
        Assert.IsTrue(poe2.Contains(Path.Combine("/home/igor", ".local", "share", "Steam", "steamapps", "common", "Path of Exile 2", "logs", "Client.txt")));
        Assert.AreEqual(4, poe2.Count, "every extra candidate is another file probe");
        Assert.IsTrue(ClientLogLocator.DefaultCandidates(GameId.Poe1, null, "/home/igor").All(p => p.Contains("Path of Exile" + Path.DirectorySeparatorChar, StringComparison.Ordinal)));
    }

    [TestMethod]
    public void ConfiguredPathWinsAndAFolderMeansItsLogsFile()
    {
        using var dir = new TempPaths();
        var locator = new ClientLogLocator(new FakeProbe(null));

        Assert.AreEqual("/somewhere/Client.txt", locator.Resolve(GameId.Poe1, "  \"/somewhere/Client.txt\" "));
        Assert.AreEqual(ClientLogLocator.InFolder(dir.DataDirectory), locator.Resolve(GameId.Poe1, dir.DataDirectory));
    }

    [TestMethod]
    public void RunningGameFolderComesBeforeTheUsualFolders()
    {
        var game = Path.Combine(Path.GetTempPath(), "poe-install");
        var log = ClientLogLocator.InFolder(game);
        var locator = new ClientLogLocator(new FakeProbe(game));

        Assert.AreEqual(log, locator.Resolve(GameId.Poe2, null, p => true));
        Assert.IsNull(new ClientLogLocator(new FakeProbe(null)).Resolve(GameId.Poe2, null, _ => false));
    }

    private sealed class FakeProbe(string? directory) : IGameInstallProbe
    {
        public string? FindRunningGameDirectory(GameId game) => directory;
    }

    // ---------- Replies ----------

    [TestMethod]
    public void RepliesAreChatCommandsForTheBuyer()
    {
        var r = Request("Hi, I would like to buy your Ring listed for 5 chaos in Settlers (stash tab \"a\"; position: left 1, top 1)", "Ébène_Buyer");
        var s = new WhisperSettings { ThanksMessage = " thx! ", SoldMessage = "" };

        Assert.AreEqual("/invite Ébène_Buyer", TradeReplies.Build(TradeReply.Invite, r, s));
        Assert.AreEqual("/tradewith Ébène_Buyer", TradeReplies.Build(TradeReply.Trade, r, s));
        Assert.AreEqual("/kick Ébène_Buyer", TradeReplies.Build(TradeReply.Kick, r, s));
        Assert.AreEqual("@Ébène_Buyer thx!", TradeReplies.Build(TradeReply.Thanks, r, s));
        Assert.AreEqual("@Ébène_Buyer " + WhisperSettings.DefaultSoldMessage, TradeReplies.Build(TradeReply.Sold, r, s), "an empty message falls back");
        Assert.AreEqual("@Ébène_Buyer " + WhisperSettings.DefaultBusyMessage, TradeReplies.Build(TradeReply.Busy, r, s));
        Assert.IsTrue(TradeReplies.Concludes(TradeReply.Thanks));
        Assert.IsTrue(TradeReplies.Concludes(TradeReply.Sold));
        Assert.IsFalse(TradeReplies.Concludes(TradeReply.Invite));
    }

    [TestMethod]
    [DataRow("Two Words")]
    [DataRow("evil\n/exit")]
    [DataRow("")]
    public void NamesThatCouldInjectTextGetNoCommand(string buyer)
    {
        var r = new TradeRequest(buyer, null, "Ring", 5, "chaos", "Settlers", null, null, null, null, false, null, null);

        Assert.IsNull(TradeReplies.Build(TradeReply.Invite, r, new WhisperSettings()));
    }

    // ---------- Toast list ----------

    private static TradeRequest Simple(string buyer, string item, int left = 1) =>
        new(buyer, null, item, 5, "chaos", "Settlers", "tab", left, 1, null, false, null, null);

    [TestMethod]
    public void RepeatWhisperMovesItsRequestToTheTop()
    {
        var queue = new TradeRequestQueue();
        var t0 = DateTimeOffset.UnixEpoch;
        var (first, _) = queue.Add(GameId.Poe1, Simple("A", "Ring"), t0);
        queue.Add(GameId.Poe1, Simple("B", "Belt"), t0.AddSeconds(1));

        var (again, dropped) = queue.Add(GameId.Poe1, Simple("a", "Ring"), t0.AddSeconds(2));

        Assert.AreSame(first, again);
        Assert.IsNull(dropped);
        Assert.AreEqual(2, queue.Entries.Count);
        Assert.AreSame(first, queue.Entries[0]);
        Assert.AreEqual(2, first.Count);
        Assert.AreEqual(t0.AddSeconds(2), first.Received);
        var (other, _) = queue.Add(GameId.Poe1, Simple("A", "Ring", left: 7), t0.AddSeconds(3));
        Assert.AreNotSame(first, other, "another stash spot is another item");
        Assert.AreEqual(3, queue.Entries.Count);
    }

    [TestMethod]
    public void QueueKeepsTheNewestRequests()
    {
        var queue = new TradeRequestQueue();
        TradeRequestEntry? dropped = null;
        for (var i = 0; i <= TradeRequestQueue.MaxEntries; i++)
        {
            (_, dropped) = queue.Add(GameId.Poe1, Simple("Buyer" + i, "Item"), DateTimeOffset.UnixEpoch.AddSeconds(i));
        }

        Assert.AreEqual(TradeRequestQueue.MaxEntries, queue.Entries.Count);
        Assert.AreEqual("Buyer0", dropped!.Request.Buyer);
        Assert.AreEqual("Buyer" + TradeRequestQueue.MaxEntries, queue.Entries[0].Request.Buyer);
    }

    [TestMethod]
    public void ArrivalMarksTheBuyersRequestsInThatGame()
    {
        var queue = new TradeRequestQueue();
        var t = DateTimeOffset.UnixEpoch;
        var (poe1, _) = queue.Add(GameId.Poe1, Simple("Buyer", "Ring"), t);
        var (poe2, _) = queue.Add(GameId.Poe2, Simple("Buyer", "Ring"), t);

        var marked = queue.MarkArrived(GameId.Poe1, "buyer");

        Assert.AreSame(poe1, marked.Single());
        Assert.IsTrue(poe1.BuyerArrived);
        Assert.IsFalse(poe2.BuyerArrived);
        Assert.AreEqual(0, queue.MarkArrived(GameId.Poe1, "Buyer").Count, "already marked");
    }

    [TestMethod]
    public void OldRequestsExpire()
    {
        var queue = new TradeRequestQueue();
        var t = DateTimeOffset.UnixEpoch;
        var (old, _) = queue.Add(GameId.Poe1, Simple("Old", "Ring"), t);
        var (fresh, _) = queue.Add(GameId.Poe1, Simple("New", "Ring"), t.AddMinutes(8));

        var expired = queue.Expire(t.AddMinutes(10), TimeSpan.FromMinutes(10));

        Assert.AreSame(old, expired.Single());
        Assert.AreSame(fresh, queue.Entries.Single());
        Assert.IsTrue(queue.Remove(fresh));
        Assert.AreEqual(0, queue.Entries.Count);
    }

    // ---------- The watcher ----------

    [TestMethod]
    public async Task WatcherRaisesRequestsAndArrivalsFromTheConfiguredLog()
    {
        using var paths = new TempPaths();
        var log = Path.Combine(paths.DataDirectory, "Client.txt");
        File.WriteAllText(log, Prefix + "@From Old: Hi, I'd like to buy your 1 Chaos Orb for my 1 Divine Orb in Settlers.\n");
        var settings = new SettingsService(paths, NullLogger<SettingsService>.Instance);
        await settings.LoadAsync();
        settings.Update(s => s.Whispers.Poe1LogPath = log);
        var time = new ManualTimeProvider(DateTimeOffset.UnixEpoch);
        using var service = new TradeWhisperService(settings, new ClientLogLocator(new FakeProbe(null)), Games.Registry, time, NullLogger<TradeWhisperService>.Instance);
        var requests = new List<TradeRequestEventArgs>();
        var joined = new List<PlayerJoinedEventArgs>();
        service.RequestReceived += (_, e) => requests.Add(e);
        service.PlayerJoined += (_, e) => joined.Add(e);

        service.Poll();
        Assert.AreEqual(log, service.WatchedPath(GameId.Poe1));
        Assert.AreEqual(0, requests.Count, "whispers already in the log are history");

        Append(log, Prefix + "@From Buyer: Hi, I would like to buy your Ring listed for 5 chaos in Settlers (stash tab \"a\"; position: left 1, top 1)\r\n");
        Append(log, Prefix + "@From Friend: brb\r\n");
        Append(log, Prefix + ": Buyer has joined the area.\r\n");
        service.Poll();

        Assert.AreEqual(GameId.Poe1, requests.Single().Game);
        Assert.AreEqual("Ring", requests.Single().Request.Item);
        Assert.AreEqual("Buyer", joined.Single().Player);

        settings.Update(s => s.Whispers.Enabled = false);
        Append(log, Prefix + "@From Buyer2: Hi, I would like to buy your Belt listed for 1 chaos in Settlers (stash tab \"a\"; position: left 2, top 1)\r\n");
        service.Poll();
        Assert.AreEqual(1, requests.Count, "off: nothing is read");
        Assert.IsNull(service.WatchedPath(GameId.Poe1));
    }

    [TestMethod]
    public async Task WatcherLooksForAMissingLogAgainLater()
    {
        using var paths = new TempPaths();
        var settings = new SettingsService(paths, NullLogger<SettingsService>.Instance);
        await settings.LoadAsync();
        var time = new ManualTimeProvider(DateTimeOffset.UnixEpoch);
        var probe = new CountingProbe();
        using var service = new TradeWhisperService(settings, new ClientLogLocator(probe), Games.Registry, time, NullLogger<TradeWhisperService>.Instance);

        service.Poll();
        var lookups = probe.Calls;
        service.Poll();
        Assert.AreEqual(lookups, probe.Calls, "processes are not probed on every poll");

        time.Advance(TradeWhisperService.RetryInterval);
        service.Poll();
        Assert.IsTrue(probe.Calls > lookups);
    }

    private sealed class CountingProbe : IGameInstallProbe
    {
        public int Calls { get; private set; }

        public string? FindRunningGameDirectory(GameId game)
        {
            Calls++;
            return null;
        }
    }

    // ---------- Settings and view ----------

    [TestMethod]
    public void SettingsDefaultsAndRoundTrip()
    {
        var settings = JsonSerializer.Deserialize("""{ "schemaVersion": 2 }""", AppJsonContext.Default.AppSettings)!;
        Assert.IsTrue(settings.Whispers.Enabled);
        Assert.IsNull(settings.Whispers.LogPathFor(GameId.Poe2));
        Assert.AreEqual(WhisperSettings.DefaultExpireMinutes, settings.Whispers.ExpireMinutes);

        settings.Whispers.Poe2LogPath = @"D:\Games\Path of Exile 2\logs\Client.txt";
        settings.Whispers.ThanksMessage = "ty";
        var back = JsonSerializer.Deserialize(JsonSerializer.Serialize(settings, AppJsonContext.Default.AppSettings), AppJsonContext.Default.AppSettings)!;
        Assert.AreEqual(@"D:\Games\Path of Exile 2\logs\Client.txt", back.Whispers.LogPathFor(GameId.Poe2));
        Assert.AreEqual("ty", back.Whispers.ThanksMessage);
    }

    [TestMethod]
    public void ToastOffersEveryReply()
    {
        var view = XDocument.Load(Path.Combine(AppContext.BaseDirectory, "Views", "TradeToastWindow.axaml"));

        var commands = view.Descendants(Avalonia + "Button").Select(b => (string?)b.Attribute("Command")).ToHashSet();
        foreach (var name in new[] { "Invite", "Trade", "Kick", "Thanks", "Sold", "Busy", "Dismiss", "DismissAll" })
        {
            Assert.IsTrue(commands.Contains("{Binding " + name + "Command}"), name);
        }

        var window = view.Root!;
        Assert.AreEqual("False", (string?)window.Attribute("ShowActivated"), "showing a request never takes focus from the game");
        Assert.AreEqual("True", (string?)window.Attribute("Topmost"));
    }
}
