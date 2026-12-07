using System.Text;

namespace ExileLens.Core.Maps;

/// <summary>One modifier in a stash search: the shortest fragment of its text that no other known text contains.</summary>
public sealed record MapRegexTerm(string ModifierId, string Description, string Token, DangerLevel Level);

/// <summary>
/// A stash / map device search that hides maps with the profile's dangerous modifiers ("!a|b|c"). Terms that did not fit
/// the game's search length are listed in <see cref="Skipped"/>; modifiers whose whole text also occurs in a kept
/// modifier cannot be told apart and are listed in <see cref="Unmatchable"/>.
/// </summary>
public sealed record MapSearchRegexResult(
    string Text,
    IReadOnlyList<MapRegexTerm> Included,
    IReadOnlyList<MapRegexTerm> Skipped,
    IReadOnlyList<MapModifierDefinition> Unmatchable)
{
    public bool IsEmpty => Included.Count == 0;
}

/// <summary>
/// Builds the in-game search that excludes maps carrying modifiers of a profile's chosen levels. Each modifier is
/// represented by its shortest fragment (letters, spaces and apostrophes only, so no regex escaping) that appears in
/// no modifier the user keeps and in no common map text, so the search never hides a map for a modifier it should
/// keep. Fragments may match other excluded modifiers: that only hides maps that were to be hidden anyway.
/// One lowercase haystack of the kept texts, span searches, no per-candidate allocation.
/// </summary>
public static class MapSearchRegex
{
    /// <summary>Longest search the game's stash and map device accept, quotes included.</summary>
    public const int MaxLength = 50;

    /// <summary>Fewest letters in a fragment: shorter ones match too much incidental text (map names, flavour).</summary>
    internal const int MinTokenLength = 4;

    /// <summary>Upper bound of the fragment search; longer fragments would not leave room for other terms anyway.</summary>
    internal const int MaxTokenLength = 24;

    /// <summary>Fragments up to this many letters longer than a modifier's shortest one are weighed for sharing.</summary>
    internal const int CandidateSlack = 4;

    /// <summary>
    /// Text every map or waystone copy carries besides its modifiers (properties, headers, usage text). A fragment found
    /// here would match every map.
    /// </summary>
    internal static readonly string[] CommonMapText =
    [
        "Item Class: Maps", "Item Class: Waystones", "Rarity: Normal", "Rarity: Magic", "Rarity: Rare", "Rarity: Unique",
        "Map Tier", "Waystone Tier", "Item Quantity", "Item Rarity", "Monster Pack Size", "More Currency", "More Scarabs",
        "More Maps", "More Divination Cards", "Waystone Drop Chance", "Revives Available", "Monster Effectiveness",
        "Quality", "Item Level", "Corrupted", "Unidentified", "Map Device",
        "Travel to this Map by using it in a personal Map Device. Maps can only be used once.",
        "Can be used in a Map Device, allowing you to enter a Map. Waystones can only be used once.",
        "Area is influenced by", "Delirium", "Fractured Item", "Mirrored",
    ];

    /// <summary>
    /// Search hiding maps with any modifier at <paramref name="minimum"/> level or above (Warning or Dangerous) in the
    /// profile. Fragments are picked greedily by modifiers hidden per character (one fragment can cover several
    /// modifiers), dangerous modifiers before warning ones, until <paramref name="maxLength"/> is reached.
    /// </summary>
    public static MapSearchRegexResult Build(
        IReadOnlyList<MapModifierDefinition> modifiers,
        ModifierProfile profile,
        DangerLevel minimum = DangerLevel.Dangerous,
        int maxLength = MaxLength)
    {
        var classified = new (MapModifierDefinition, DangerLevel)[modifiers.Count];
        for (var i = 0; i < classified.Length; i++)
        {
            var d = modifiers[i];
            classified[i] = (d, profile.Rules.TryGetValue(d.Id, out var rule) ? rule.Level : DangerLevel.Unclassified);
        }

        return Build(classified, minimum, maxLength);
    }

    /// <summary>Same as the profile overload, from modifiers already paired with their level.</summary>
    public static MapSearchRegexResult Build(
        IReadOnlyList<(MapModifierDefinition Definition, DangerLevel Level)> classified,
        DangerLevel minimum = DangerLevel.Dangerous,
        int maxLength = MaxLength)
    {
        if (minimum is not (DangerLevel.Warning or DangerLevel.Dangerous))
        {
            throw new ArgumentOutOfRangeException(nameof(minimum), minimum, "Only warning or dangerous modifiers are hidden.");
        }

        var targets = new List<(MapModifierDefinition Definition, DangerLevel Level)>();
        var kept = new StringBuilder(4096);
        foreach (var text in CommonMapText)
        {
            kept.Append(text.ToLowerInvariant()).Append('\n');
        }

        foreach (var (d, level) in classified)
        {
            if (level >= minimum)
            {
                targets.Add((d, level));
            }
            else
            {
                kept.Append(d.Pattern.ToLowerInvariant()).Append('\n');
            }
        }

        var haystack = kept.ToString();
        var texts = new List<string>(targets.Count);
        var levels = new List<DangerLevel>(targets.Count);
        var defs = new List<MapModifierDefinition>(targets.Count);
        var own = new List<string>(targets.Count);
        var unmatchable = new List<MapModifierDefinition>();
        foreach (var (definition, level) in targets)
        {
            var text = definition.Pattern.ToLowerInvariant();
            if (ShortestToken(text, haystack) is { } token)
            {
                texts.Add(text);
                levels.Add(level);
                defs.Add(definition);
                own.Add(token);
            }
            else
            {
                unmatchable.Add(definition);
            }
        }

        var candidates = Candidates(texts, own, haystack);
        var covering = new string?[texts.Count];
        var chosen = new List<string>(8);
        var length = 3; // the quotes and the '!'
        while (true)
        {
            // Dangerous modifiers are covered before any warning one is considered.
            var hasDangerous = false;
            for (var i = 0; i < texts.Count; i++)
            {
                hasDangerous |= covering[i] is null && levels[i] == DangerLevel.Dangerous;
            }

            string? best = null;
            double bestScore = 0;
            foreach (var (token, covers) in candidates)
            {
                var cost = token.Length + (chosen.Count > 0 ? 1 : 0);
                if (length + cost > maxLength)
                {
                    continue;
                }

                var gain = 0;
                foreach (var i in covers)
                {
                    if (covering[i] is null && (!hasDangerous || levels[i] == DangerLevel.Dangerous))
                    {
                        gain++;
                    }
                }

                if (gain == 0)
                {
                    continue;
                }

                // Most modifiers per character; shorter, then alphabetical, on ties (deterministic output).
                var score = (double)gain / cost;
                if (best is null || score > bestScore
                    || (score == bestScore && (token.Length < best.Length || (token.Length == best.Length && string.CompareOrdinal(token, best) < 0))))
                {
                    best = token;
                    bestScore = score;
                }
            }

            if (best is null)
            {
                if (hasDangerous && WarningsLeft(covering, levels))
                {
                    // No room for the remaining dangerous modifiers: fill what is left with warnings.
                    MarkSkippedDangerous(covering, levels);
                    continue;
                }

                break;
            }

            length += best.Length + (chosen.Count > 0 ? 1 : 0);
            chosen.Add(best);
            foreach (var i in candidates[best])
            {
                covering[i] ??= best;
            }
        }

        var included = new List<MapRegexTerm>(texts.Count);
        var skipped = new List<MapRegexTerm>();
        var order = Enumerable.Range(0, texts.Count)
            .OrderByDescending(i => levels[i])
            .ThenBy(i => defs[i].Id, StringComparer.Ordinal);
        foreach (var i in order)
        {
            if (covering[i] is { Length: > 0 } token)
            {
                included.Add(new MapRegexTerm(defs[i].Id, defs[i].Description, token, levels[i]));
            }
            else
            {
                skipped.Add(new MapRegexTerm(defs[i].Id, defs[i].Description, own[i], levels[i]));
            }
        }

        var result = chosen.Count == 0 ? string.Empty : string.Concat("\"!", string.Join('|', chosen), "\"");
        return new MapSearchRegexResult(result, included, skipped, unmatchable);
    }

    /// <summary>Marker for a dangerous modifier that no longer fits, so the warning pass can run.</summary>
    private static void MarkSkippedDangerous(string?[] covering, List<DangerLevel> levels)
    {
        for (var i = 0; i < covering.Length; i++)
        {
            if (covering[i] is null && levels[i] == DangerLevel.Dangerous)
            {
                covering[i] = string.Empty;
            }
        }
    }

    private static bool WarningsLeft(string?[] covering, List<DangerLevel> levels)
    {
        for (var i = 0; i < covering.Length; i++)
        {
            if (covering[i] is null && levels[i] != DangerLevel.Dangerous)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Every usable fragment of the hidden modifiers (up to <see cref="CandidateSlack"/> letters longer than each one's
    /// shortest), with the hidden modifiers whose text contains it. A fragment absent from the kept text is safe for all.
    /// </summary>
    private static Dictionary<string, List<int>> Candidates(List<string> texts, List<string> own, string haystack)
    {
        var candidates = new Dictionary<string, List<int>>(StringComparer.Ordinal);
        var lookup = candidates.GetAlternateLookup<ReadOnlySpan<char>>();
        var hay = haystack.AsSpan();
        for (var t = 0; t < texts.Count; t++)
        {
            var span = texts[t].AsSpan();
            var longest = Math.Min(Math.Min(MaxTokenLength, span.Length), own[t].Length + CandidateSlack);
            for (var length = own[t].Length; length <= longest; length++)
            {
                for (var start = 0; start + length <= span.Length; start++)
                {
                    var candidate = span.Slice(start, length);
                    if (lookup.ContainsKey(candidate) || !IsTokenText(candidate) || hay.IndexOf(candidate, StringComparison.Ordinal) >= 0)
                    {
                        continue;
                    }

                    var covers = new List<int>(2);
                    for (var i = 0; i < texts.Count; i++)
                    {
                        if (texts[i].AsSpan().IndexOf(candidate, StringComparison.Ordinal) >= 0)
                        {
                            covers.Add(i);
                        }
                    }

                    lookup[candidate] = covers;
                }
            }
        }

        return candidates;
    }

    /// <summary>
    /// Shortest fragment of <paramref name="text"/> (lowercase) not found in <paramref name="haystack"/>, leftmost on ties.
    /// Fragments hold at least <see cref="MinTokenLength"/> letters, plus apostrophes and inner spaces. Null when every fragment also occurs in the haystack.
    /// </summary>
    internal static string? ShortestToken(string text, string haystack)
    {
        var span = text.AsSpan();
        var hay = haystack.AsSpan();
        var longest = Math.Min(MaxTokenLength, span.Length);
        for (var length = MinTokenLength; length <= longest; length++)
        {
            for (var start = 0; start + length <= span.Length; start++)
            {
                var candidate = span.Slice(start, length);
                if (IsTokenText(candidate) && hay.IndexOf(candidate, StringComparison.Ordinal) < 0)
                {
                    return candidate.ToString();
                }
            }
        }

        return null;
    }

    private static bool IsTokenText(ReadOnlySpan<char> candidate)
    {
        if (candidate[0] == ' ' || candidate[^1] == ' ')
        {
            return false;
        }

        var letters = 0;
        foreach (var c in candidate)
        {
            if (char.IsAsciiLetterLower(c))
            {
                letters++;
            }
            else if (c is not (' ' or '\''))
            {
                return false;
            }
        }

        // "e e" or "f l" are unique among known modifiers but hit map names and other text far too easily.
        return letters >= MinTokenLength;
    }
}
