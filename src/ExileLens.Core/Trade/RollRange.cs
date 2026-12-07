using ExileLens.Core.Items;

namespace ExileLens.Core.Trade;

/// <summary>
/// The overlay's "roll range": every modifier minimum as a share of the item's own roll, changed for all rows at once
/// to widen (or tighten) a search to similar items. Same bounds and step as the "modifier minimum" setting.
/// </summary>
public static class RollRange
{
    public const double MinPercent = 50;
    public const double MaxPercent = 100;
    public const double StepPercent = 5;

    /// <summary>A rolled stat searched by a minimum (not an option stat, a mercenary line or a temple room).</summary>
    public static bool Applies(SearchFilter filter) =>
        filter.Kind == FilterKind.Stat && filter.OptionId is null && filter.RolledValue is not null;

    /// <summary>Any row (or line of a hybrid row) the range can change.</summary>
    public static bool Any(IReadOnlyList<SearchFilter> filters)
    {
        foreach (var f in filters)
        {
            if (Applies(f))
            {
                return true;
            }

            foreach (var line in f.Extra)
            {
                if (Applies(line))
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>
    /// The range the default filters were built with: uniques search from their exact rolls, everything else from the
    /// setting (snapped to the slider's bounds and step).
    /// </summary>
    public static double DefaultPercent(ParsedItem item, double settingPercent) =>
        item.Rarity == ItemRarity.Unique ? MaxPercent : Snap(settingPercent);

    /// <summary>Clamps to [<see cref="MinPercent"/>, <see cref="MaxPercent"/>] and rounds to the step.</summary>
    public static double Snap(double percent)
    {
        if (!double.IsFinite(percent))
        {
            return MaxPercent;
        }

        var clamped = Math.Clamp(percent, MinPercent, MaxPercent);
        return Math.Round(clamped / StepPercent, MidpointRounding.AwayFromZero) * StepPercent;
    }

    /// <summary>The minimum of one roll at the given range: the roll itself at 100%.</summary>
    public static double MinFor(double rolled, double percent) =>
        percent >= MaxPercent ? rolled : TradeQueryBuilder.RoundMin(rolled, percent);

    /// <summary>
    /// Sets the minimum of every rolled stat (hybrid lines included) to <paramref name="percent"/> of its roll, overriding
    /// minimums typed by hand. Returns whether a searched minimum changed, i.e. whether the search must run again.
    /// </summary>
    public static bool Apply(IReadOnlyList<SearchFilter> filters, double percent)
    {
        percent = Snap(percent);
        var searchedChanged = false;
        foreach (var f in filters)
        {
            var changed = Set(f, percent);
            foreach (var line in f.Extra)
            {
                changed |= Set(line, percent);
            }

            searchedChanged |= changed && f.Enabled;
        }

        return searchedChanged;
    }

    private static bool Set(SearchFilter filter, double percent)
    {
        if (!Applies(filter))
        {
            return false;
        }

        var min = MinFor(filter.RolledValue!.Value, percent);
        if (filter.Min == min)
        {
            return false;
        }

        filter.Min = min;
        return true;
    }
}
