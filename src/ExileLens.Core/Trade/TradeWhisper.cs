using System.Globalization;

namespace ExileLens.Core.Trade;

/// <summary>Kind of a game log line the whisper watcher reacts to.</summary>
public enum ClientLogEventKind
{
    /// <summary>"@From Name: text": a whisper received.</summary>
    WhisperFrom,

    /// <summary>": Name has joined the area.": a player entered the user's area (a buyer arriving at the hideout).</summary>
    JoinedArea,
}

/// <summary>A parsed Client.txt line. <see cref="Message"/> is the whisper text (empty for area joins).</summary>
public sealed record ClientLogEvent(ClientLogEventKind Kind, DateTimeOffset? At, string Player, string? Guild, string Message);

/// <summary>
/// An incoming trade request parsed from the trade site's whisper template. Single items carry a price, a stash tab and
/// a position; currency exchange (bulk) requests carry how many the buyer wants (<see cref="Quantity"/>) for what they
/// offer (<see cref="Amount"/> of <see cref="Currency"/>).
/// </summary>
public sealed record TradeRequest(
    string Buyer,
    string? Guild,
    string Item,
    decimal? Amount,
    string? Currency,
    string? League,
    string? StashTab,
    int? Left,
    int? Top,
    decimal? Quantity,
    bool IsBulk,
    string? Note,
    DateTimeOffset? At)
{
    /// <summary>"5 divine" / "for my 3 exalted"; null when the buyer named no price.</summary>
    public string? PriceText => Amount is { } a && Currency is { } c
        ? string.Concat(a.ToString("0.##", CultureInfo.InvariantCulture), " ", c)
        : null;

    /// <summary>"Tab "~price 5 div" · left 3, top 5"; null without a stash position.</summary>
    public string? LocationText => StashTab is null
        ? null
        : Left is { } l && Top is { } t
            ? string.Create(CultureInfo.InvariantCulture, $"Tab \"{StashTab}\" · left {l}, top {t}")
            : $"Tab \"{StashTab}\"";
}

/// <summary>
/// Reads the English Client.txt lines of both games without allocating for lines it ignores (the vast majority):
/// "2024/12/07 08:51:23 123456 cffb0734 [INFO Client 1234] @From &lt;GUILD&gt; Name: Hi, I would like to buy your …".
/// </summary>
public static class ClientLogParser
{
    private const string FromMarker = "] @From ";
    private const string SystemMarker = "] : ";
    private const string JoinedSuffix = " has joined the area.";

    /// <summary>Parses a whisper or area-join line; false for every other line.</summary>
    public static bool TryParse(ReadOnlySpan<char> line, out ClientLogEvent? logEvent)
    {
        logEvent = null;
        var from = line.IndexOf(FromMarker, StringComparison.Ordinal);
        if (from >= 0)
        {
            var rest = line[(from + FromMarker.Length)..];
            string? guild = null;
            if (rest.Length > 0 && rest[0] == '<')
            {
                var close = rest.IndexOf("> ", StringComparison.Ordinal);
                if (close < 0)
                {
                    return false;
                }

                guild = rest[1..close].ToString();
                rest = rest[(close + 2)..];
            }

            var colon = rest.IndexOf(": ", StringComparison.Ordinal);
            if (colon <= 0)
            {
                return false;
            }

            logEvent = new ClientLogEvent(ClientLogEventKind.WhisperFrom, Timestamp(line), rest[..colon].ToString(), guild, rest[(colon + 2)..].TrimEnd().ToString());
            return true;
        }

        var system = line.IndexOf(SystemMarker, StringComparison.Ordinal);
        if (system >= 0)
        {
            var text = line[(system + SystemMarker.Length)..].TrimEnd();
            if (text.EndsWith(JoinedSuffix, StringComparison.Ordinal) && text.Length > JoinedSuffix.Length)
            {
                var name = text[..^JoinedSuffix.Length];
                if (name.IndexOf(' ') < 0)
                {
                    logEvent = new ClientLogEvent(ClientLogEventKind.JoinedArea, Timestamp(line), name.ToString(), null, string.Empty);
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>"2024/12/07 08:51:23 …" → local time of the line; null when the line has no timestamp.</summary>
    internal static DateTimeOffset? Timestamp(ReadOnlySpan<char> line)
    {
        const int length = 19; // yyyy/MM/dd HH:mm:ss
        if (line.Length < length
            || !DateTime.TryParseExact(line[..length], "yyyy/MM/dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var local))
        {
            return null;
        }

        return new DateTimeOffset(local);
    }
}

/// <summary>Recognises the trade site's whisper templates (English) in a received whisper.</summary>
public static class TradeWhisperParser
{
    private static readonly string[] SinglePrefixes = ["Hi, I would like to buy your ", "Hi, I'd like to buy your "];
    private const string BulkPrefix = "Hi, I'd like to buy your ";
    private const string ListedFor = " listed for ";
    private const string StashTab = " (stash tab \"";
    private const string Position = "\"; position: left ";
    private const string TopPart = ", top ";
    private const string ForMy = " for my ";
    private const string In = " in ";

    /// <summary>A trade request when the whisper follows a trade site template; false for ordinary whispers.</summary>
    public static bool TryParse(ClientLogEvent whisper, out TradeRequest? request)
    {
        request = null;
        if (whisper.Kind != ClientLogEventKind.WhisperFrom)
        {
            return false;
        }

        var text = whisper.Message.AsSpan();
        return TryParseBulk(whisper, text, out request) || TryParseSingle(whisper, text, out request);
    }

    /// <summary>"Hi, I'd like to buy your 10 Chaos Orb for my 1 Divine Orb in Settlers." (+ optional note).</summary>
    private static bool TryParseBulk(ClientLogEvent whisper, ReadOnlySpan<char> text, out TradeRequest? request)
    {
        request = null;
        if (!text.StartsWith(BulkPrefix, StringComparison.Ordinal))
        {
            return false;
        }

        var body = text[BulkPrefix.Length..];
        var forMy = body.IndexOf(ForMy, StringComparison.Ordinal);
        if (forMy < 0 || body.IndexOf(ListedFor, StringComparison.Ordinal) >= 0 || !TrySplitAmount(body[..forMy], out var quantity, out var item))
        {
            return false;
        }

        var offer = body[(forMy + ForMy.Length)..];
        var inAt = offer.IndexOf(In, StringComparison.Ordinal);
        if (inAt < 0 || !TrySplitAmount(offer[..inAt], out var amount, out var currency))
        {
            return false;
        }

        var tail = offer[(inAt + In.Length)..];
        var end = tail.IndexOf('.');
        var league = (end >= 0 ? tail[..end] : tail).Trim();
        var note = end >= 0 ? Note(tail[(end + 1)..]) : null;
        request = new TradeRequest(whisper.Player, whisper.Guild, item.ToString(), amount, currency.ToString(), Nullable(league), null, null, null,
            quantity, true, note, whisper.At);
        return true;
    }

    /// <summary>
    /// "Hi, I would like to buy your Tabula Rasa listed for 5 chaos in Settlers (stash tab "~price 5 chaos"; position:
    /// left 3, top 5)" (+ optional note). Unpriced items omit " listed for …".
    /// </summary>
    private static bool TryParseSingle(ClientLogEvent whisper, ReadOnlySpan<char> text, out TradeRequest? request)
    {
        request = null;
        var body = ReadOnlySpan<char>.Empty;
        foreach (var prefix in SinglePrefixes)
        {
            if (text.StartsWith(prefix, StringComparison.Ordinal))
            {
                body = text[prefix.Length..];
                break;
            }
        }

        if (body.IsEmpty)
        {
            return false;
        }

        // The stash part is last and fixed: cut it off first, so item and league names can hold anything.
        ReadOnlySpan<char> head = body;
        string? tab = null;
        int? left = null, top = null;
        string? note = null;
        var stash = body.LastIndexOf(StashTab, StringComparison.Ordinal);
        if (stash >= 0)
        {
            head = body[..stash];
            var stashPart = body[(stash + StashTab.Length)..];
            var position = stashPart.IndexOf(Position, StringComparison.Ordinal);
            var close = stashPart.IndexOf(')');
            if (position >= 0)
            {
                tab = stashPart[..position].ToString();
                var coords = stashPart[(position + Position.Length)..];
                var topAt = coords.IndexOf(TopPart, StringComparison.Ordinal);
                var closeAt = coords.IndexOf(')');
                if (topAt > 0 && closeAt > topAt
                    && int.TryParse(coords[..topAt], NumberStyles.Integer, CultureInfo.InvariantCulture, out var l)
                    && int.TryParse(coords[(topAt + TopPart.Length)..closeAt], NumberStyles.Integer, CultureInfo.InvariantCulture, out var t))
                {
                    left = l;
                    top = t;
                    note = Note(coords[(closeAt + 1)..]);
                }
            }
            else if (close >= 0)
            {
                tab = stashPart[..close].TrimEnd('"').ToString();
                note = Note(stashPart[(close + 1)..]);
            }
        }
        else
        {
            head = head.TrimEnd('.');
        }

        string item;
        decimal? amount = null;
        string? currency = null;
        ReadOnlySpan<char> league;
        var listed = head.IndexOf(ListedFor, StringComparison.Ordinal);
        if (listed >= 0)
        {
            item = head[..listed].ToString();
            var price = head[(listed + ListedFor.Length)..];
            var inAt = price.IndexOf(In, StringComparison.Ordinal);
            if (inAt < 0 || !TrySplitAmount(price[..inAt], out var a, out var c))
            {
                return false;
            }

            amount = a;
            currency = c.ToString();
            league = price[(inAt + In.Length)..];
        }
        else
        {
            var inAt = head.LastIndexOf(In, StringComparison.Ordinal);
            if (inAt <= 0)
            {
                return false;
            }

            item = head[..inAt].ToString();
            league = head[(inAt + In.Length)..];
        }

        request = new TradeRequest(whisper.Player, whisper.Guild, item, amount, currency, Nullable(league.Trim()), tab, left, top, null, false, note, whisper.At);
        return true;
    }

    /// <summary>"5 chaos" / "1.5 divine" / "10 Chaos Orb" → (amount, rest).</summary>
    private static bool TrySplitAmount(ReadOnlySpan<char> text, out decimal amount, out ReadOnlySpan<char> rest)
    {
        rest = default;
        amount = 0;
        text = text.Trim();
        var space = text.IndexOf(' ');
        if (space <= 0 || !decimal.TryParse(text[..space], NumberStyles.Number, CultureInfo.InvariantCulture, out amount))
        {
            return false;
        }

        rest = text[(space + 1)..].Trim();
        return !rest.IsEmpty;
    }

    private static string? Nullable(ReadOnlySpan<char> text) => text.IsEmpty ? null : text.ToString();

    /// <summary>Free text the buyer added after the template; null when there is none.</summary>
    private static string? Note(ReadOnlySpan<char> text)
    {
        text = text.Trim();
        return text.IsEmpty ? null : text.ToString();
    }
}
