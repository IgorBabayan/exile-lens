using BenchmarkDotNet.Running;

namespace ExileLens.Benchmarks;

public static class Program
{
    /// <summary>
    /// Runs the benchmarks with BenchmarkDotNet's usual arguments. With <c>--budgets &lt;budgets.json&gt;</c> the results are
    /// checked against the budgets: a report goes to stdout (and the GitHub job summary when there is one) and the exit
    /// code is 1 when any budget is broken.
    /// </summary>
    public static int Main(string[] args)
    {
        var budgetsPath = Budgets.TakeOption(ref args, "--budgets");
        var summaries = BenchmarkSwitcher.FromAssembly(typeof(Program).Assembly).Run(args).ToList();
        if (budgetsPath is null)
        {
            return 0;
        }

        var measured = new List<BenchmarkMeasurement>();
        foreach (var summary in summaries)
        {
            foreach (var run in summary.Reports)
            {
                var descriptor = run.BenchmarkCase.Descriptor;
                long? bytes = run.Success ? run.GcStats.GetBytesAllocatedPerOperation(run.BenchmarkCase) : null;
                double? mean = run.Success && run.ResultStatistics is { } stats ? stats.Mean / 1000d : null;
                measured.Add(new BenchmarkMeasurement($"{descriptor.Type.Name}.{descriptor.WorkloadMethod.Name}", bytes, mean));
            }
        }

        var budgets = Budgets.Parse(File.ReadAllText(budgetsPath));
        var violations = Budgets.Check(budgets, measured);
        var report = Budgets.Report(budgets, measured, violations);
        Console.WriteLine(report);
        if (Environment.GetEnvironmentVariable("GITHUB_STEP_SUMMARY") is { Length: > 0 } summaryFile)
        {
            File.AppendAllText(summaryFile, report);
        }

        return violations.Count == 0 ? 0 : 1;
    }
}
