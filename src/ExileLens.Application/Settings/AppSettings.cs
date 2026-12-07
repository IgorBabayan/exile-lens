using ExileLens.Core.Items;
using ExileLens.Core.Trade;

namespace ExileLens.Application.Settings;

public enum ThemeMode
{
    System,
    Light,
    Dark,
}

public enum OverlayPlacement
{
    NearCursor,
    LeftOfGame,
    RightOfGame,
    CenterOfGame,
}

public enum GameSelection
{
    Auto,
    Poe1,
    Poe2,
}

public sealed class AppSettings
{
    public const int CurrentSchemaVersion = 2;

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;
    public GeneralSettings General { get; set; } = new();
    public AppearanceSettings Appearance { get; set; } = new();
    public TradeSettings Trade { get; set; } = new();
    public MapSettings Maps { get; set; } = new();
    public RewardSettings Rewards { get; set; } = new();
    public HistorySettings History { get; set; } = new();
    public ChatSettings Chat { get; set; } = new();
    public ReportingSettings Reporting { get; set; } = new();
    public WhisperSettings Whispers { get; set; } = new();
    public GameSettings Poe1 { get; set; } = GameSettings.CreateDefault(GameId.Poe1);
    public GameSettings Poe2 { get; set; } = GameSettings.CreateDefault(GameId.Poe2);

    public GameSettings For(GameId game) => game == GameId.Poe1 ? Poe1 : Poe2;
}

public sealed class GeneralSettings
{
    public GameSelection Game { get; set; } = GameSelection.Auto;
    public GameId PreferredGame { get; set; } = GameId.Poe2;

    /// <summary>Site the wiki lookup shortcut opens.</summary>
    public ItemReferenceSite ReferenceSite { get; set; } = ItemReferenceSite.Wiki;
    public bool StartWithSystem { get; set; }
    public bool StartMinimized { get; set; }
    public bool MinimizeToTray { get; set; } = true;
    public bool CloseToTray { get; set; } = true;
    public string Language { get; set; } = "en";
    public bool PriceCheckEnabled { get; set; } = true;
    public bool MapCheckEnabled { get; set; } = true;
    public bool CheckForUpdates { get; set; } = true;

    /// <summary>Use the advanced item copy (Ctrl+Alt+C) so affix headers are available for exact affix counts.</summary>
    public bool UseAdvancedCopy { get; set; } = true;
}

public sealed class AppearanceSettings
{
    public ThemeMode Theme { get; set; } = ThemeMode.System;
    public string AccentColor { get; set; } = "#C96442";
    public double FontSize { get; set; } = 13;
    public double OverlayScale { get; set; } = 1.0;
    public double OverlayOpacity { get; set; } = 0.98;
    public bool AnimationsEnabled { get; set; } = true;
    public OverlayPlacement OverlayPlacement { get; set; } = OverlayPlacement.NearCursor;
    public bool CloseOverlayOnClickOutside { get; set; } = true;

    /// <summary>Close the overlay with a right mouse click on it (text fields keep their copy/paste menu).</summary>
    public bool CloseOverlayOnRightClick { get; set; } = true;

    public bool CloseOverlayOnGameFocusLoss { get; set; }

    /// <summary>
    /// Whether a right click that ended on the overlay should close it. Right clicks on text inputs are left alone
    /// so their copy/paste context menu keeps working. Explicit, like Escape, so it also closes a pinned overlay.
    /// </summary>
    public bool ShouldCloseOnRightClick(bool overTextInput) => CloseOverlayOnRightClick && !overTextInput;

    /// <summary>Price-check color of explicit prefixes (needs the advanced item copy). Tuned for dark surfaces.</summary>
    public string PrefixColor { get; set; } = DefaultPrefixColor;

    /// <summary>Price-check color of explicit suffixes (needs the advanced item copy). Tuned for dark surfaces.</summary>
    public string SuffixColor { get; set; } = DefaultSuffixColor;

    public const string DefaultPrefixColor = "#8888FF";
    public const string DefaultSuffixColor = "#6FC8E0";
}

public sealed class TradeSettings
{
    public int MaxListings { get; set; } = 20;
    public int CacheMinutes { get; set; } = 5;
    public bool AutoSearch { get; set; } = true;

    /// <summary>
    /// Seconds the overlay waits before its first automatic trade search; 0 searches at once. Closing the overlay or
    /// checking another item during the wait sends nothing, so glancing at items does not spend the trade rate limit.
    /// </summary>
    public double AutoSearchDelaySeconds { get; set; } = DefaultAutoSearchDelaySeconds;

    public const double DefaultAutoSearchDelaySeconds = 3;
    public const double MaxAutoSearchDelaySeconds = 10;

    public decimal MinimumTradeValue { get; set; } = 1m;
    public double ModifierMinPercent { get; set; } = 90;
    public bool EnableModifiersByDefault { get; set; } = true;
    public TradeListingStatus ListingStatus { get; set; } = TradeListingStatus.InstantBuyout;

    /// <summary>Buyout currency of the trade search (<see cref="TradePriceCurrency.Key"/>); "any" leaves it unrestricted.</summary>
    public string PriceCurrency { get; set; } = TradePriceCurrencies.AnyKey;

    /// <summary>Show currency art instead of currency names next to prices in the price-check overlay.</summary>
    public bool ShowCurrencyIcons { get; set; }
    public string MarketDataProvider { get; set; } = "poe.ninja";

    /// <summary>Optional base URL of a self-hosted caching proxy for poe.ninja (recommended by poe.ninja for desktop clients).</summary>
    public string? NinjaBaseUrl { get; set; }
}

public sealed class MapSettings
{
    public string SafeColor { get; set; } = "#4CAF76";
    public string WarningColor { get; set; } = "#D8AE46";
    public string DangerousColor { get; set; } = "#E05A5A";
    public string UnclassifiedColor { get; set; } = "#8B8B8B";
    public bool SortByDanger { get; set; } = true;
}

public sealed class RewardSettings
{
    public bool DisenchantEnabled { get; set; } = true;
    public bool SalvageEnabled { get; set; } = true;
    public bool ShowComparison { get; set; } = true;
    public bool ShowSuggestedAction { get; set; } = true;

    /// <summary>Valuation currency name; empty uses the game's default (Exalted Orb / Chaos Orb).</summary>
    public string? ValuationCurrency { get; set; }
}

public sealed class HistorySettings
{
    public int MaxPriceChecks { get; set; } = 200;
    public int MaxMapChecks { get; set; } = 200;
}

public sealed class ReportingSettings
{
    /// <summary>
    /// Built-in report endpoint: FormSubmit's AJAX API, which mails each JSON post to the maintainer. After the address
    /// is confirmed, FormSubmit offers a random alias that can replace the address in this URL.
    /// </summary>
    public const string DefaultEndpointUrl = "https://formsubmit.co/ajax/ihor.babayan@proton.me";

    /// <summary>Opt-in: report price checks that failed (market unavailable) or found no listings, with the item text.</summary>
    public bool SendFailedPriceChecks { get; set; }

    /// <summary>Optional HTTPS endpoint overriding <see cref="DefaultEndpointUrl"/> (hand-edited settings file only).</summary>
    public string? EndpointUrl { get; set; }

    /// <summary>The endpoint reports go to; null when the configured URL is not an absolute HTTPS URL.</summary>
    public Uri? ResolveEndpoint()
    {
        var url = string.IsNullOrWhiteSpace(EndpointUrl) ? DefaultEndpointUrl : EndpointUrl.Trim();
        return Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps ? uri : null;
    }
}

/// <summary>Incoming trade whispers read from the game's Client.txt and shown as toasts with reply buttons.</summary>
public sealed class WhisperSettings
{
    public const string DefaultThanksMessage = "ty, gl";
    public const string DefaultSoldMessage = "sorry, already sold";
    public const string DefaultBusyMessage = "busy right now, will invite you soon";
    public const int DefaultExpireMinutes = 10;
    public const int MaxExpireMinutes = 60;

    public bool Enabled { get; set; } = true;

    /// <summary>Client.txt of Path of Exile; empty finds it from the running game or the usual install folders.</summary>
    public string? Poe1LogPath { get; set; }

    /// <summary>Client.txt of Path of Exile 2; empty finds it from the running game or the usual install folders.</summary>
    public string? Poe2LogPath { get; set; }

    /// <summary>Whispered to the buyer by "Thanks" (after the trade).</summary>
    public string ThanksMessage { get; set; } = DefaultThanksMessage;

    /// <summary>Whispered to the buyer by "Sold".</summary>
    public string SoldMessage { get; set; } = DefaultSoldMessage;

    /// <summary>Whispered to the buyer by "Busy".</summary>
    public string BusyMessage { get; set; } = DefaultBusyMessage;

    /// <summary>A request no longer acted on is dropped after this many minutes (1–60).</summary>
    public int ExpireMinutes { get; set; } = DefaultExpireMinutes;

    public string? LogPathFor(GameId game) => game == GameId.Poe1 ? Poe1LogPath : Poe2LogPath;
}

public sealed class ChatSettings
{
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Shared by both games. The list is replaced (never mutated in place) when commands are added or removed
    /// so a background save can enumerate it safely.
    /// </summary>
    public List<ChatCommand> Commands { get; set; } = CreateDefaultCommands();

    public static List<ChatCommand> CreateDefaultCommands() =>
    [
        new() { Text = "/heist", Hotkey = "F8" },
        new() { Text = "/menagerie", Hotkey = "F10" },
        new() { Text = "/delve", Hotkey = "F9" },
        new() { Text = "/sanctum", Hotkey = "F11" },
        new() { Text = "/kingsmarch", Hotkey = "F6" },
        new() { Text = "/monastery", Hotkey = "F7" },
    ];
}

/// <summary>A text pasted into the game chat when its shortcut is pressed.</summary>
public sealed class ChatCommand
{
    public string Text { get; set; } = string.Empty;
    public string Hotkey { get; set; } = string.Empty;
    public bool Enabled { get; set; } = true;

    /// <summary>Press Enter after pasting; otherwise the chat stays open with the text for editing.</summary>
    public bool Send { get; set; } = true;
}

public sealed class GameSettings
{
    public string? League { get; set; }
    public string? ActiveProfileId { get; set; }
    public string PriceCheckHotkey { get; set; } = "Ctrl+D";
    public string MapCheckHotkey { get; set; } = "Alt+D";
    public string CloseOverlayHotkey { get; set; } = "Escape";

    /// <summary>Opens the hovered item on the reference site (wiki or poedb). Empty disables it.</summary>
    public string WikiLookupHotkey { get; set; } = DefaultWikiLookupHotkey;

    public const string DefaultWikiLookupHotkey = "Alt+W";

    public static GameSettings CreateDefault(GameId game) => new();
}
