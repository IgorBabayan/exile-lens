using System.Text.RegularExpressions;
using ExileLens.Benchmarks;

namespace ExileLens.Tests;

/// <summary>Performance budgets checked after the CI benchmark run.</summary>
[TestClass]
public sealed partial class BenchmarkBudgetTests
{
    private static readonly IReadOnlyDictionary<string, BenchmarkBudget> Sample = Budgets.Parse("""
        // comment
        {
          "A.Fast": { "maxAllocatedBytes": 100, "maxMeanMicroseconds": 2 },
          "A.Slow": { "maxAllocatedBytes": 0, "maxMeanMicroseconds": 10 },
        }
        """);

    [TestMethod]
    public void WithinBudgetPasses()
    {
        var violations = Budgets.Check(Sample, [new("A.Fast", 100, 2), new("A.Slow", 0, 9.5)]);

        Assert.AreEqual(0, violations.Count);
        StringAssert.Contains(Budgets.Report(Sample, [new("A.Fast", 100, 2), new("A.Slow", 0, 9.5)], violations), "within budget");
    }

    [TestMethod]
    public void OverAllocationOrTimeFails()
    {
        var violations = Budgets.Check(Sample, [new("A.Fast", 101, 2.5), new("A.Slow", 24, 1)]);

        Assert.AreEqual(3, violations.Count);
        StringAssert.Contains(violations.Single(v => v.Name == "A.Slow").Reason, "allocates 24 B");
        Assert.AreEqual(2, violations.Count(v => v.Name == "A.Fast"));
        var report = Budgets.Report(Sample, [new("A.Fast", 101, 2.5), new("A.Slow", 24, 1)], violations);
        StringAssert.Contains(report, "❌");
        StringAssert.Contains(report, "3 benchmark budget violation");
    }

    [TestMethod]
    public void MissingBudgetsResultsAndFailedRunsFail()
    {
        var violations = Budgets.Check(Sample, [new("A.Fast", null, null), new("B.New", 1, 1)]);

        StringAssert.Contains(violations.Single(v => v.Name == "A.Fast").Reason, "no result");
        StringAssert.Contains(violations.Single(v => v.Name == "B.New").Reason, "no budget");
        StringAssert.Contains(violations.Single(v => v.Name == "A.Slow").Reason, "not run");
    }

    [TestMethod]
    public void BudgetsOptionIsTakenOutOfTheBenchmarkArguments()
    {
        string[] args = ["--filter", "*", "--budgets", "b.json", "--job", "short"];

        Assert.AreEqual("b.json", Budgets.TakeOption(ref args, "--budgets"));
        CollectionAssert.AreEqual(new[] { "--filter", "*", "--job", "short" }, args);
        Assert.IsNull(Budgets.TakeOption(ref args, "--budgets"));
    }

    [TestMethod]
    public void EveryBenchmarkHasABudgetAndEveryBudgetABenchmark()
    {
        var dir = Path.Combine(AppContext.BaseDirectory, "Benchmarks");
        var budgets = Budgets.Parse(File.ReadAllText(Path.Combine(dir, "budgets.json")));
        var benchmarks = new List<string>();
        foreach (var file in Directory.GetFiles(dir, "*Benchmarks.cs.txt"))
        {
            string? type = null;
            var pending = false;
            foreach (var line in File.ReadLines(file))
            {
                if (ClassLine().Match(line) is { Success: true } c)
                {
                    type = c.Groups["name"].Value;
                }
                else if (line.Trim() == "[Benchmark]")
                {
                    pending = true;
                }
                else if (pending && MethodLine().Match(line) is { Success: true } m)
                {
                    benchmarks.Add($"{type}.{m.Groups["name"].Value}");
                    pending = false;
                }
            }
        }

        Assert.IsTrue(benchmarks.Count >= 10, string.Join(", ", benchmarks));
        CollectionAssert.AreEquivalent(benchmarks, budgets.Keys.ToList());
        Assert.AreEqual(0, budgets["WhisperBenchmarks.IgnoreLine"].MaxAllocatedBytes, "ignored log lines allocate nothing");
    }

    [GeneratedRegex(@"^public (sealed )?class (?<name>\w+)")]
    private static partial Regex ClassLine();

    [GeneratedRegex(@"^\s*public [^=(]+ (?<name>\w+)\(\)")]
    private static partial Regex MethodLine();
}
