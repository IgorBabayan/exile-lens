using ExileLens.Application.Platform;

namespace ExileLens.App.Services;

/// <summary>
/// The one-line protocol between a second launch and the running (primary) instance. Avalonia-free so it is unit-tested.
/// </summary>
internal static class InstanceMessages
{
    /// <summary>Bring the running instance's main window to the front.</summary>
    public const string Show = "show";

    /// <summary>
    /// What a second launch forwards to the running instance: its <c>--action</c>, otherwise <see cref="Show"/> so opening
    /// the app again brings the existing window up. A <c>--minimized</c> launch (autostart entry) forwards nothing: the
    /// app is already running and must not pop its window over the game.
    /// </summary>
    public static string? ForSecondLaunch(string? action, bool minimized) => action ?? (minimized ? null : Show);

    /// <summary>Maps a forwarded <c>--action</c> to its shortcut action; false for <see cref="Show"/> and unknown messages.</summary>
    public static bool TryGetAction(string message, out HotkeyAction action)
    {
        switch (message)
        {
            case "price-check":
                action = HotkeyAction.PriceCheck;
                return true;
            case "map-check":
                action = HotkeyAction.MapCheck;
                return true;
            case "close":
                action = HotkeyAction.CloseOverlay;
                return true;
            case "wiki":
                action = HotkeyAction.WikiLookup;
                return true;
            default:
                action = default;
                return false;
        }
    }
}
