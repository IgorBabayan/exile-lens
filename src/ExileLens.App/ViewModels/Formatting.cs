using System.Diagnostics;
using System.Globalization;
using ExileLens.Application.Localization;
using ExileLens.Core.Economy;

namespace ExileLens.App.ViewModels;

internal static class Formatting
{
    public static string Amount(decimal value) => CurrencyAmount.Format(value);

    /// <summary>Whole quantity with thousands separators, e.g. 2,822,225.</summary>
    public static string Count(long value) => value.ToString("N0", CultureInfo.InvariantCulture);

    public static string Range(decimal low, decimal high) =>
        low == high || Amount(low) == Amount(high) ? Amount(low) : $"{Amount(low)}–{Amount(high)}";

    /// <summary>"Exalted Orb" → "Exalted Orbs", "Orb of Fusing" → "Orbs of Fusing", "Regal Shard" → "Regal Shards".</summary>
    public static string Plural(string name, decimal quantity)
    {
        if (quantity == 1m)
        {
            return name;
        }

        if (name.StartsWith("Orb of ", StringComparison.Ordinal))
        {
            return "Orbs of " + name["Orb of ".Length..];
        }

        foreach (var suffix in (string[])["Orb", "Shard", "Scrap", "Whetstone", "Etcher", "Bauble", "Prism", "Fragment", "Splinter"])
        {
            if (name.EndsWith(suffix, StringComparison.Ordinal))
            {
                return name + "s";
            }
        }

        return name;
    }

    public static string Age(DateTimeOffset at, DateTimeOffset now)
    {
        if (at == DateTimeOffset.MinValue)
        {
            return Loc.T(Texts.AgeUnknown);
        }

        var age = now - at;
        return age.TotalSeconds switch
        {
            < 60 => Loc.T(Texts.AgeJustNow),
            < 3600 => Loc.F(Texts.AgeMinutes, (int)age.TotalMinutes),
            < 86400 => Loc.F(Texts.AgeHours, (int)age.TotalHours),
            _ => Loc.F(Texts.AgeDays, (int)age.TotalDays),
        };
    }

    public static string Confidence(EstimateConfidence c) => c switch
    {
        EstimateConfidence.High => Loc.T(Texts.ConfidenceHigh),
        EstimateConfidence.Medium => Loc.T(Texts.ConfidenceMedium),
        EstimateConfidence.Low => Loc.T(Texts.ConfidenceLow),
        _ => Loc.T(Texts.ConfidenceNone),
    };

    public static bool TryParseDouble(string? text, out double? value)
    {
        value = null;
        if (string.IsNullOrWhiteSpace(text))
        {
            return true;
        }

        if (double.TryParse(text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var v))
        {
            value = v;
            return true;
        }

        return false;
    }

    public static string? Format(double? value) => value?.ToString("0.##", CultureInfo.InvariantCulture);

    /// <summary>Opens an absolute http(s) URL in the default browser; false when refused or the shell failed.</summary>
    public static bool OpenUrl(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
        {
            return false;
        }

        try
        {
            Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true })?.Dispose();
            return true;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or PlatformNotSupportedException)
        {
            return false;
        }
    }
}
