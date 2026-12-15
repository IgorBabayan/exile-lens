using System.Text;
using ExileLens.Application.Platform;

namespace ExileLens.Platform.Linux;

/// <summary>
/// Writes <c>$XDG_DATA_HOME/applications/io.github.igorbabayan.exilelens.desktop</c> and its hicolor icon for the current
/// user (no root needed). Menus watch the folder, so no helper process is started. The desktop id is the one
/// build/linux/package.sh gives the AppImage.
/// </summary>
/// <remarks>Only touches files and has no native calls, so the tests compile it directly and run on every OS.</remarks>
public sealed class LinuxDesktopEntryService : IDesktopEntryService
{
    internal const string AppId = "io.github.igorbabayan.exilelens";
    internal const string ExecutableName = "ExileLens";

    private readonly string _dataHome;
    private readonly Func<string> _getExecutable;
    private readonly Func<Stream> _openIcon;

    /// <param name="openIcon">Opens the 256 px PNG icon; only called when the entry is created.</param>
    public LinuxDesktopEntryService(Func<Stream> openIcon)
        : this(
            ResolveDataHome(Environment.GetEnvironmentVariable("XDG_DATA_HOME"), Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)),
            () => ResolveExecutable(Environment.GetEnvironmentVariable, Environment.ProcessPath, AppContext.BaseDirectory),
            openIcon)
    {
    }

    internal LinuxDesktopEntryService(string dataHome, Func<string> getExecutable, Func<Stream> openIcon)
    {
        _dataHome = dataHome;
        _getExecutable = getExecutable;
        _openIcon = openIcon;
    }

    internal string EntryPath => Path.Combine(_dataHome, "applications", AppId + ".desktop");

    internal string IconPath => Path.Combine(_dataHome, "icons", "hicolor", "256x256", "apps", AppId + ".png");

    public bool IsSupported => true;

    public bool IsInstalled() => File.Exists(EntryPath);

    public string Install()
    {
        // Built first: an unusable path fails before anything is written.
        var entry = Build(_getExecutable());

        // Icon first, so the menu never shows the new entry without it.
        WriteAtomically(IconPath, target =>
        {
            using var icon = _openIcon();
            icon.CopyTo(target);
        });
        WriteEntry(entry);
        return EntryPath;
    }

    public bool Refresh()
    {
        if (!File.Exists(EntryPath))
        {
            return false;
        }

        // Compares the program only, so edits (a wrapper such as gamemoderun, another icon) survive until the app moves.
        var executable = _getExecutable();
        if (File.ReadAllText(EntryPath).Contains(QuoteExecArgument(executable), StringComparison.Ordinal))
        {
            return false;
        }

        WriteEntry(Build(executable));
        return true;
    }

    public void Remove()
    {
        // File.Delete ignores a missing file but not a missing folder.
        if (File.Exists(EntryPath))
        {
            File.Delete(EntryPath);
        }

        if (File.Exists(IconPath))
        {
            File.Delete(IconPath);
        }
    }

    internal static string Build(string executable)
    {
        if (executable.AsSpan().ContainsAny('\n', '\r'))
        {
            throw new InvalidOperationException("The application path contains a line break.");
        }

        // TryExec hides the entry from menus once the program is deleted.
        return $"""
            [Desktop Entry]
            Type=Application
            Name=Exile Lens
            Comment=Item price checks and map modifier analysis for Path of Exile 1 & 2
            Exec={QuoteExecArgument(executable)}
            TryExec={executable.Replace(@"\", @"\\", StringComparison.Ordinal)}
            Icon={AppId}
            Categories=Game;
            Terminal=false
            StartupWMClass={ExecutableName}

            """.ReplaceLineEndings("\n");
    }

    /// <summary>
    /// One quoted <c>Exec</c> argument. Quoting puts a backslash before <c>" ` $ \</c>, then the general string rule
    /// doubles every backslash; <c>%</c> is doubled because it starts a field code.
    /// </summary>
    internal static string QuoteExecArgument(string value)
    {
        var builder = new StringBuilder(value.Length + 8).Append('"');
        foreach (var c in value)
        {
            _ = c switch
            {
                '"' or '`' or '$' => builder.Append(@"\\").Append(c),
                '\\' => builder.Append(@"\\\\"),
                '%' => builder.Append("%%"),
                _ => builder.Append(c),
            };
        }

        return builder.Append('"').ToString();
    }

    /// <summary><c>$XDG_DATA_HOME</c> when absolute (relative values are invalid by the specification), else ~/.local/share.</summary>
    internal static string ResolveDataHome(string? xdgDataHome, string home) =>
        xdgDataHome is ['/', ..] ? xdgDataHome : Path.Combine(home, ".local", "share");

    /// <summary>
    /// The AppImage when running from one (the process itself lives in a temporary mount), otherwise the running program,
    /// or the apphost next to the assembly under <c>dotnet ExileLens.dll</c>.
    /// </summary>
    internal static string ResolveExecutable(Func<string, string?> environment, string? processPath, string baseDirectory)
    {
        // Programs started from another AppImage (a launcher, a terminal) inherit its $APPIMAGE: it is ours only when
        // this process runs from that image's mount.
        if (environment("APPIMAGE") is { Length: > 0 } appImage
            && environment("APPDIR") is { Length: > 0 } mount
            && processPath?.StartsWith(mount.TrimEnd('/') + "/", StringComparison.Ordinal) == true)
        {
            return appImage;
        }

        if (processPath is { Length: > 0 } && Path.GetFileName(processPath) != "dotnet")
        {
            return processPath;
        }

        var appHost = Path.Combine(baseDirectory, ExecutableName);
        return File.Exists(appHost) ? appHost : throw new InvalidOperationException("The application path is unknown.");
    }

    private void WriteEntry(string text) => WriteAtomically(EntryPath, target => target.Write(Encoding.UTF8.GetBytes(text)));

    /// <summary>Writes next to the target and renames, so a menu never reads a half-written file.</summary>
    private static void WriteAtomically(string path, Action<Stream> write)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp";
        try
        {
            using (var stream = File.Create(temp))
            {
                write(stream);
            }

            File.Move(temp, path, overwrite: true);
        }
        catch
        {
            File.Delete(temp);
            throw;
        }
    }
}
