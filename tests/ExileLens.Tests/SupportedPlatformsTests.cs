using System.Text.RegularExpressions;
using ExileLens.Application.Platform;
using ExileLens.Application.Updates;

namespace ExileLens.Tests;

/// <summary>Exile Lens ships for Windows and Linux only: the solution, pipelines, README and website must agree.</summary>
[TestClass]
public sealed partial class SupportedPlatformsTests
{
    [TestMethod]
    [DataRow("Platforms", "ExileLens.slnx")]
    [DataRow("Platforms", "README.md")]
    [DataRow("Platforms", "index.html")]
    [DataRow("Workflows", "ci.yml")]
    [DataRow("Workflows", "release.yml")]
    public void MacOsIsNotMentioned(string folder, string file)
    {
        var match = MacOs().Match(Read(folder, file));
        Assert.IsFalse(match.Success, $"{file} still mentions '{match.Value}'");
    }

    [TestMethod]
    public void ReleasePublishesWindowsAndLinuxOnly()
    {
        var rids = MatrixRid().Matches(Read("Workflows", "release.yml")).Select(m => m.Groups["rid"].Value).ToArray();
        CollectionAssert.AreEquivalent(new[] { "win-x64", "linux-x64" }, rids);
    }

    [TestMethod]
    public void CiRunsOnWindowsAndLinuxOnly()
    {
        var matrices = OsMatrix().Matches(Read("Workflows", "ci.yml")).Select(m => m.Groups["os"].Value).ToArray();
        CollectionAssert.AreEqual(new[] { "ubuntu-latest, windows-latest", "ubuntu-latest, windows-latest" }, matrices);
    }

    [TestMethod]
    public void UpdaterLooksForAPackageThatIsPublished()
    {
        var windows = OperatingSystem.IsWindows();
        StringAssert.StartsWith(PlatformAssetMatcher.CurrentRid(), windows ? "win-" : "linux-");
        CollectionAssert.AreEqual(
            windows ? new[] { "-setup.exe", ".zip" } : [".AppImage", ".tar.gz"],
            PlatformAssetMatcher.PreferredSuffixes().ToArray());
    }

    [TestMethod]
    public void MetaModifierHasOneName() =>
        Assert.AreEqual("Meta + D", new KeyChord(HotkeyModifiers.Meta, "D").ToString());

    private static string Read(string folder, string file) =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, folder, file));

    [GeneratedRegex(@"mac\s?os|\bosx\b|\.?\bdmg\b|apple silicon", RegexOptions.IgnoreCase)]
    private static partial Regex MacOs();

    [GeneratedRegex(@"\brid:\s*(?<rid>[a-z0-9-]+)\s*\}")]
    private static partial Regex MatrixRid();

    [GeneratedRegex(@"os:\s*\[(?<os>[^\]]+)\]")]
    private static partial Regex OsMatrix();
}
