using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using ExileLens.App.ViewModels;

namespace ExileLens.App.Views;

public sealed partial class SettingsView : UserControl
{
    public SettingsView()
    {
        InitializeComponent();

        // Shortcut fields record the pressed combination instead of accepting typed text.
        AddHandler(KeyDownEvent, OnShortcutKeyDown, RoutingStrategies.Tunnel);
    }

    // Layout passes to wait for before giving up on a jump (a brand-new page is normally ready after the first).
    private const int MaxScrollAttempts = 3;

    private SectionRequest? _request;
    private bool _attached;
    private bool _scrollQueued;
    private int _scrollAttempts;

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        BindRequest();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _attached = true;
        BindRequest();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _attached = false;

        // The view model outlives every page view; never let it keep a detached view alive.
        UnbindRequest();
    }

    private void BindRequest()
    {
        var request = _attached && DataContext is SettingsViewModel vm ? vm.SectionRequest : null;
        if (ReferenceEquals(request, _request))
        {
            return;
        }

        UnbindRequest();
        _request = request;
        if (request is null)
        {
            return;
        }

        request.Requested += OnSectionRequested;
        QueueScroll();
    }

    private void UnbindRequest()
    {
        if (_request is not null)
        {
            _request.Requested -= OnSectionRequested;
            _request = null;
        }
    }

    private void OnSectionRequested(object? sender, EventArgs e) => QueueScroll();

    private void QueueScroll()
    {
        if (_scrollQueued || _request?.Pending is null)
        {
            return;
        }

        _scrollQueued = true;
        _scrollAttempts = 0;

        // Loaded runs after layout, so section positions and the scroll extent are final.
        Dispatcher.UIThread.Post(ScrollToPendingSection, DispatcherPriority.Loaded);
    }

    private void ScrollToPendingSection()
    {
        if (_request?.Pending is not { } section
            || this.FindControl<ScrollViewer>("Scroller") is not { } scroller
            || this.FindControl<Control>("SectionsHost") is not { } host
            || this.FindControl<Control>(section.ElementName) is not { } target)
        {
            _scrollQueued = false;
            return;
        }

        if (!target.IsArrangeValid || scroller.Viewport.Height <= 0)
        {
            if (++_scrollAttempts < MaxScrollAttempts)
            {
                Dispatcher.UIThread.Post(ScrollToPendingSection, DispatcherPriority.Loaded);
                return;
            }
        }

        _scrollQueued = false;
        _request.Take();

        // Sections are direct children of the host, so their top is host margin + own offset; keep the page padding above.
        var inset = host.Bounds.Top;
        var offset = SettingsSections.ScrollOffset(inset + target.Bounds.Top, scroller.Extent.Height, scroller.Viewport.Height, inset);
        scroller.Offset = new Vector(scroller.Offset.X, offset);
    }

    private static void OnShortcutKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Source is not TextBox box || !box.Classes.Contains("shortcut"))
        {
            return;
        }

        e.Handled = true;
        if (e.Key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin)
        {
            return;
        }

        if (e.Key == Key.Back && e.KeyModifiers == KeyModifiers.None)
        {
            box.Text = string.Empty;
            return;
        }

        var key = KeyName(e.Key);
        if (key is null)
        {
            return;
        }

        var parts = new List<string>(4);
        if (e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            parts.Add("Ctrl");
        }

        if (e.KeyModifiers.HasFlag(KeyModifiers.Alt))
        {
            parts.Add("Alt");
        }

        if (e.KeyModifiers.HasFlag(KeyModifiers.Shift))
        {
            parts.Add("Shift");
        }

        if (e.KeyModifiers.HasFlag(KeyModifiers.Meta))
        {
            parts.Add("Meta");
        }

        parts.Add(key);
        box.Text = string.Join("+", parts);
    }

    private static string? KeyName(Key key) => key switch
    {
        >= Key.A and <= Key.Z => key.ToString(),
        >= Key.D0 and <= Key.D9 => ((int)(key - Key.D0)).ToString(System.Globalization.CultureInfo.InvariantCulture),
        >= Key.F1 and <= Key.F24 => key.ToString(),
        Key.Escape => "Escape",
        Key.Space => "Space",
        Key.Tab => "Tab",
        Key.Enter => "Enter",
        Key.Insert => "Insert",
        Key.Delete => "Delete",
        Key.Home => "Home",
        Key.End => "End",
        Key.PageUp => "Pageup",
        Key.PageDown => "Pagedown",
        _ => null,
    };
}
