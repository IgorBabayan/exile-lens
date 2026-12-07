using ExileLens.App.ViewModels;
using ExileLens.Application.Platform;

namespace ExileLens.App.Services;

/// <summary>Opens http(s) pages in the default browser through the operating system's shell.</summary>
public sealed class BrowserUrlLauncher : IUrlLauncher
{
    public bool Open(string url) => Formatting.OpenUrl(url);
}
