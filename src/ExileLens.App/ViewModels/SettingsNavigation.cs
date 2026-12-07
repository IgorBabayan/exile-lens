namespace ExileLens.App.ViewModels;

// Kept free of Avalonia and MVVM Toolkit types so the test project can compile it directly.

/// <summary>A titled group on the Settings page that the sidebar can jump to.</summary>
public sealed record SettingsSection(string Key, string Title)
{
    /// <summary>x:Name of the section's panel in SettingsView.axaml.</summary>
    public string ElementName { get; } = "Section" + Key;
}

/// <summary>The Settings page groups, in page order.</summary>
public static class SettingsSections
{
    public static readonly SettingsSection General = new("General", "General");
    public static readonly SettingsSection Appearance = new("Appearance", "Appearance");
    public static readonly SettingsSection Leagues = new("Leagues", "Leagues");
    public static readonly SettingsSection Shortcuts = new("Shortcuts", "Keyboard shortcuts");
    public static readonly SettingsSection Chat = new("Chat", "Chat");
    public static readonly SettingsSection Trade = new("Trade", "Trade");
    public static readonly SettingsSection Whispers = new("Whispers", "Trade whispers");
    public static readonly SettingsSection MapModifiers = new("MapModifiers", "Map modifiers");
    public static readonly SettingsSection Disenchantment = new("Disenchantment", "Disenchantment");
    public static readonly SettingsSection Updates = new("Updates", "Updates");

    public static IReadOnlyList<SettingsSection> All { get; } =
        [General, Appearance, Leagues, Shortcuts, Chat, Trade, Whispers, MapModifiers, Disenchantment, Updates];

    /// <summary>
    /// Vertical scroll offset that puts a section's top edge <paramref name="inset"/> below the top of the viewport,
    /// clamped to the scrollable range so sections near the end simply scroll to the bottom.
    /// </summary>
    public static double ScrollOffset(double sectionTop, double extent, double viewport, double inset = 0)
    {
        var max = Math.Max(0, extent - viewport);
        return Math.Clamp(sectionTop - inset, 0, max);
    }
}

/// <summary>Shows and hides an expandable item's children inside a flat navigation list.</summary>
public static class NavigationList
{
    /// <summary>Inserts <paramref name="children"/> right after <paramref name="parent"/>; no-op when already shown.</summary>
    public static bool InsertChildren<T>(IList<T> items, T parent, IReadOnlyList<T> children)
        where T : class
    {
        var index = items.IndexOf(parent);
        if (index < 0 || children.Count == 0 || ChildrenShown(items, index, children))
        {
            return false;
        }

        for (var i = 0; i < children.Count; i++)
        {
            items.Insert(index + 1 + i, children[i]);
        }

        return true;
    }

    /// <summary>Removes the children shown right after <paramref name="parent"/>; no-op when already hidden.</summary>
    public static bool RemoveChildren<T>(IList<T> items, T parent, IReadOnlyList<T> children)
        where T : class
    {
        var index = items.IndexOf(parent);
        if (index < 0 || children.Count == 0 || !ChildrenShown(items, index, children))
        {
            return false;
        }

        // Last to first: each removal then only shifts the rows after the block.
        for (var i = children.Count - 1; i >= 0; i--)
        {
            items.RemoveAt(index + 1 + i);
        }

        return true;
    }

    private static bool ChildrenShown<T>(IList<T> items, int parentIndex, IReadOnlyList<T> children)
        where T : class =>
        parentIndex + 1 < items.Count && ReferenceEquals(items[parentIndex + 1], children[0]);
}

/// <summary>
/// The latest "scroll to this group" request. It is held until a view takes it, so a jump requested while the page
/// is still being created is applied once that view has been laid out.
/// </summary>
public sealed class SectionRequest
{
    public event EventHandler? Requested;

    public SettingsSection? Pending { get; private set; }

    public void Request(SettingsSection section)
    {
        Pending = section;
        Requested?.Invoke(this, EventArgs.Empty);
    }

    public SettingsSection? Take()
    {
        var section = Pending;
        Pending = null;
        return section;
    }
}
