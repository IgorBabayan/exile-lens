using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using ExileLens.App.ViewModels;

namespace ExileLens.App.Views;

public sealed partial class PriceCheckOverlayView : UserControl
{
    /// <summary>Smaller pointer moves are hand jitter, not the user heading for a filter.</summary>
    private const double MoveThreshold = 3;

    private Point? _lastPointer;

    public PriceCheckOverlayView()
    {
        InitializeComponent();

        // Tunnel + handled too: activity counts even when a control (checkbox, numeric box, list) consumes the event.
        const RoutingStrategies tunnel = RoutingStrategies.Tunnel;
        AddHandler(PointerMovedEvent, OnPointerMoved, tunnel, handledEventsToo: true);
        AddHandler(PointerPressedEvent, OnActivity, tunnel, handledEventsToo: true);
        AddHandler(PointerWheelChangedEvent, OnActivity, tunnel, handledEventsToo: true);
        AddHandler(KeyDownEvent, OnActivity, tunnel, handledEventsToo: true);
        PointerExited += (_, _) => _lastPointer = null;
    }

    private void OnPointerMoved(object? sender, PointerEventArgs e)
    {
        var p = e.GetPosition(this);
        if (_lastPointer is { } last && Math.Abs(p.X - last.X) < MoveThreshold && Math.Abs(p.Y - last.Y) < MoveThreshold)
        {
            return;
        }

        _lastPointer = p;
        (DataContext as PriceCheckOverlayViewModel)?.NotifyUserActivity();
    }

    private void OnActivity(object? sender, RoutedEventArgs e) =>
        (DataContext as PriceCheckOverlayViewModel)?.NotifyUserActivity();
}
