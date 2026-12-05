using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;

namespace ExileLens.App.ViewModels;

// Kept free of Avalonia and MVVM Toolkit types so the test project can compile it directly.

/// <summary>
/// An <see cref="ObservableCollection{T}"/> whose whole content can be swapped with a single Reset notification.
/// Clear() followed by Add() per row raises one CollectionChanged per row, and each makes the bound list update its
/// layout: thousands of history rows on every search keystroke. <see cref="ReplaceAll"/> raises one event instead.
/// </summary>
public sealed class BulkObservableCollection<T> : ObservableCollection<T>
{
    private static readonly PropertyChangedEventArgs CountChanged = new(nameof(Count));
    private static readonly PropertyChangedEventArgs IndexerChanged = new("Item[]");
    private static readonly NotifyCollectionChangedEventArgs ResetArgs = new(NotifyCollectionChangedAction.Reset);

    /// <summary>Replaces every item with <paramref name="items"/>; no notification when both are empty.</summary>
    public void ReplaceAll(IEnumerable<T> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        CheckReentrancy();
        var hadItems = Items.Count > 0;
        Items.Clear();
        foreach (var item in items)
        {
            Items.Add(item);
        }

        if (!hadItems && Items.Count == 0)
        {
            return;
        }

        OnPropertyChanged(CountChanged);
        OnPropertyChanged(IndexerChanged);
        OnCollectionChanged(ResetArgs);
    }
}
