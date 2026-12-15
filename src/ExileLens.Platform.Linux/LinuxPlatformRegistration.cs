using System.Runtime.Versioning;
using ExileLens.Application.Platform;
using Microsoft.Extensions.DependencyInjection;

namespace ExileLens.Platform.Linux;

[SupportedOSPlatform("linux")]
public static class LinuxPlatformRegistration
{
    /// <param name="openIcon">Opens the 256 px PNG app icon (used for the application menu entry).</param>
    public static IServiceCollection AddLinuxPlatform(this IServiceCollection services, Func<Stream> openIcon)
    {
        services.AddSingleton<X11DisplayConnection>();
        services.AddSingleton<IGameWindowService, X11GameWindowService>();
        services.AddSingleton<IGlobalHotkeyService, X11HotkeyService>();
        services.AddSingleton<IKeyboardInputService, X11KeyboardInputService>();
        services.AddSingleton<IAutoStartService, LinuxAutoStartService>();
        services.AddSingleton<IDesktopEntryService>(_ => new LinuxDesktopEntryService(openIcon));
        return services;
    }
}
