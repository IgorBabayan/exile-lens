namespace ExileLens.App.Services;

/// <summary>Decides whether the main window stays hidden in the tray on launch. Avalonia-free so it is unit-tested.</summary>
internal static class StartupWindowPolicy
{
    /// <summary>
    /// The window starts hidden when either the <c>--minimized</c> switch (autostart entries) or the
    /// "Start minimized to the tray" setting asks for it.
    /// </summary>
    public static bool ShouldStartHidden(bool minimizedSwitch, bool startMinimizedSetting) => minimizedSwitch || startMinimizedSetting;
}
