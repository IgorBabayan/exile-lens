using ExileLens.Application.Platform;
using ExileLens.Platform.Linux;

namespace ExileLens.Tests;

/// <summary>Guards Settings → "Create desktop file" (Linux): entry text, launch path, and create/refresh/remove on disk.</summary>
[TestClass]
public sealed class LinuxDesktopEntryTests
{
    private static readonly byte[] Icon = [0x89, (byte)'P', (byte)'N', (byte)'G'];

    private string _dataHome = string.Empty;
    private string _executable = "/opt/ExileLens/ExileLens";

    [TestInitialize]
    public void CreateFolder() => _dataHome = Directory.CreateTempSubdirectory("exile-lens-desktop-").FullName;

    [TestCleanup]
    public void DeleteFolder() => Directory.Delete(_dataHome, recursive: true);

    private LinuxDesktopEntryService Service(Func<Stream>? icon = null) =>
        new(_dataHome, () => _executable, icon ?? (() => new MemoryStream(Icon)));

    // ---------- Entry text ----------

    [TestMethod]
    public void EntryStartsTheGivenProgram()
    {
        var text = LinuxDesktopEntryService.Build("/home/u/My Apps/ExileLens.AppImage");

        Assert.IsTrue(text.StartsWith("[Desktop Entry]\nType=Application\nName=Exile Lens\n", StringComparison.Ordinal));
        StringAssert.Contains(text, "\nExec=\"/home/u/My Apps/ExileLens.AppImage\"\n");
        StringAssert.Contains(text, "\nTryExec=/home/u/My Apps/ExileLens.AppImage\n");
        StringAssert.Contains(text, "\nIcon=io.github.igorbabayan.exilelens\n");
        StringAssert.Contains(text, "\nTerminal=false\n");
        Assert.IsTrue(text.EndsWith("\nStartupWMClass=ExileLens\n", StringComparison.Ordinal));
        Assert.IsFalse(text.Contains('\r', StringComparison.Ordinal));
    }

    [TestMethod]
    [DataRow("/a b/x", "\"/a b/x\"")]
    [DataRow("/100%/x", "\"/100%%/x\"")]
    [DataRow("/a$b/x", "\"/a\\\\$b/x\"")]
    [DataRow("/a\"b", "\"/a\\\\\"b\"")]
    [DataRow("/a\\b", "\"/a\\\\\\\\b\"")]
    public void ExecArgumentIsEscaped(string path, string expected) =>
        Assert.AreEqual(expected, LinuxDesktopEntryService.QuoteExecArgument(path));

    [TestMethod]
    public void PathWithALineBreakIsRefusedBeforeAnythingIsWritten()
    {
        _executable = "/opt/a\nExec=evil";

        Assert.ThrowsExactly<InvalidOperationException>(() => Service().Install());
        Assert.AreEqual(0, Directory.GetFileSystemEntries(_dataHome).Length);
    }

    // ---------- Paths ----------

    [TestMethod]
    public void AppImageIsUsedOnlyWhenTheProcessRunsFromIt()
    {
        static Func<string, string?> Env(string? image, string? mount) => name => name == "APPIMAGE" ? image : name == "APPDIR" ? mount : null;

        Assert.AreEqual("/home/u/ExileLens.AppImage", LinuxDesktopEntryService.ResolveExecutable(
            Env("/home/u/ExileLens.AppImage", "/tmp/.mount_Ex1"), "/tmp/.mount_Ex1/usr/bin/ExileLens", "/tmp/.mount_Ex1/usr/bin"));
        Assert.AreEqual("/opt/ExileLens/ExileLens", LinuxDesktopEntryService.ResolveExecutable(
            Env("/home/u/AppLauncher.AppImage", "/tmp/.mount_App"), "/opt/ExileLens/ExileLens", "/opt/ExileLens"),
            "a launcher's inherited $APPIMAGE is not Exile Lens");
        Assert.AreEqual("/opt/ExileLens/ExileLens", LinuxDesktopEntryService.ResolveExecutable(
            Env(null, null), "/opt/ExileLens/ExileLens", "/opt/ExileLens"));
    }

    [TestMethod]
    public void DotnetHostIsReplacedByTheAppHost()
    {
        Assert.ThrowsExactly<InvalidOperationException>(() => LinuxDesktopEntryService.ResolveExecutable(_ => null, "/usr/bin/dotnet", _dataHome));

        var appHost = Path.Combine(_dataHome, "ExileLens");
        File.WriteAllBytes(appHost, []);
        Assert.AreEqual(appHost, LinuxDesktopEntryService.ResolveExecutable(_ => null, "/usr/bin/dotnet", _dataHome));
    }

    [TestMethod]
    public void RelativeDataHomeIsIgnored()
    {
        Assert.AreEqual("/data", LinuxDesktopEntryService.ResolveDataHome("/data", "/home/u"));
        var fallback = Path.Combine("/home/u", ".local", "share");
        Assert.AreEqual(fallback, LinuxDesktopEntryService.ResolveDataHome("data", "/home/u"));
        Assert.AreEqual(fallback, LinuxDesktopEntryService.ResolveDataHome(null, "/home/u"));
    }

    // ---------- Create, refresh, remove ----------

    [TestMethod]
    public void InstallWritesEntryAndIconAndRemoveDeletesBoth()
    {
        var service = Service();
        Assert.IsFalse(service.IsInstalled());
        service.Remove(); // nothing there yet: no error

        var path = service.Install();

        Assert.AreEqual(Path.Combine(_dataHome, "applications", "io.github.igorbabayan.exilelens.desktop"), path);
        Assert.IsTrue(service.IsInstalled());
        Assert.AreEqual((byte)'[', File.ReadAllBytes(path)[0], "no byte order mark");
        CollectionAssert.AreEqual(Icon, File.ReadAllBytes(service.IconPath));
        Assert.AreEqual(2, Directory.GetFiles(_dataHome, "*", SearchOption.AllDirectories).Length, "no temporary files are left");

        service.Remove();

        Assert.IsFalse(service.IsInstalled());
        Assert.IsFalse(File.Exists(service.IconPath));
    }

    [TestMethod]
    public void FailedIconLeavesNoEntry()
    {
        var service = Service(() => throw new IOException("no icon"));

        Assert.ThrowsExactly<IOException>(() => service.Install());
        Assert.AreEqual(0, Directory.GetFiles(_dataHome, "*", SearchOption.AllDirectories).Length);
    }

    [TestMethod]
    public void RefreshFollowsAMovedAppButNeverCreatesAnEntry()
    {
        var service = Service();
        Assert.IsFalse(service.Refresh());
        Assert.IsFalse(service.IsInstalled());

        service.Install();
        Assert.IsFalse(service.Refresh(), "already current");

        _executable = "/opt/ExileLens-2.AppImage";
        Assert.IsTrue(service.Refresh());
        StringAssert.Contains(File.ReadAllText(service.EntryPath), "Exec=\"/opt/ExileLens-2.AppImage\"\n");
    }

    [TestMethod]
    public void RefreshKeepsUserEditsWhileTheProgramIsTheSame()
    {
        var service = Service();
        var path = service.Install();
        var edited = File.ReadAllText(path).Replace("Exec=\"", "Exec=gamemoderun \"", StringComparison.Ordinal);
        File.WriteAllText(path, edited);

        Assert.IsFalse(service.Refresh());
        Assert.AreEqual(edited, File.ReadAllText(path));
    }

    // ---------- Wiring ----------

    [TestMethod]
    public void OtherPlatformsHideTheFeature()
    {
        var service = new UnsupportedDesktopEntryService();

        Assert.IsFalse(service.IsSupported);
        Assert.IsFalse(service.IsInstalled());
        Assert.IsFalse(service.Refresh());
        service.Remove();
        Assert.ThrowsExactly<NotSupportedException>(() => service.Install());
    }

    [TestMethod]
    public void SettingsPageOffersTheButtonsOnlyWhereSupported()
    {
        var view = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Views", "SettingsView.axaml"));
        var block = view.IndexOf("IsVisible=\"{Binding IsDesktopEntrySupported}\"", StringComparison.Ordinal);

        Assert.IsTrue(block >= 0);
        Assert.IsTrue(view.IndexOf("{Binding CreateDesktopEntryCommand}", StringComparison.Ordinal) > block);
        Assert.IsTrue(view.IndexOf("{Binding RemoveDesktopEntryCommand}", StringComparison.Ordinal) > block);
    }
}
