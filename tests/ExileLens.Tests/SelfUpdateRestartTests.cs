using System.Text.RegularExpressions;
using ExileLens.Infrastructure.Updates;

namespace ExileLens.Tests;

/// <summary>
/// An update started from Exile Lens itself always restarts it; an update installed by App Launcher (/RELAUNCH=0, or
/// no switch) never starts it from the installer: App Launcher decides that with its "Start app after update" setting.
/// </summary>
[TestClass]
public sealed partial class SelfUpdateRestartTests
{
    private static readonly Lazy<string> Installer = new(() =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Packaging", "windows-installer.iss")).ReplaceLineEndings("\n"));

    private static readonly Lazy<string> AppSource = new(() =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "App", "App.axaml.cs.txt")));

    private static readonly Lazy<string> TraySource = new(() =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "App", "TrayController.cs.txt")));

    [TestMethod]
    public void SelfUpdateArguments_AreSilentAndAskTheInstallerToRelaunch()
    {
        var arguments = GitHubUpdateService.BuildWindowsInstallerArguments(@"C:\My Temp\install.log");

        StringAssert.Contains(arguments, "/VERYSILENT");
        StringAssert.Contains(arguments, "/CLOSEAPPLICATIONS");
        StringAssert.Contains(arguments, "/RELAUNCH=1");
        // Restart Manager must not start a second copy next to the one the installer script starts.
        StringAssert.Contains(arguments, "/NORESTARTAPPLICATIONS");
        StringAssert.EndsWith(arguments, "/LOG=\"C:\\My Temp\\install.log\"");
    }

    [TestMethod]
    public void Installer_RelaunchesOnlyWhenAskedTo()
    {
        var installer = Installer.Value;

        StringAssert.Contains(installer, "Check: ShouldRelaunch");
        StringAssert.Matches(installer, ShouldRelaunchDefaultsToOff());
        Assert.IsFalse(installer.Contains("Check: WizardSilent", StringComparison.Ordinal),
            "a plain silent install (App Launcher) must not start the app");
    }

    [TestMethod]
    public void Installer_InteractiveLaunchOptionIsSkippedWhenSilent()
    {
        var interactive = Installer.Value.Split('\n')
            .Single(line => line.Contains("postinstall", StringComparison.Ordinal));

        StringAssert.Contains(interactive, "skipifsilent");
    }

    [TestMethod]
    public void App_ExitsWhenTheSelfUpdateInstallerStarts()
    {
        StringAssert.Contains(AppSource.Value, "GetRequiredService<SettingsViewModel>().ExitRequested +=");
        StringAssert.Contains(AppSource.Value, "_tray?.Exit()");
        StringAssert.Contains(TraySource.Value, "public void Exit()");
    }

    [GeneratedRegex(@"\{param:RELAUNCH\|0\}'\)\s*=\s*'1'")]
    private static partial Regex ShouldRelaunchDefaultsToOff();
}
