using Avalonia.Controls;
using Avalonia.Input;

namespace ExileLens.App.Views;

/// <summary>Always-on-top list of incoming trade requests; dragged by its header, never taking focus when shown.</summary>
public sealed partial class TradeToastWindow : Window
{
    public TradeToastWindow()
    {
        InitializeComponent();
        Icon = App.LoadIcon();
        Header.PointerPressed += OnHeaderPressed;
    }

    /// <summary>Raised when the user starts dragging the window to a spot of their own.</summary>
    public event EventHandler? UserMoved;

    private void OnHeaderPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed && e.Source is not Button)
        {
            UserMoved?.Invoke(this, EventArgs.Empty);
            BeginMoveDrag(e);
        }
    }
}
