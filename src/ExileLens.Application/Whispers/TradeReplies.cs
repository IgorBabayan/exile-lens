using ExileLens.Application.Settings;
using ExileLens.Core.Trade;

namespace ExileLens.Application.Whispers;

/// <summary>Reply buttons of a trade request toast.</summary>
public enum TradeReply
{
    Invite,
    Trade,
    Kick,
    Thanks,
    Sold,
    Busy,
}

/// <summary>Chat commands sent for each reply: party and trade slash commands, or a whisper with the user's message.</summary>
public static class TradeReplies
{
    /// <summary>The chat text for <paramref name="reply"/>; null when the buyer's name cannot be used in a command.</summary>
    public static string? Build(TradeReply reply, TradeRequest request, WhisperSettings settings)
    {
        var buyer = request.Buyer.Trim();
        if (!IsCharacterName(buyer))
        {
            return null;
        }

        return reply switch
        {
            TradeReply.Invite => "/invite " + buyer,
            TradeReply.Trade => "/tradewith " + buyer,
            TradeReply.Kick => "/kick " + buyer,
            TradeReply.Thanks => Whisper(buyer, settings.ThanksMessage, WhisperSettings.DefaultThanksMessage),
            TradeReply.Sold => Whisper(buyer, settings.SoldMessage, WhisperSettings.DefaultSoldMessage),
            _ => Whisper(buyer, settings.BusyMessage, WhisperSettings.DefaultBusyMessage),
        };
    }

    /// <summary>"Thanks" and "Sold" end the request: its toast is dismissed after sending.</summary>
    public static bool Concludes(TradeReply reply) => reply is TradeReply.Thanks or TradeReply.Sold;

    private static string Whisper(string buyer, string? message, string fallback) =>
        string.Concat("@", buyer, " ", string.IsNullOrWhiteSpace(message) ? fallback : message.Trim());

    /// <summary>
    /// Character names are letters (accented ones included), digits and underscores: anything else (spaces, a newline)
    /// would let a crafted whisper smuggle extra text into the command.
    /// </summary>
    internal static bool IsCharacterName(string name)
    {
        if (name.Length is 0 or > 64)
        {
            return false;
        }

        foreach (var c in name)
        {
            if (!(char.IsLetterOrDigit(c) || c == '_'))
            {
                return false;
            }
        }

        return true;
    }
}
