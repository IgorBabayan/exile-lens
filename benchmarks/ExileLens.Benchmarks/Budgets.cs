using System.Globalization;
using System.Text;
using System.Text.Json;

namespace ExileLens.Benchmarks;

// Kept free of BenchmarkDotNet types so the test project can compile it directly.

/// <summary>Upper bounds of one benchmark: bytes allocated per operation, and mean time per operation.</summary>
public sealed record BenchmarkBudget(long MaxAllocatedBytes, double MaxMeanMicroseconds);

/// <summary>What a run measured for one benchmark ("Class.Method").</summary>
public sealed record BenchmarkMeasurement(string Name, long? AllocatedBytes, double? MeanMicroseconds);

/// <summary>A budget broken, or a benchmark with no budget / a budget with no result.</summary>
public sealed record BudgetViolation(string Name, string Reason);

/// <summary>
/// Performance budgets checked after a benchmark run (CI). Allocations are deterministic, so their budget is tight;
/// time on shared runners varies, so its ceiling is generous and only catches real regressions (an accidental O(n²),
/// a lost cache). Every benchmark needs a budget and every budget a result, so neither can go stale silently.
/// </summary>
public static class Budgets
{
    /// <summary>budgets.json: { "Class.Method": { "maxAllocatedBytes": 1024, "maxMeanMicroseconds": 50 } }.</summary>
    public static IReadOnlyDictionary<string, BenchmarkBudget> Parse(string json)
    {
        using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        var result = new Dictionary<string, BenchmarkBudget>(StringComparer.Ordinal);
        foreach (var p in doc.RootElement.EnumerateObject())
        {
            result[p.Name] = new BenchmarkBudget(
                p.Value.GetProperty("maxAllocatedBytes").GetInt64(),
                p.Value.GetProperty("maxMeanMicroseconds").GetDouble());
        }

        return result;
    }

    public static IReadOnlyList<BudgetViolation> Check(IReadOnlyDictionary<string, BenchmarkBudget> budgets, IReadOnlyList<BenchmarkMeasurement> measured)
    {
        var violations = new List<BudgetViolation>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var m in measured)
        {
            seen.Add(m.Name);
            if (!budgets.TryGetValue(m.Name, out var budget))
            {
                violations.Add(new BudgetViolation(m.Name, "no budget: add it to budgets.json"));
                continue;
            }

            if (m.AllocatedBytes is not { } bytes || m.MeanMicroseconds is not { } mean)
            {
                violations.Add(new BudgetViolation(m.Name, "the benchmark produced no result"));
                continue;
            }

            if (bytes > budget.MaxAllocatedBytes)
            {
                violations.Add(new BudgetViolation(m.Name, string.Create(CultureInfo.InvariantCulture, $"allocates {bytes} B per operation, budget {budget.MaxAllocatedBytes} B")));
            }

            if (mean > budget.MaxMeanMicroseconds)
            {
                violations.Add(new BudgetViolation(m.Name, string.Create(CultureInfo.InvariantCulture, $"takes {mean:0.###} µs, budget {budget.MaxMeanMicroseconds:0.###} µs")));
            }
        }

        foreach (var name in budgets.Keys)
        {
            if (!seen.Contains(name))
            {
                violations.Add(new BudgetViolation(name, "budgeted but not run: remove it or fix the benchmark"));
            }
        }

        return violations;
    }

    /// <summary>Markdown table of the run against the budgets, for the job summary.</summary>
    public static string Report(IReadOnlyDictionary<string, BenchmarkBudget> budgets, IReadOnlyList<BenchmarkMeasurement> measured, IReadOnlyList<BudgetViolation> violations)
    {
        var failed = violations.Select(v => v.Name).ToHashSet(StringComparer.Ordinal);
        var sb = new StringBuilder();
        sb.AppendLine(violations.Count == 0 ? "### Benchmarks within budget" : $"### {violations.Count} benchmark budget violation(s)");
        sb.AppendLine();
        sb.AppendLine("| Benchmark | Allocated | Budget | Mean | Budget | |");
        sb.AppendLine("|---|---:|---:|---:|---:|:-:|");
        foreach (var m in measured.OrderBy(m => m.Name, StringComparer.Ordinal))
        {
            budgets.TryGetValue(m.Name, out var b);
            sb.Append(CultureInfo.InvariantCulture, $"| {m.Name} | {m.AllocatedBytes?.ToString(CultureInfo.InvariantCulture) ?? "–"} B | {b?.MaxAllocatedBytes.ToString(CultureInfo.InvariantCulture) ?? "–"} B ");
            sb.Append(CultureInfo.InvariantCulture, $"| {m.MeanMicroseconds?.ToString("0.###", CultureInfo.InvariantCulture) ?? "–"} µs | {b?.MaxMeanMicroseconds.ToString("0.###", CultureInfo.InvariantCulture) ?? "–"} µs ");
            sb.AppendLine(failed.Contains(m.Name) ? "| ❌ |" : "| ✅ |");
        }

        if (violations.Count > 0)
        {
            sb.AppendLine();
            foreach (var v in violations)
            {
                sb.AppendLine(CultureInfo.InvariantCulture, $"- **{v.Name}**: {v.Reason}");
            }
        }

        return sb.ToString();
    }

    /// <summary>Removes "--name value" from the arguments and returns the value; null when absent.</summary>
    public static string? TakeOption(ref string[] args, string name)
    {
        var i = Array.FindIndex(args, a => a.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (i < 0 || i + 1 >= args.Length)
        {
            return null;
        }

        var value = args[i + 1];
        args = [.. args[..i], .. args[(i + 2)..]];
        return value;
    }
}
