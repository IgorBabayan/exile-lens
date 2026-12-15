using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.Threading;
using ExileLens.App.Services;
using ExileLens.App.ViewModels;
using ExileLens.App.Views;
using ExileLens.Application.Capture;
using ExileLens.Application.Games;
using ExileLens.Application.History;
using ExileLens.Application.Localization;
using ExileLens.Application.Maps;
using ExileLens.Application.Market;
using ExileLens.Application.Platform;
using ExileLens.Application.Pricing;
using ExileLens.Application.Settings;
using ExileLens.Application.Whispers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace ExileLens.App;

public sealed partial class App : Avalonia.Application
{
    private TrayController? _tray;
    private ServiceProvider? _services;

    internal static bool StartMinimized { get; set; }
    internal static SingleInstance? Instance { get; set; }

    public static IServiceProvider Services => ((App)Current!)._services!;

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop)
        {
            base.OnFrameworkInitializationCompleted();
            return;
        }

        _services = ServiceConfiguration.Build();
        var settings = _services.GetRequiredService<ISettingsService>();

        // Settings are tiny and needed to style the first frame; everything else loads after the window shows.
        settings.LoadAsync().GetAwaiter().GetResult();

        // Before any view or view model reads a string: the language applies for the whole session.
        Loc.Use(settings.Current.General.Language);
        ApplyAppearance(settings.Current);
        settings.Changed += (_, _) => Dispatcher.UIThread.Post(() => ApplyAppearance(settings.Current));

        var mainVm = _services.GetRequiredService<MainWindowViewModel>();
        var window = new MainWindow { DataContext = mainVm };
        _services.GetRequiredService<AvaloniaClipboardService>().Attach(window);
        if (StartupWindowPolicy.ShouldStartHidden(StartMinimized, settings.Current.General.StartMinimized))
        {
            // StartWithClassicDesktopLifetime calls MainWindow?.Show() right after this method returns, so the window
            // is published to the lifetime only once the main loop runs; until then it stays hidden in the tray.
            Dispatcher.UIThread.Post(() => desktop.MainWindow ??= window);
        }
        else
        {
            desktop.MainWindow = window;
            window.Show();
        }

        _tray = ActivatorUtilities.CreateInstance<TrayController>(_services, desktop, window);
        _tray.Install();

        // A self-update installs silently and starts the new version: exit so the installer can replace the files.
        _services.GetRequiredService<SettingsViewModel>().ExitRequested +=
            (_, _) => Dispatcher.UIThread.Post(() => _tray?.Exit());

        // Flush pending writes synchronously on exit; FlushAsync never needs the UI thread.
        desktop.Exit += (_, _) => FlushAsync().GetAwaiter().GetResult();
        if (Instance is { } instance)
        {
            instance.MessageReceived += message => Dispatcher.UIThread.Post(() => OnInstanceMessage(message, window));
            instance.StartListening();
        }

        _ = StartBackgroundAsync();
        base.OnFrameworkInitializationCompleted();
    }

    private async Task StartBackgroundAsync()
    {
        var services = _services!;
        var logger = services.GetRequiredService<ILogger<App>>();
        try
        {
            await Task.WhenAll(
                services.GetRequiredService<IModifierProfileService>().LoadAsync(),
                services.GetRequiredService<IHistoryService>().LoadAsync()).ConfigureAwait(false);

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                services.GetRequiredService<GameActionCoordinator>().Start();
                services.GetRequiredService<TradeToastService>().Start();
                services.GetRequiredService<ITradeWhisperService>().Start();
                services.GetRequiredService<MainWindowViewModel>().OnServicesReady();
                _tray?.Refresh();
            });

            if (services.GetRequiredService<ISettingsService>().Current.General.CheckForUpdates)
            {
                await Dispatcher.UIThread.InvokeAsync(() => services.GetRequiredService<SettingsViewModel>().CheckUpdatesCommand.Execute(null));
            }

#if !DEBUG
            // A new AppImage or a moved folder: the existing menu entry follows. Debug runs must not take it over.
            if (services.GetRequiredService<IDesktopEntryService>() is { IsSupported: true } desktopEntry)
            {
                _ = Task.Run(() => RefreshDesktopEntry(desktopEntry, logger));
            }

#endif
            // Warm caches without blocking the UI: stat definitions and league lists.
            var pricing = services.GetRequiredService<PriceCheckService>();
            var leagues = services.GetRequiredService<ILeagueService>();
            var currencyIcons = services.GetRequiredService<CurrencyIconProvider>();
            var warmCurrencyIcons = services.GetRequiredService<ISettingsService>().Current.Trade.ShowCurrencyIcons;
            foreach (var module in services.GetRequiredService<IGameRegistry>().All)
            {
                _ = leagues.GetLeaguesAsync(module, CancellationToken.None);
                _ = pricing.PreloadAsync(module, CancellationToken.None);
                if (warmCurrencyIcons)
                {
                    _ = currencyIcons.WarmAsync(module);
                }
            }
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Background start-up failed");
        }
    }

#if !DEBUG
    private static void RefreshDesktopEntry(IDesktopEntryService desktopEntry, ILogger logger)
    {
        try
        {
            desktopEntry.Refresh();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            logger.LogWarning(ex, "The desktop file could not be refreshed");
        }
    }
#endif

    private void OnInstanceMessage(string message, Window window)
    {
        if (InstanceMessages.TryGetAction(message, out var action))
        {
            _services!.GetRequiredService<GameActionCoordinator>().Trigger(action);
        }
        else
        {
            // "show" (the app was opened again) and anything unknown: bring the running window up instead of a new copy.
            ShowMainWindow(window);
        }
    }

    internal static void ShowMainWindow(Window window)
    {
        window.Show();
        if (window.WindowState == WindowState.Minimized)
        {
            window.WindowState = WindowState.Normal;
        }

        // Activate alone may only flash the taskbar button when another app (the launcher, the game) has the focus:
        // a brief Topmost lifts the window above everything first, then focus follows.
        if (!window.Topmost)
        {
            window.Topmost = true;
            window.Topmost = false;
        }

        window.Activate();
    }

    private void ApplyAppearance(AppSettings settings)
    {
        RequestedThemeVariant = settings.Appearance.Theme switch
        {
            ThemeMode.Light => ThemeVariant.Light,
            ThemeMode.Dark => ThemeVariant.Dark,
            _ => ThemeVariant.Default,
        };

        var hasAccent = Color.TryParse(settings.Appearance.AccentColor, out var accent);
        if (!Color.TryParse(settings.Appearance.PrefixColor, out var prefix))
        {
            prefix = Color.Parse(AppearanceSettings.DefaultPrefixColor);
        }

        if (!Color.TryParse(settings.Appearance.SuffixColor, out var suffix))
        {
            suffix = Color.Parse(AppearanceSettings.DefaultSuffixColor);
        }

        if (Resources is ResourceDictionary root)
        {
            foreach (var provider in root.MergedDictionaries)
            {
                // Compiled ResourceInclude may be inlined as a dictionary or kept as an include wrapper.
                var dictionary = provider as ResourceDictionary ?? (provider as Avalonia.Markup.Xaml.Styling.ResourceInclude)?.Loaded as ResourceDictionary;
                if (dictionary is null)
                {
                    continue;
                }

                foreach (var (variant, themeDict) in dictionary.ThemeDictionaries)
                {
                    if (themeDict is not ResourceDictionary rd)
                    {
                        continue;
                    }

                    var isDark = variant == ThemeVariant.Dark;
                    if (hasAccent)
                    {
                        var tuned = isDark ? Lighten(accent, 0.08) : accent;
                        rd["AccentColor"] = tuned;
                        rd["AccentBrush"] = new SolidColorBrush(tuned);
                        rd["AccentHoverBrush"] = new SolidColorBrush(isDark ? Lighten(tuned, 0.08) : Lighten(tuned, -0.08));
                    }

                    // Prefix/suffix colors are picked for the dark overlay; darken them for light surfaces (like map colors).
                    rd["ModPrefixBrush"] = new SolidColorBrush(isDark ? prefix : Lighten(prefix, -0.28));
                    rd["ModSuffixBrush"] = new SolidColorBrush(isDark ? suffix : Lighten(suffix, -0.28));
                }
            }
        }

        Resources["FontSizeBody"] = settings.Appearance.FontSize;
    }

    internal static Color Lighten(Color c, double amount)
    {
        static byte Adjust(byte v, double a) => (byte)Math.Clamp(a >= 0 ? v + ((255 - v) * a) : v * (1 + a), 0, 255);
        return Color.FromArgb(c.A, Adjust(c.R, amount), Adjust(c.G, amount), Adjust(c.B, amount));
    }

    private async Task FlushAsync()
    {
        if (_services is null)
        {
            return;
        }

        try
        {
            await Task.WhenAll(
                _services.GetRequiredService<ISettingsService>().FlushAsync(),
                _services.GetRequiredService<IModifierProfileService>().FlushAsync(),
                _services.GetRequiredService<IHistoryService>().FlushAsync()).ConfigureAwait(false);
        }
        finally
        {
            _tray?.Dispose();
            await _services.DisposeAsync().ConfigureAwait(false);
        }
    }

    private static WindowIcon? _icon;

    /// <summary>
    /// Shared window/tray icon, decoded once. On Windows the multi-size .ico is used so the shell picks the hand-sized
    /// 16/20/24/32px frames for the title bar, taskbar and tray instead of downscaling the 256px PNG (which looks jagged).
    /// </summary>
    internal static WindowIcon LoadIcon()
    {
        if (_icon is not null)
        {
            return _icon;
        }

        var asset = OperatingSystem.IsWindows() ? "icon.ico" : "icon.png";
        using var stream = AssetLoader.Open(new Uri($"avares://ExileLens/Assets/{asset}"));
        return _icon = new WindowIcon(stream);
    }
}
