using System.Diagnostics;
using ExileLens.Application.Platform;
using ExileLens.Core.Items;

namespace ExileLens.Application.Whispers;

/// <summary>Finds the install folder of a running game, for its logs\Client.txt.</summary>
public interface IGameInstallProbe
{
    /// <summary>Folder of the running game's executable; null when it is not running or cannot be inspected.</summary>
    string? FindRunningGameDirectory(GameId game);
}

/// <summary>
/// Looks for a running PathOfExile*/PathOfExile2* process and reads its executable's folder. Inspecting other
/// processes can fail (another user, protected process): that just means no folder.
/// </summary>
public sealed class ProcessGameInstallProbe : IGameInstallProbe
{
    public string? FindRunningGameDirectory(GameId game)
    {
        Process[] processes;
        try
        {
            processes = Process.GetProcesses();
        }
        catch (Exception ex) when (ex is InvalidOperationException or PlatformNotSupportedException or System.ComponentModel.Win32Exception)
        {
            return null;
        }

        string? found = null;
        foreach (var p in processes)
        {
            try
            {
                if (found is null
                    && p.ProcessName.StartsWith("PathOfExile", StringComparison.OrdinalIgnoreCase)
                    && GameWindowMatcher.Match(null, p.ProcessName) == game
                    && p.MainModule?.FileName is { Length: > 0 } exe)
                {
                    found = System.IO.Path.GetDirectoryName(exe);
                }
            }
            catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException or System.ComponentModel.Win32Exception)
            {
                // exited meanwhile or not inspectable
            }
            finally
            {
                p.Dispose();
            }
        }

        return found;
    }
}

/// <summary>Resolves each game's Client.txt: the configured path, else the running game's folder, else the usual folders.</summary>
public sealed class ClientLogLocator(IGameInstallProbe probe)
{
    private const string LogFile = "Client.txt";

    /// <summary>Install folder names: the standalone client and Steam both use them.</summary>
    internal static string FolderName(GameId game) => game == GameId.Poe2 ? "Path of Exile 2" : "Path of Exile";

    /// <summary>logs\Client.txt under a game folder.</summary>
    public static string InFolder(string gameDirectory) => System.IO.Path.Combine(gameDirectory, "logs", LogFile);

    /// <summary>
    /// The usual locations, most likely first: the standalone client and Steam on Windows, the Steam library on Linux
    /// (Proton keeps the game folder native) and macOS.
    /// </summary>
    public static IReadOnlyList<string> DefaultCandidates(GameId game, string? programFilesX86, string? home)
    {
        var folder = FolderName(game);
        var list = new List<string>(6);
        if (!string.IsNullOrEmpty(programFilesX86))
        {
            list.Add(InFolder(System.IO.Path.Combine(programFilesX86, "Grinding Gear Games", folder)));
            list.Add(InFolder(System.IO.Path.Combine(programFilesX86, "Steam", "steamapps", "common", folder)));
        }

        if (!string.IsNullOrEmpty(home))
        {
            list.Add(InFolder(System.IO.Path.Combine(home, ".local", "share", "Steam", "steamapps", "common", folder)));
            list.Add(InFolder(System.IO.Path.Combine(home, ".steam", "steam", "steamapps", "common", folder)));
            list.Add(InFolder(System.IO.Path.Combine(home, "Library", "Application Support", "Steam", "steamapps", "common", folder)));
        }

        return list;
    }

    /// <summary>
    /// The configured path when set (a folder is taken as the game folder), else the first existing candidate; null
    /// when nothing is found. Probing processes is the expensive step, so it runs only without a configured path.
    /// </summary>
    public string? Resolve(GameId game, string? configured, Func<string, bool>? exists = null)
    {
        exists ??= File.Exists;
        if (!string.IsNullOrWhiteSpace(configured))
        {
            var path = Environment.ExpandEnvironmentVariables(configured.Trim().Trim('"'));
            return Directory.Exists(path) ? InFolder(path) : path;
        }

        if (probe.FindRunningGameDirectory(game) is { } running && exists(InFolder(running)))
        {
            return InFolder(running);
        }

        var candidates = DefaultCandidates(
            game,
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        foreach (var candidate in candidates)
        {
            if (exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }
}
