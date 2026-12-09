using ExileLens.App.Services;
using ExileLens.Application.Settings;

namespace ExileLens.Tests;

/// <summary>
/// Guards "Start minimized to the tray": the policy honours both the setting and the <c>--minimized</c> switch, and
/// the start-up code never hands a hidden window to the desktop lifetime before it starts (the lifetime shows
/// <c>MainWindow</c> on launch, which used to bring the window up despite the setting).
/// </summary>
[TestClass]
public sealed class StartMinimizedTests
{
    private static readonly Lazy<string> AppSource = new(() => Read("App.axaml.cs.txt"));
    private static readonly Lazy<string> TraySource = new(() => Read("TrayController.cs.txt"));

    private static string Read(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "App", name));

    [TestMethod]
    [DataRow(false, false, false)]
    [DataRow(true, false, true)]
    [DataRow(false, true, true)]
    [DataRow(true, true, true)]
    public void StartsHiddenWhenSwitchOrSettingAsks(bool minimizedSwitch, bool setting, bool expected) =>
        Assert.AreEqual(expected, StartupWindowPolicy.ShouldStartHidden(minimizedSwitch, setting));

    [TestMethod]
    public void StartMinimizedIsOffByDefault() => Assert.IsFalse(new AppSettings().General.StartMinimized);

    [TestMethod]
    public void AppUsesThePolicyForTheStartupWindow() =>
        StringAssert.Contains(AppSource.Value, "StartupWindowPolicy.ShouldStartHidden(StartMinimized, settings.Current.General.StartMinimized)");

    [TestMethod]
    public void HiddenWindowIsPublishedToTheLifetimeOnlyAfterTheMainLoopStarts()
    {
        var source = AppSource.Value;
        var policy = source.IndexOf("StartupWindowPolicy.ShouldStartHidden", StringComparison.Ordinal);
        var deferred = source.IndexOf("Dispatcher.UIThread.Post(() => desktop.MainWindow ??= window)", StringComparison.Ordinal);
        var direct = source.IndexOf("desktop.MainWindow = window;", StringComparison.Ordinal);

        Assert.IsTrue(policy >= 0, "start-up must ask the policy");
        Assert.IsTrue(deferred > policy, "a hidden window must be published via the dispatcher, after the lifetime's own MainWindow?.Show()");
        Assert.IsTrue(direct > deferred, "MainWindow may only be assigned directly in the visible branch, never before the policy check");
        Assert.AreEqual(1, Count(source, "desktop.MainWindow = window;"), "no other eager MainWindow assignment");
    }

    [TestMethod]
    public void TrayGetsTheWindowDirectlyInsteadOfReadingTheLifetime()
    {
        StringAssert.Contains(AppSource.Value, "CreateInstance<TrayController>(_services, desktop, window)");
        Assert.IsFalse(TraySource.Value.Contains("desktop.MainWindow", StringComparison.Ordinal),
            "the tray must not depend on desktop.MainWindow, which is still null right after a minimized start");
    }

    private static int Count(string text, string value)
    {
        var count = 0;
        for (var i = text.IndexOf(value, StringComparison.Ordinal); i >= 0; i = text.IndexOf(value, i + value.Length, StringComparison.Ordinal))
        {
            count++;
        }

        return count;
    }
}
