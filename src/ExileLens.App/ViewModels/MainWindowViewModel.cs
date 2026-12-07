using System.Collections.ObjectModel;
using System.ComponentModel;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using ExileLens.Application.Localization;

namespace ExileLens.App.ViewModels;

public abstract class PageViewModel : ObservableObject
{
    public virtual void OnActivated()
    {
    }

    public virtual void OnDeactivated()
    {
    }

    /// <summary>Called once after profiles/history have loaded.</summary>
    public virtual void OnServicesReady()
    {
    }
}

/// <summary>
/// A sidebar row. Top-level rows open a page; rows with <see cref="Children"/> expand to show sub-rows, which open
/// the same page and jump to their <see cref="Section"/>.
/// </summary>
public sealed partial class NavItem : ObservableObject
{
    private readonly string? _iconKey;

    public NavItem(string title, string? iconKey, PageViewModel page, SettingsSection? section = null, IReadOnlyList<NavItem>? children = null)
    {
        Title = title;
        _iconKey = iconKey;
        Page = page;
        Section = section;
        Children = children ?? [];
        foreach (var child in Children)
        {
            child.Parent = this;
        }
    }

    public string Title { get; }

    public PageViewModel Page { get; }

    /// <summary>The Settings group this row scrolls to; null for top-level rows.</summary>
    public SettingsSection? Section { get; }

    public IReadOnlyList<NavItem> Children { get; }

    public NavItem? Parent { get; private set; }

    public bool HasChildren => Children.Count > 0;

    public bool IsChild => Parent is not null;

    public Geometry? Icon => _iconKey is not null && Avalonia.Application.Current is { } app && app.TryGetResource(_iconKey, app.ActualThemeVariant, out var g) ? g as Geometry : null;

    [ObservableProperty]
    private bool _isExpanded;
}

public sealed class MainWindowViewModel : ObservableObject
{
    private readonly SettingsViewModel _settingsPage;
    private readonly NavItem _settingsItem;
    private NavItem _selected;

    public MainWindowViewModel(
        OverviewViewModel overview,
        PriceCheckPageViewModel priceCheck,
        MapModifiersViewModel mapModifiers,
        DisenchantmentViewModel disenchantment,
        HistoryViewModel history,
        SettingsViewModel settings)
    {
        _settingsPage = settings;
        var sections = new NavItem[SettingsSections.All.Count];
        for (var i = 0; i < sections.Length; i++)
        {
            var section = SettingsSections.All[i];
            sections[i] = new NavItem(section.Title, null, settings, section);
        }

        _settingsItem = new NavItem(Loc.T(Texts.NavSettings), "IconSettings", settings, children: sections);
        _settingsItem.PropertyChanged += OnNavItemPropertyChanged;
        NavItems =
        [
            new NavItem(Loc.T(Texts.NavOverview), "IconOverview", overview),
            new NavItem(Loc.T(Texts.NavPriceCheck), "IconSearch", priceCheck),
            new NavItem(Loc.T(Texts.NavMapModifiers), "IconMap", mapModifiers),
            new NavItem(Loc.T(Texts.NavDisenchantment), "IconSparkle", disenchantment),
            new NavItem(Loc.T(Texts.NavHistory), "IconHistory", history),
            _settingsItem,
        ];
        _selected = NavItems[0];
        overview.OnActivated();
    }

    /// <summary>The visible sidebar rows: top-level items plus the children of expanded ones.</summary>
    public ObservableCollection<NavItem> NavItems { get; }

    public NavItem Selected
    {
        get => _selected;
        set
        {
            // The list pushes null when it drops its selected row; collapsing moves the selection off first, so ignore it.
            if (value is null || ReferenceEquals(value, _selected))
            {
                return;
            }

            // A child can only be selected while it is listed.
            if (value.Parent is { IsExpanded: false } parent)
            {
                parent.IsExpanded = true;
            }

            var previous = _selected;
            var pageChanged = !ReferenceEquals(previous.Page, value.Page);
            if (pageChanged)
            {
                previous.Page.OnDeactivated();
            }

            _selected = value;
            OnPropertyChanged();
            if (pageChanged)
            {
                value.Page.OnActivated();
                OnPropertyChanged(nameof(CurrentPage));

                // Opening a page with groups reveals them; moving within the page leaves the user's choice alone.
                if (value.HasChildren)
                {
                    value.IsExpanded = true;
                }
            }

            ShowSection(value);
        }
    }

    public PageViewModel CurrentPage => Selected.Page;

    /// <summary>
    /// The already selected row was clicked again: a group toggles, a section scrolls back into view
    /// (the user may have scrolled away since).
    /// </summary>
    public void Reactivate(NavItem item)
    {
        if (!ReferenceEquals(item, _selected))
        {
            Selected = item;
            return;
        }

        if (item.HasChildren)
        {
            item.IsExpanded = !item.IsExpanded;
        }
        else
        {
            ShowSection(item);
        }
    }

    public void OnServicesReady()
    {
        // Section rows share their parent's page: notify each page once.
        foreach (var item in NavItems)
        {
            if (!item.IsChild)
            {
                item.Page.OnServicesReady();
            }
        }

        CurrentPage.OnActivated();
    }

    public void OpenSettingsAndCheckUpdates()
    {
        Selected = _settingsItem.Children.First(c => ReferenceEquals(c.Section, SettingsSections.Updates));
        _settingsPage.CheckUpdatesCommand.Execute(null);
    }

    private void ShowSection(NavItem item)
    {
        if (item.Section is { } section)
        {
            _settingsPage.ScrollTo(section);
        }
    }

    private void OnNavItemPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(NavItem.IsExpanded) || sender is not NavItem parent)
        {
            return;
        }

        if (parent.IsExpanded)
        {
            NavigationList.InsertChildren(NavItems, parent, parent.Children);
            return;
        }

        if (ReferenceEquals(_selected.Parent, parent))
        {
            Selected = parent;
        }

        NavigationList.RemoveChildren(NavItems, parent, parent.Children);
    }
}
