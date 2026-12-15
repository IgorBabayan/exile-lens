using System.Text.RegularExpressions;
using ExileLens.Platform.Linux;

namespace ExileLens.Tests;

/// <summary>
/// Guards build/linux/package.sh against the appimagetool warnings it used to produce: files copied from
/// dotnet publish kept owner-only modes, AppStream metadata was missing and the desktop entry had two main categories.
/// </summary>
[TestClass]
public sealed partial class LinuxPackageScriptTests
{
    private static readonly Lazy<string> Script = new(() =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Packaging", "linux-package.sh")).ReplaceLineEndings("\n"));

    [TestMethod]
    public void PermissionsAreNormalizedAfterCopyingAndBeforePackaging()
    {
        var script = Script.Value;
        var copy = script.IndexOf("cp -a \"$PUBLISH\"/. \"$APPDIR/usr/bin/\"", StringComparison.Ordinal);
        var normalize = script.IndexOf("chmod -R u=rwX,go=rX \"$APPDIR\"", StringComparison.Ordinal);
        var executables = script.IndexOf("chmod 0755 \"$APPDIR/AppRun\" \"$APPDIR/usr/bin/ExileLens\"", StringComparison.Ordinal);
        var package = script.IndexOf("--appimage-extract-and-run \"$APPDIR\"", StringComparison.Ordinal);

        Assert.IsTrue(copy >= 0 && copy < normalize, "modes are fixed after the publish output is copied");
        Assert.IsTrue(normalize < executables && executables < package, "entry points are 0755 before appimagetool runs");
    }

    [TestMethod]
    public void AppStreamMetadataMatchesTheDesktopEntry()
    {
        var script = Script.Value;
        var id = AppId().Match(script);
        Assert.IsTrue(id.Success, "APP_ID is declared");
        Assert.AreEqual(id.Groups["id"].Value.ToLowerInvariant(), id.Groups["id"].Value, "AppStream ids are lower-case reverse-DNS");
        Assert.AreEqual(4, id.Groups["id"].Value.Split('.').Length, "reverse-DNS: io.github.<owner>.<app>");

        StringAssert.Contains(script, "cat > \"$APPDIR/usr/share/applications/$APP_ID.desktop\" <<EOF");
        StringAssert.Contains(script, "ln -s \"usr/share/applications/$APP_ID.desktop\" \"$APPDIR/$APP_ID.desktop\"");
        StringAssert.Contains(script, "cat > \"$APPDIR/usr/share/metainfo/$APP_ID.appdata.xml\" <<EOF");
        StringAssert.Contains(script, "<id>$APP_ID</id>");
        StringAssert.Contains(script, "<launchable type=\"desktop-id\">$APP_ID.desktop</launchable>");
        StringAssert.Contains(script, "<release version=\"$VERSION\"");
    }

    [TestMethod]
    public void PackagedEntryMatchesTheOneTheAppCreates()
    {
        // Same desktop id and window class: menus and docks treat both as one application.
        Assert.AreEqual(LinuxDesktopEntryService.AppId, AppId().Match(Script.Value).Groups["id"].Value);
        StringAssert.Contains(Script.Value, $"\nStartupWMClass={LinuxDesktopEntryService.ExecutableName}\n");
    }

    [TestMethod]
    public void DesktopEntryHasOneMainCategory()
    {
        var categories = Categories().Match(Script.Value);
        Assert.IsTrue(categories.Success);
        var values = categories.Groups["value"].Value.Split(';', StringSplitOptions.RemoveEmptyEntries);
        string[] main = ["AudioVideo", "Audio", "Video", "Development", "Education", "Game", "Graphics", "Network", "Office", "Science", "Settings", "System", "Utility"];
        Assert.AreEqual(1, values.Count(main.Contains), "more than one main category lists the app twice in menus");
    }

    [GeneratedRegex(@"^APP_ID=(?<id>\S+)$", RegexOptions.Multiline)]
    private static partial Regex AppId();

    [GeneratedRegex(@"^Categories=(?<value>.*)$", RegexOptions.Multiline)]
    private static partial Regex Categories();
}
