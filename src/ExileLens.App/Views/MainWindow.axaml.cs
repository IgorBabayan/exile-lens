using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using ExileLens.App.ViewModels;
using ExileLens.Application.Settings;
using Microsoft.Extensions.DependencyInjection;

namespace ExileLens.App.Views;

public sealed partial class MainWindow : Window
{
    private NavItem? _pressedSelected;

    public MainWindow()
    {
        InitializeComponent();
        Icon = App.LoadIcon();
        var settings = App.Services.GetRequiredService<ISettingsService>();
        ApplyMotion(settings.Current.Appearance.AnimationsEnabled);
        settings.Changed += (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post(() => ApplyMotion(settings.Current.Appearance.AnimationsEnabled));

        if (this.FindControl<ListBox>("NavList") is { } nav)
        {
            // Tunnel: runs before the list moves its selection, so a click on the already selected row can be told apart.
            nav.AddHandler(PointerPressedEvent, OnNavPointerPressed, RoutingStrategies.Tunnel);
            nav.AddHandler(InputElement.TappedEvent, OnNavTapped);
        }
    }

    private void OnNavPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        var item = NavItemAt(e.Source);
        _pressedSelected = item is not null && DataContext is MainWindowViewModel vm && ReferenceEquals(item, vm.Selected) ? item : null;
    }

    private void OnNavTapped(object? sender, TappedEventArgs e)
    {
        var pressed = _pressedSelected;
        _pressedSelected = null;
        if (pressed is not null && ReferenceEquals(NavItemAt(e.Source), pressed) && DataContext is MainWindowViewModel vm)
        {
            vm.Reactivate(pressed);
        }
    }

    /// <summary>The row under the pointer, or null over the expand chevron (that toggles on its own).</summary>
    private static NavItem? NavItemAt(object? source) =>
        source is Visual visual && visual.FindAncestorOfType<ToggleButton>(includeSelf: true) is null
            ? visual.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext as NavItem
            : null;

    private void ApplyMotion(bool enabled)
    {
        Classes.Set("no-anim", !enabled);
        if (this.FindControl<TransitioningContentControl>("Pages") is { } pages)
        {
            pages.PageTransition = enabled ? new Avalonia.Animation.CrossFade(TimeSpan.FromMilliseconds(150)) : null;
        }
    }
}
