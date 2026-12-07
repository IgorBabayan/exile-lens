using System.Collections.Frozen;
using System.Globalization;
using System.Text.Json;

namespace ExileLens.Application.Localization;

/// <summary>A UI language: settings code ("uk") and its name in that language ("Українська").</summary>
public sealed record LanguageOption(string Code, string NativeName);

/// <summary>Plural category of a count, as Ukrainian and Russian need three forms ("1 лот", "2 лоти", "5 лотів").</summary>
public enum PluralForm
{
    One,
    Few,
    Many,
}

/// <summary>
/// One language's string table, falling back to English for any key it lacks and to the key itself when English lacks
/// it too (a visible, never-crashing miss). Tables are embedded JSON, read once into frozen dictionaries.
/// </summary>
public sealed class Localizer
{
    public const string DefaultCode = "en";

    private readonly FrozenDictionary<string, string> _strings;
    private readonly FrozenDictionary<string, string> _fallback;

    private Localizer(string code, FrozenDictionary<string, string> strings, FrozenDictionary<string, string> fallback)
    {
        Code = code;
        _strings = strings;
        _fallback = fallback;
    }

    public string Code { get; }

    /// <summary>The supported languages, English first.</summary>
    public static IReadOnlyList<LanguageOption> Languages { get; } =
    [
        new("en", "English"),
        new("uk", "Українська"),
        new("ru", "Русский"),
    ];

    /// <summary>The language for a settings code; unknown or empty codes give English.</summary>
    public static Localizer Load(string? code)
    {
        var known = Languages.FirstOrDefault(l => string.Equals(l.Code, code, StringComparison.OrdinalIgnoreCase))?.Code ?? DefaultCode;
        var english = Table(DefaultCode);
        return new Localizer(known, known == DefaultCode ? english : Table(known), english);
    }

    /// <summary>Raw table of one language (tests compare them key by key).</summary>
    public static FrozenDictionary<string, string> Table(string code)
    {
        var name = $"ExileLens.Localization.{code}.json";
        using var stream = typeof(Localizer).Assembly.GetManifestResourceStream(name)
            ?? throw new InvalidOperationException($"Missing string table {name}.");
        using var doc = JsonDocument.Parse(stream);
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var p in doc.RootElement.EnumerateObject())
        {
            map[p.Name] = p.Value.GetString() ?? string.Empty;
        }

        return map.ToFrozenDictionary(StringComparer.Ordinal);
    }

    public string this[string key] => _strings.TryGetValue(key, out var s) || _fallback.TryGetValue(key, out s) ? s : key;

    /// <summary>The string with its {0}… placeholders filled (numbers in invariant format, like the rest of the UI).</summary>
    public string Format(string key, params object?[] args) => string.Format(CultureInfo.InvariantCulture, this[key], args);

    /// <summary>"{key}.one/.few/.many" chosen for <paramref name="count"/>, formatted with the count as {0}.</summary>
    public string Plural(string key, long count, params object?[] more)
    {
        var form = FormOf(Code, count) switch
        {
            PluralForm.One => ".one",
            PluralForm.Few => ".few",
            _ => ".many",
        };
        var args = new object?[more.Length + 1];
        args[0] = count;
        more.CopyTo(args, 1);
        return string.Format(CultureInfo.InvariantCulture, this[key + form], args);
    }

    /// <summary>
    /// CLDR cardinal rules: English one/other; Ukrainian and Russian one (1, 21, 101…), few (2–4, 22–24…), many (the
    /// rest, including 11–14).
    /// </summary>
    public static PluralForm FormOf(string code, long count)
    {
        var n = Math.Abs(count);
        if (code is not ("uk" or "ru"))
        {
            return n == 1 ? PluralForm.One : PluralForm.Many;
        }

        var mod10 = n % 10;
        var mod100 = n % 100;
        if (mod10 == 1 && mod100 != 11)
        {
            return PluralForm.One;
        }

        return mod10 is >= 2 and <= 4 && mod100 is not (>= 12 and <= 14) ? PluralForm.Few : PluralForm.Many;
    }
}

/// <summary>
/// The UI language in use, set once at start-up from the settings (a change applies after a restart, so views never
/// need to re-read their strings). English until then.
/// </summary>
public static class Loc
{
    private static volatile Localizer _current = Localizer.Load(Localizer.DefaultCode);

    public static Localizer Current => _current;

    public static void Use(string? code) => _current = Localizer.Load(code);

    public static string T(string key) => _current[key];

    public static string F(string key, params object?[] args) => _current.Format(key, args);

    public static string P(string key, long count, params object?[] more) => _current.Plural(key, count, more);
}
