using ExileLens.Core.Items;
using ExileLens.Core.Trade;

namespace ExileLens.Application.Whispers;

/// <summary>One trade request shown as a toast.</summary>
public sealed class TradeRequestEntry(GameId game, TradeRequest request, DateTimeOffset received)
{
    public GameId Game { get; } = game;

    /// <summary>The latest whisper for this buyer and item (a repeat replaces it).</summary>
    public TradeRequest Request { get; internal set; } = request;

    public DateTimeOffset Received { get; internal set; } = received;

    /// <summary>The buyer entered the user's area after asking.</summary>
    public bool BuyerArrived { get; internal set; }

    /// <summary>How many times the buyer whispered for it.</summary>
    public int Count { get; internal set; } = 1;
}

/// <summary>
/// The open trade requests, newest first: a repeated whisper for the same item moves its request to the top instead
/// of adding another, requests expire after the configured minutes, and at most <see cref="MaxEntries"/> are kept.
/// Not thread-safe: used from the UI thread only.
/// </summary>
public sealed class TradeRequestQueue
{
    public const int MaxEntries = 6;

    private readonly List<TradeRequestEntry> _entries = new(MaxEntries + 1);

    public IReadOnlyList<TradeRequestEntry> Entries => _entries;

    /// <summary>
    /// Adds the request (or refreshes the same buyer's request for the same item and game) at the top. Returns the
    /// entry and the one dropped to stay within <see cref="MaxEntries"/>, if any.
    /// </summary>
    public (TradeRequestEntry Entry, TradeRequestEntry? Dropped) Add(GameId game, TradeRequest request, DateTimeOffset now)
    {
        var index = _entries.FindIndex(e => e.Game == game && Same(e.Request, request));
        TradeRequestEntry entry;
        if (index >= 0)
        {
            entry = _entries[index];
            _entries.RemoveAt(index);
            entry.Request = request;
            entry.Received = now;
            entry.Count++;
        }
        else
        {
            entry = new TradeRequestEntry(game, request, now);
        }

        _entries.Insert(0, entry);
        TradeRequestEntry? dropped = null;
        if (_entries.Count > MaxEntries)
        {
            dropped = _entries[^1];
            _entries.RemoveAt(_entries.Count - 1);
        }

        return (entry, dropped);
    }

    /// <summary>Marks the requests of a player who just entered the area; returns them.</summary>
    public IReadOnlyList<TradeRequestEntry> MarkArrived(GameId game, string player)
    {
        List<TradeRequestEntry>? marked = null;
        foreach (var e in _entries)
        {
            if (e.Game == game && !e.BuyerArrived && string.Equals(e.Request.Buyer, player, StringComparison.OrdinalIgnoreCase))
            {
                e.BuyerArrived = true;
                (marked ??= []).Add(e);
            }
        }

        return (IReadOnlyList<TradeRequestEntry>?)marked ?? [];
    }

    /// <summary>Drops requests older than <paramref name="maxAge"/>; returns them.</summary>
    public IReadOnlyList<TradeRequestEntry> Expire(DateTimeOffset now, TimeSpan maxAge)
    {
        List<TradeRequestEntry>? expired = null;
        for (var i = _entries.Count - 1; i >= 0; i--)
        {
            if (now - _entries[i].Received >= maxAge)
            {
                (expired ??= []).Add(_entries[i]);
                _entries.RemoveAt(i);
            }
        }

        return (IReadOnlyList<TradeRequestEntry>?)expired ?? [];
    }

    public bool Remove(TradeRequestEntry entry) => _entries.Remove(entry);

    /// <summary>Same buyer, same item and stash spot (a buyer may ask for two different items).</summary>
    private static bool Same(TradeRequest a, TradeRequest b) =>
        string.Equals(a.Buyer, b.Buyer, StringComparison.OrdinalIgnoreCase)
        && string.Equals(a.Item, b.Item, StringComparison.Ordinal)
        && a.Left == b.Left && a.Top == b.Top && a.StashTab == b.StashTab;
}
