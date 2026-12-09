using Avalonia;
using ExileLens.App.Services;

namespace ExileLens.App;

internal static class Program
{
    /// <summary>
    /// Command line:
    ///   --minimized                 start in the tray
    ///   --action price-check|map-check|wiki|close
    ///                               forward an action to the running instance (for compositor key bindings
    ///                               on Wayland, or scripts) and exit.
    /// </summary>
    [STAThread]
    public static int Main(string[] args)
    {
        var action = ParseAction(args);
        var minimized = args.Contains("--minimized", StringComparer.OrdinalIgnoreCase);
        using var instance = SingleInstance.TryAcquire();
        if (!instance.IsPrimary)
        {
            // Exile Lens is already running: never start a second copy. Hand the request over (opening the app again
            // brings the running window to the front) and exit without registering anything.
            var message = InstanceMessages.ForSecondLaunch(action, minimized);
            return message is null || SingleInstance.Send(message) ? 0 : 1;
        }

        if (action is not null)
        {
            Console.Error.WriteLine("Exile Lens is not running; start it first, then bind --action to a key.");
            return 1;
        }

        App.StartMinimized = minimized;
        App.Instance = instance;
        return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args, Avalonia.Controls.ShutdownMode.OnExplicitShutdown);
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .With(new Win32PlatformOptions { RenderingMode = [Win32RenderingMode.AngleEgl, Win32RenderingMode.Software] })
            .With(new X11PlatformOptions { EnableIme = false })
            .LogToTrace();

    private static string? ParseAction(string[] args)
    {
        var i = Array.FindIndex(args, a => a.Equals("--action", StringComparison.OrdinalIgnoreCase));
        return i >= 0 && i + 1 < args.Length ? args[i + 1].ToLowerInvariant() : null;
    }
}
