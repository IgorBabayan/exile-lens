using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace ExileLens.Tests;

/// <summary>Guards the Native AOT setup: project settings, the release pipeline and the upgrade from older packages.</summary>
[TestClass]
public sealed partial class NativeAotTests
{
    private const string AppProject = "ExileLens.App.csproj";

    [TestMethod]
    public void AppIsPublishedWithNativeAot()
    {
        var app = LoadProject(AppProject);
        Assert.AreEqual("true", Property(app, "PublishAot"));
        Assert.IsNull(Property(app, "PublishReadyToRun"), "ReadyToRun is the JIT publish mode Native AOT replaces");
    }

    [TestMethod]
    public void NativeSymbolsStayOutOfThePackages() =>
        Assert.AreEqual("false", Property(LoadProject(AppProject), "CopyOutputSymbolsToPublishDirectory"));

    [TestMethod]
    public void EveryLibraryRunsTheAotAnalyzers()
    {
        var libraries = Directory.GetFiles(Folder("Projects"), "*.csproj")
            .Where(p => Path.GetFileName(p) != AppProject)
            .ToArray();

        Assert.IsTrue(libraries.Length >= 7, "expected every src project next to the tests");
        foreach (var library in libraries)
        {
            Assert.AreEqual("true", Property(XDocument.Load(library), "IsAotCompatible"), Path.GetFileName(library));
        }
    }

    [TestMethod]
    public void LinkerPackageVersionIsLeftToTheSdk()
    {
        // The SDK adds Microsoft.NET.ILLink.Tasks itself; a central version for it fails the restore with NU1009.
        var versions = LoadProject("Directory.Packages.props").Descendants("PackageVersion").Select(e => (string?)e.Attribute("Include")).ToArray();
        Assert.IsTrue(versions.Length > 0);
        CollectionAssert.DoesNotContain(versions, "Microsoft.NET.ILLink.Tasks");
    }

    [TestMethod]
    public void ReleaseDoesNotOverrideNativeAot()
    {
        var release = Read("Workflows", "release.yml");
        StringAssert.Contains(release, "dotnet publish src/ExileLens.App/ExileLens.App.csproj -c Release -r \"$RID\"");
        Assert.IsFalse(JitPublishOption().IsMatch(release), "JIT publish options do not apply to a Native AOT build");
    }

    [TestMethod]
    public void LinuxReleaseIsLinkedOnAPinnedImage()
    {
        // ubuntu-latest moves to newer glibc versions, and the linked binary then stops starting on older systems.
        StringAssert.Contains(Read("Workflows", "release.yml"), "{ os: ubuntu-24.04, rid: linux-x64 }");
    }

    [TestMethod]
    public void LinuxToolchainIsInstalledBeforePublishing()
    {
        var release = Read("Workflows", "release.yml");
        var toolchain = release.IndexOf("clang zlib1g-dev", StringComparison.Ordinal);
        var publish = release.IndexOf("dotnet publish", StringComparison.Ordinal);
        Assert.IsTrue(toolchain >= 0 && toolchain < publish);
    }

    [TestMethod]
    [DataRow("*.dll")]
    [DataRow("ExileLens.deps.json")]
    [DataRow("ExileLens.runtimeconfig.json")]
    [DataRow("createdump.exe")]
    public void InstallerRemovesTheOldRuntimeOnUpgrade(string file)
    {
        var installer = Read("Packaging", "windows-installer.iss").ReplaceLineEndings("\n");
        var start = installer.IndexOf("[InstallDelete]\n", StringComparison.Ordinal);
        var end = installer.IndexOf("[Files]\n", StringComparison.Ordinal);
        Assert.IsTrue(start >= 0 && start < end);
        StringAssert.Contains(installer[start..end], $"Type: files; Name: \"{{app}}\\{file}\"\n");
    }

    private static string? Property(XDocument project, string name) => project.Descendants(name).SingleOrDefault()?.Value;

    private static XDocument LoadProject(string file) => XDocument.Load(Path.Combine(Folder("Projects"), file));

    private static string Read(string folder, string file) => File.ReadAllText(Path.Combine(Folder(folder), file));

    private static string Folder(string name) => Path.Combine(AppContext.BaseDirectory, name);

    [GeneratedRegex(@"PublishAot=false|PublishReadyToRun|PublishSingleFile")]
    private static partial Regex JitPublishOption();
}
