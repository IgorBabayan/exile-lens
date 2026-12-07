using System.Globalization;

namespace ExileLens.Core.Economy;

public enum TrendDirection
{
    Flat = 0,
    Up = 1,
    Down = 2,
}

/// <summary>
/// Price movement over the last days, from a poe.ninja sparkline: <see cref="Points"/> are cumulative % changes against
/// the price at the start of the window (oldest first, one per day), <see cref="TotalChangePercent"/> the change to now.
/// The price itself is proportional to 1 + p/100, so drawing the percentages draws the price curve.
/// </summary>
public sealed class PriceTrend
{
    /// <summary>Changes within ±2% are noise on market data this coarse: shown as flat.</summary>
    public const double FlatThresholdPercent = 2;

    /// <summary>Fewer points than this draw no line.</summary>
    public const int MinPoints = 2;

    private readonly double[] _points;

    private PriceTrend(double totalChangePercent, double[] points)
    {
        TotalChangePercent = totalChangePercent;
        _points = points;
    }

    public double TotalChangePercent { get; }

    public IReadOnlyList<double> Points => _points;

    /// <summary>Days the sparkline covers (one point per day).</summary>
    public int Days => _points.Length;

    public TrendDirection Direction => TotalChangePercent switch
    {
        >= FlatThresholdPercent => TrendDirection.Up,
        <= -FlatThresholdPercent => TrendDirection.Down,
        _ => TrendDirection.Flat,
    };

    /// <summary>"+12.3%", "−4%", "0%": one decimal below 10%, whole percents above; a real minus sign.</summary>
    public string ChangeText
    {
        get
        {
            var abs = Math.Abs(TotalChangePercent);
            var text = abs.ToString(abs < 10 ? "0.#" : "0", CultureInfo.InvariantCulture);
            return text == "0" ? "0%" : string.Concat(TotalChangePercent > 0 ? "+" : "−", text, "%");
        }
    }

    /// <summary>
    /// Builds a trend from sparkline values. Missing days (null, non-finite) repeat the previous day; leading gaps are
    /// dropped. A missing total is the last point. Null when fewer than <see cref="MinPoints"/> days are known.
    /// </summary>
    public static PriceTrend? FromSparkline(double? totalChangePercent, ReadOnlySpan<double?> data)
    {
        var points = new double[data.Length];
        var count = 0;
        double? last = null;
        foreach (var d in data)
        {
            if (d is { } v && double.IsFinite(v))
            {
                last = v;
            }

            if (last is { } p)
            {
                points[count++] = p;
            }
        }

        if (count < MinPoints)
        {
            return null;
        }

        if (count < points.Length)
        {
            Array.Resize(ref points, count);
        }

        var total = totalChangePercent is { } t && double.IsFinite(t) ? t : points[^1];
        return new PriceTrend(total, points);
    }

    /// <summary>
    /// Points of the curve inside a <paramref name="width"/> × <paramref name="height"/> box (y grows downwards, highest
    /// price at the top). A flat series is drawn through the middle.
    /// </summary>
    public (double X, double Y)[] Project(double width, double height)
    {
        var min = _points[0];
        var max = min;
        foreach (var p in _points)
        {
            min = Math.Min(min, p);
            max = Math.Max(max, p);
        }

        var span = max - min;
        var step = width / (_points.Length - 1);
        var result = new (double X, double Y)[_points.Length];
        for (var i = 0; i < _points.Length; i++)
        {
            var y = span > 0 ? height - ((_points[i] - min) / span * height) : height / 2;
            result[i] = (i * step, y);
        }

        return result;
    }
}
