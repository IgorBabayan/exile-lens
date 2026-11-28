using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform;
using ExileLens.Application.Market;
using ExileLens.Core.Trade;

namespace ExileLens.App.Views;

/// <summary>
/// pathofexile.com sign-in in a native web view (WebView2 / WKWebView / WebKit). After each page load the browser's
/// cookies are handed to <see cref="TradeSignInAttempt"/>; the window closes with <see cref="Result"/> set as soon as
/// the site confirms a signed-in POESESSID. Every sign-in starts without pathofexile.com cookies, so "Sign in again"
/// always produces a fresh session.
/// </summary>
public sealed partial class TradeLoginWindow : Window
{
    private readonly TradeSignInAttempt? _attempt;
    private readonly string? _userDataFolder;
    private readonly CancellationTokenSource _closing = new();
    private bool _started;
    private bool _checking;
    private Uri? _pendingPage;

    public TradeLoginWindow() => InitializeComponent();

    public TradeLoginWindow(TradeSignInAttempt attempt, string userDataFolder)
        : this()
    {
        _attempt = attempt;
        _userDataFolder = userDataFolder;
        LoginView.EnvironmentRequested += (_, e) => ConfigureEnvironment(e);
        LoginView.AdapterCreated += (_, _) => _ = StartAsync();
        LoginView.NavigationCompleted += (_, e) =>
        {
            if (e.IsSuccess)
            {
                _ = OnPageLoadedAsync(e.Request ?? LoginView.Source);
            }
        };
    }

    /// <summary>The signed-in session; null when the window was closed before signing in.</summary>
    public TradeSignIn? Result { get; private set; }

    /// <summary>Shows the sign-in window over the main window and waits until it closes.</summary>
    public static async Task<TradeSignIn?> ShowAsync(TradeSignInAttempt attempt, string userDataFolder)
    {
        var window = new TradeLoginWindow(attempt, userDataFolder);
        var owner = (Avalonia.Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow;
        if (owner is { IsVisible: true })
        {
            await window.ShowDialog(owner);
        }
        else
        {
            var closed = new TaskCompletionSource();
            window.Closed += (_, _) => closed.TrySetResult();
            window.Show();
            await closed.Task;
        }

        return window.Result;
    }

    protected override void OnClosed(EventArgs e)
    {
        // Cancelled, not disposed: a check still finishing reads the token after the window has closed.
        _closing.Cancel();
        base.OnClosed(e);
    }

    private void ConfigureEnvironment(WebViewEnvironmentRequestedEventArgs e)
    {
        switch (e)
        {
            case WindowsWebView2EnvironmentRequestedEventArgs webView2:
                // Next to the app data (the install folder may be read-only); InPrivate keeps no cookies on disk.
                if (_userDataFolder is not null)
                {
                    webView2.UserDataFolder = _userDataFolder;
                }

                webView2.IsInPrivateModeEnabled = true;
                break;
            case AppleWKWebViewEnvironmentRequestedEventArgs wkWebView:
                wkWebView.NonPersistentDataStore = true;
                break;
        }
    }

    private async Task StartAsync()
    {
        if (_started)
        {
            return;
        }

        _started = true;
        try
        {
            // Engines without a private mode (Linux) keep cookies between runs: drop the site's ones first.
            if (LoginView.TryGetCookieManager() is { } cookies)
            {
                foreach (var cookie in await cookies.GetCookiesAsync())
                {
                    if (TradeAccounts.IsSiteCookie(cookie))
                    {
                        cookies.DeleteCookie(cookie);
                    }
                }
            }
        }
        catch (Exception)
        {
            // Not fatal: at worst an old session is offered again, and it is still checked with the site.
        }

        if (!_closing.IsCancellationRequested)
        {
            LoginView.Navigate(new Uri(TradeAccounts.LoginUrl));
        }
    }

    /// <summary>One check at a time; pages that finish loading meanwhile are checked right after (latest only).</summary>
    private async Task OnPageLoadedAsync(Uri? page)
    {
        if (_attempt is null || Result is not null || !TradeAccounts.IsPageAfterSignIn(page))
        {
            return;
        }

        _pendingPage = page;
        if (_checking)
        {
            return;
        }

        _checking = true;
        try
        {
            while (_pendingPage is { } next && Result is null && !_closing.IsCancellationRequested)
            {
                _pendingPage = null;
                await CheckAsync(next);
            }
        }
        finally
        {
            _checking = false;
        }
    }

    private async Task CheckAsync(Uri page)
    {
        if (LoginView.TryGetCookieManager() is not { } manager)
        {
            StatusText.Text = "This system's web view does not share its cookies. Close this window and paste your POESESSID in Settings instead.";
            return;
        }

        StatusText.Text = "Checking your sign-in…";
        try
        {
            var cookies = await manager.GetCookiesAsync();
            var result = await _attempt!.TryCompleteAsync(page, cookies, _closing.Token);
            if (result is not null)
            {
                Result = result;
                Close();
                return;
            }

            StatusText.Text = "Not signed in yet. Sign in to continue.";
        }
        catch (OperationCanceledException)
        {
            // The window was closed.
        }
        catch (Exception)
        {
            StatusText.Text = "Could not read the sign-in. Try again, or paste your POESESSID in Settings instead.";
        }
    }
}
