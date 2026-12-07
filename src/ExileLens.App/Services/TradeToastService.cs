using Avalonia.Controls;
using ExileLens.App.ViewModels;
using ExileLens.App.Views;
using ExileLens.Application.Platform;

namespace ExileLens.App.Services;

/// <summary>
/// Shows the trade request window while requests are open and hides it when the last one is handled. It opens near the
/// top centre of the game's screen, clear of the life globes, minimap and party frames; once dragged it stays where the
/// user put it for the rest of the session. The window is created on the first request only.
/// </summary>
internal sealed class TradeToastService(TradeRequestsViewModel requests, IGameWindowService gameWindows)
{
    /// <summary>Distance from the top of the working area, as a share of its height.</summary>
    internal const double TopOffset = 0.08;

    private TradeToastWindow? _window;
    private bool _userPlaced;

    public void Start()
    {
        requests.Attach();
        requests.Changed += (_, _) => Update();
    }

    private void Update()
    {
        if (!requests.HasRequests)
        {
            _window?.Hide();
            return;
        }

        if (_window is null)
        {
            _window = new TradeToastWindow { DataContext = requests };
            _window.UserMoved += (_, _) => _userPlaced = true;
        }

        if (!_window.IsVisible)
        {
            _window.Show();
            if (!_userPlaced)
            {
                Position(_window);
            }
        }
    }

    private void Position(Window window)
    {
        var screen = gameWindows.FindGameWindow() is { Bounds.Width: > 0 } game
            ? window.Screens.ScreenFromPoint(new Avalonia.PixelPoint(game.Bounds.X + (game.Bounds.Width / 2), game.Bounds.Y + (game.Bounds.Height / 2)))
            : window.Screens.Primary;
        if (screen is null)
        {
            return;
        }

        var work = screen.WorkingArea;
        var width = (int)(window.Width * screen.Scaling);
        window.Position = new Avalonia.PixelPoint(work.X + ((work.Width - width) / 2), work.Y + (int)(work.Height * TopOffset));
    }
}
