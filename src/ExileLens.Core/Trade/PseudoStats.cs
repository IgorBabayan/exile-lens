using System.Collections.Frozen;
using System.Globalization;
using ExileLens.Core.Items;

namespace ExileLens.Core.Trade;

/// <summary>
/// Totals the trade site sums across all modifier lines of an item ("+#% total Elemental Resistance", "+# total maximum Life").
/// Rare gear is priced by these totals, not by which line carries the stat, so searching them matches far more comparable
/// listings than the exact lines. One pass over the modifiers, fixed-size accumulators, no per-line allocations.
/// </summary>
internal static class PseudoStats
{
    [Flags]
    internal enum Part : ushort
    {
        None = 0,
        Fire = 1 << 0,
        Cold = 1 << 1,
        Lightning = 1 << 2,
        Chaos = 1 << 3,
        Strength = 1 << 4,
        Dexterity = 1 << 5,
        Intelligence = 1 << 6,
        Life = 1 << 7,
        Mana = 1 << 8,
        Elemental = Fire | Cold | Lightning,
    }

    private const int PartCount = 9;

    /// <summary>Normalized source line (case-insensitive, sign dropped) → the totals it adds its value to.</summary>
    private static readonly FrozenDictionary<string, Part> Sources = new Dictionary<string, Part>(StringComparer.OrdinalIgnoreCase)
    {
        ["#% to Fire Resistance"] = Part.Fire,
        ["#% to Cold Resistance"] = Part.Cold,
        ["#% to Lightning Resistance"] = Part.Lightning,
        ["#% to Chaos Resistance"] = Part.Chaos,
        ["#% to Fire and Cold Resistances"] = Part.Fire | Part.Cold,
        ["#% to Fire and Lightning Resistances"] = Part.Fire | Part.Lightning,
        ["#% to Cold and Lightning Resistances"] = Part.Cold | Part.Lightning,
        ["#% to Fire and Chaos Resistances"] = Part.Fire | Part.Chaos,
        ["#% to Cold and Chaos Resistances"] = Part.Cold | Part.Chaos,
        ["#% to Lightning and Chaos Resistances"] = Part.Lightning | Part.Chaos,
        ["#% to all Elemental Resistances"] = Part.Elemental,
        ["#% to All Resistances"] = Part.Elemental | Part.Chaos,
        ["# to maximum Life"] = Part.Life,
        ["# to maximum Mana"] = Part.Mana,
        ["# to Strength"] = Part.Strength,
        ["# to Dexterity"] = Part.Dexterity,
        ["# to Intelligence"] = Part.Intelligence,
        ["# to Strength and Dexterity"] = Part.Strength | Part.Dexterity,
        ["# to Strength and Intelligence"] = Part.Strength | Part.Intelligence,
        ["# to Dexterity and Intelligence"] = Part.Dexterity | Part.Intelligence,
        ["# to all Attributes"] = Part.Strength | Part.Dexterity | Part.Intelligence,
    }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// One pseudo filter. <see cref="Pattern"/> is the normalized trade text ('+' dropped); <see cref="Label"/> the display
    /// text with '#' for the value. <see cref="Covers"/> are the parts the total stands in for when it is searched: lines made
    /// only of covered parts are left off. <see cref="MinSources"/> &gt; 1 lists the total only when it really adds lines up.
    /// </summary>
    internal sealed record Rule(string Key, string Pattern, string Label, Part Parts, Part Required, Part Covers, bool Searched, int MinSources);

    /// <summary>In overlay order: life and resistances first, the per-element and per-attribute totals after them.</summary>
    internal static readonly Rule[] Rules =
    [
        new("pseudo:life", "# total maximum Life", "+# total maximum Life", Part.Life | Part.Strength, Part.Life, Part.Life, true, 1),
        new("pseudo:mana", "# total maximum Mana", "+# total maximum Mana", Part.Mana | Part.Intelligence, Part.Mana, Part.Mana, true, 1),
        new("pseudo:ele_res", "#% total Elemental Resistance", "+#% total Elemental Resistance", Part.Elemental, Part.None, Part.Elemental, true, 1),
        new("pseudo:chaos_res", "#% total to Chaos Resistance", "+#% total to Chaos Resistance", Part.Chaos, Part.None, Part.Chaos, true, 1),
        new("pseudo:fire_res", "#% total to Fire Resistance", "+#% total to Fire Resistance", Part.Fire, Part.None, Part.None, false, 2),
        new("pseudo:cold_res", "#% total to Cold Resistance", "+#% total to Cold Resistance", Part.Cold, Part.None, Part.None, false, 2),
        new("pseudo:lightning_res", "#% total to Lightning Resistance", "+#% total to Lightning Resistance", Part.Lightning, Part.None, Part.None, false, 2),
        new("pseudo:str", "# total to Strength", "+# total to Strength", Part.Strength, Part.None, Part.None, false, 2),
        new("pseudo:dex", "# total to Dexterity", "+# total to Dexterity", Part.Dexterity, Part.None, Part.None, false, 2),
        new("pseudo:int", "# total to Intelligence", "+# total to Intelligence", Part.Intelligence, Part.None, Part.None, false, 2),
    ];

    /// <summary>Parts a modifier line adds its value to; <see cref="Part.None"/> for every other line.</summary>
    internal static Part PartsOf(ItemModifier modifier)
    {
        var pattern = modifier.Pattern;

        // "-10% to Chaos Resistance" keeps its sign in the pattern; the value is already negative.
        if (pattern.Length > 1 && pattern[0] == '-')
        {
            pattern = pattern[1..];
        }

        return Sources.TryGetValue(pattern, out var parts) ? parts : Part.None;
    }

    /// <summary>Summed values of one item, per part, with the number of lines that added to each.</summary>
    internal readonly struct Totals
    {
        private readonly double[] _values;
        private readonly int[] _sources;

        private Totals(double[] values, int[] sources)
        {
            _values = values;
            _sources = sources;
        }

        public bool IsEmpty => _values is null;

        public static Totals Of(IReadOnlyList<ItemModifier> modifiers)
        {
            double[]? values = null;
            int[]? sources = null;
            for (var i = 0; i < modifiers.Count; i++)
            {
                var mod = modifiers[i];
                var parts = PartsOf(mod);
                if (parts == Part.None || mod.PrimaryValue is not { } value)
                {
                    continue;
                }

                values ??= new double[PartCount];
                sources ??= new int[PartCount];
                for (var bit = 0; bit < PartCount; bit++)
                {
                    if (((int)parts & (1 << bit)) != 0)
                    {
                        values[bit] += value;
                        sources[bit]++;
                    }
                }
            }

            return values is null ? default : new Totals(values, sources!);
        }

        /// <summary>Sum of the parts (a line adding to several parts counts once per part, as the trade site sums them).</summary>
        public double Sum(Part parts)
        {
            double sum = 0;
            for (var bit = 0; bit < PartCount; bit++)
            {
                if (((int)parts & (1 << bit)) != 0)
                {
                    sum += _values[bit];
                }
            }

            return sum;
        }

        /// <summary>Lines adding to any of the parts (largest per-part count: a line spanning parts is not counted twice).</summary>
        public int Sources(Part parts)
        {
            var max = 0;
            for (var bit = 0; bit < PartCount; bit++)
            {
                if (((int)parts & (1 << bit)) != 0)
                {
                    max = Math.Max(max, _sources[bit]);
                }
            }

            return max;
        }

        public bool Has(Part part) => Sources(part) > 0;
    }

    /// <summary>
    /// Value of one rule's total. Life and mana include what attributes grant (PoE 1: ½ life per Strength, ½ mana per
    /// Intelligence; PoE 2: 2 each), as the trade site's totals do.
    /// </summary>
    internal static double Value(Rule rule, Totals totals, TradeFilterLayout layout) => rule.Key switch
    {
        "pseudo:life" => totals.Sum(Part.Life) + (totals.Sum(Part.Strength) * layout.PseudoLifePerStrength),
        "pseudo:mana" => totals.Sum(Part.Mana) + (totals.Sum(Part.Intelligence) * layout.PseudoManaPerIntelligence),
        _ => totals.Sum(rule.Parts),
    };

    /// <summary>"+#% total Elemental Resistance" with 112 → "+112% total Elemental Resistance"; halves keep one decimal.</summary>
    internal static string FormatLabel(string label, double value) =>
        label.Replace("#", value.ToString(value % 1 == 0 ? "0" : "0.#", CultureInfo.InvariantCulture), StringComparison.Ordinal);
}
