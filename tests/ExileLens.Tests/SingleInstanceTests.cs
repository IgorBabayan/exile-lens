using ExileLens.App.Services;
using ExileLens.Application.Platform;

namespace ExileLens.Tests;

/// <summary>
/// Only one Exile Lens runs per user: a second launch never starts another copy, it hands its request to the running
/// instance (opening the app again brings the existing window to the front) and exits.
/// </summary>
[TestClass]
public sealed class SingleInstanceTests
{
    private static readonly Lazy<string> ProgramSource = new(() => Read("Program.cs.txt"));
    private static readonly Lazy<string> AppSource = new(() => Read("App.axaml.cs.txt"));

    private string _dir = null!;
    private string _pipe = null!;

    [TestInitialize]
    public void Init()
    {
        _dir = Path.Combine(Path.GetTempPath(), "exile-lens-tests", Guid.NewGuid().ToString("N"));
        _pipe = $"el-test-{Guid.NewGuid():N}"[..20];
    }

    [TestCleanup]
    public void Cleanup()
    {
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [TestMethod]
    public void SecondAcquireIsNotPrimaryWhileTheFirstRuns()
    {
        using var first = SingleInstance.TryAcquire(_dir, _pipe);
        using var second = SingleInstance.TryAcquire(_dir, _pipe);

        Assert.IsTrue(first.IsPrimary);
        Assert.IsFalse(second.IsPrimary, "a second launch must not become another running copy");
    }

    [TestMethod]
    public void LockIsReleasedWhenTheRunningInstanceExits()
    {
        SingleInstance.TryAcquire(_dir, _pipe).Dispose();

        using var next = SingleInstance.TryAcquire(_dir, _pipe);
        Assert.IsTrue(next.IsPrimary);
    }

    [TestMethod]
    public async Task SecondLaunchReachesTheRunningInstance()
    {
        using var primary = SingleInstance.TryAcquire(_dir, _pipe);
        var received = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        primary.MessageReceived += m => received.TrySetResult(m);
        primary.StartListening();

        Assert.IsTrue(await Task.Run(() => SingleInstance.Send(InstanceMessages.Show, _pipe, 5000)));
        Assert.AreEqual(InstanceMessages.Show, await received.Task.WaitAsync(TimeSpan.FromSeconds(10)));
    }

    [TestMethod]
    public void SendReportsWhenNothingIsRunning() =>
        Assert.IsFalse(SingleInstance.Send(InstanceMessages.Show, _pipe, 100));

    [TestMethod]
    public void OpeningTheAppAgainShowsTheRunningWindow() =>
        Assert.AreEqual(InstanceMessages.Show, InstanceMessages.ForSecondLaunch(action: null, minimized: false));

    [TestMethod]
    public void MinimizedSecondLaunchDoesNotPopTheWindow() =>
        Assert.IsNull(InstanceMessages.ForSecondLaunch(action: null, minimized: true));

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void ActionIsForwardedAsIs(bool minimized) =>
        Assert.AreEqual("price-check", InstanceMessages.ForSecondLaunch("price-check", minimized));

    [TestMethod]
    [DataRow("price-check", HotkeyAction.PriceCheck)]
    [DataRow("map-check", HotkeyAction.MapCheck)]
    [DataRow("close", HotkeyAction.CloseOverlay)]
    [DataRow("wiki", HotkeyAction.WikiLookup)]
    public void ForwardedActionsMapToShortcuts(string message, HotkeyAction expected)
    {
        Assert.IsTrue(InstanceMessages.TryGetAction(message, out var action));
        Assert.AreEqual(expected, action);
    }

    [TestMethod]
    [DataRow("show")]
    [DataRow("unknown")]
    public void ShowAndUnknownMessagesAreNotShortcuts(string message) =>
        Assert.IsFalse(InstanceMessages.TryGetAction(message, out _));

    [TestMethod]
    public void SecondLaunchExitsBeforeStartingTheUi()
    {
        var source = ProgramSource.Value;
        var check = source.IndexOf("if (!instance.IsPrimary)", StringComparison.Ordinal);
        var forward = source.IndexOf("InstanceMessages.ForSecondLaunch(action, minimized)", StringComparison.Ordinal);
        var ui = source.IndexOf("StartWithClassicDesktopLifetime", StringComparison.Ordinal);

        Assert.IsTrue(check >= 0 && forward > check && ui > forward, "a second launch forwards its request and returns before the UI starts");
    }

    [TestMethod]
    public void RunningInstanceBringsItsWindowToTheFront()
    {
        var source = AppSource.Value;
        StringAssert.Contains(source, "InstanceMessages.TryGetAction(message, out var action)");
        StringAssert.Contains(source, "ShowMainWindow(window);");

        var show = source[source.IndexOf("internal static void ShowMainWindow", StringComparison.Ordinal)..];
        var raise = show.IndexOf("window.Topmost = true;", StringComparison.Ordinal);
        var lower = show.IndexOf("window.Topmost = false;", StringComparison.Ordinal);
        var activate = show.IndexOf("window.Activate();", StringComparison.Ordinal);
        Assert.IsTrue(raise >= 0 && lower > raise && activate > lower, "the window is lifted above other apps, then activated");
    }

    private static string Read(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "App", name));
}
