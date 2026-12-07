using System.Text.RegularExpressions;

namespace ExileLens.Tests;

/// <summary>
/// Guards the GitHub Actions pipelines: a manual CI run must pass the whole test suite before
/// anything is built, and a release must pass tests before anything is published.
/// </summary>
[TestClass]
public sealed partial class WorkflowTests
{
    private const string TestCommand = "dotnet test tests/ExileLens.Tests/ExileLens.Tests.csproj";

    private static readonly Lazy<Workflow> Ci = new(() => Workflow.Load("ci.yml"));
    private static readonly Lazy<Workflow> Release = new(() => Workflow.Load("release.yml"));

    [TestMethod]
    public void CiIsTriggeredManuallyOnly()
    {
        var triggers = Ci.Value.Triggers;
        CollectionAssert.AreEqual(new[] { "workflow_dispatch" }, triggers.ToArray());
    }

    [TestMethod]
    public void CiTestJobRunsFullTestSuite()
    {
        var test = Ci.Value.Job("test");
        StringAssert.Contains(test.Body, TestCommand);
        Assert.IsFalse(test.Body.Contains("--filter", StringComparison.Ordinal), "the gate must run every test");
    }

    [TestMethod]
    public void CiTestJobStartsImmediately()
    {
        Assert.AreEqual(0, Ci.Value.Job("test").Needs.Count, "tests must not wait on any other job");
    }

    [TestMethod]
    public void CiBuildJobWaitsForTests()
    {
        var build = Ci.Value.Job("build");
        CollectionAssert.Contains(build.Needs.ToArray(), "test");
        StringAssert.Contains(build.Body, "dotnet build ExileLens.slnx");
    }

    [TestMethod]
    public void CiBenchmarksRunAgainstBudgetsAfterTests()
    {
        var bench = Ci.Value.Job("benchmarks");
        CollectionAssert.Contains(bench.Needs.ToArray(), "test");
        StringAssert.Contains(bench.Body, "dotnet run --project benchmarks/ExileLens.Benchmarks/ExileLens.Benchmarks.csproj --configuration Release");
        StringAssert.Contains(bench.Body, "--budgets benchmarks/ExileLens.Benchmarks/budgets.json");
        StringAssert.Contains(bench.Body, "--job short");
    }

    [TestMethod]
    public void CiTestMatrixCancelsOnFirstFailure()
    {
        StringAssert.Matches(Ci.Value.Job("test").Body, FailFastTrue());
    }

    [TestMethod]
    public void EveryCiBuildOrPublishStepIsGatedByTests() => AssertGated(Ci.Value);

    [TestMethod]
    public void EveryReleaseBuildOrPublishStepIsGatedByTests()
    {
        var release = Release.Value;
        StringAssert.Contains(release.Job("test").Body, TestCommand);
        AssertGated(release);
    }

    [TestMethod]
    public void ReleaseChecksSigningKeyBeforeAnythingIsBuilt()
    {
        var release = Release.Value;
        var version = release.Job("version").Body;
        StringAssert.Contains(version, "${{ secrets.UPDATE_SIGNING_KEY }}");
        StringAssert.Contains(version, "${{ vars.UPDATE_PUBLIC_KEY }}");
        StringAssert.Contains(version, "openssl dgst -sha256 -verify");
        Assert.IsTrue(release.DependsOn("publish", "version"), "packages are built only after the key check");
        Assert.IsTrue(release.DependsOn("test", "version"));
    }

    [TestMethod]
    public void ReleaseBuildsInUpdatePublicKey()
    {
        var publish = Release.Value.Job("publish").Body;
        StringAssert.Contains(publish, "UPDATE_PUBLIC_KEY: ${{ vars.UPDATE_PUBLIC_KEY }}");
        StringAssert.Contains(publish, "-p:UpdatePublicKey=\"$UPDATE_PUBLIC_KEY\"");
    }

    [TestMethod]
    public void ReleaseSignsChecksumsBeforePublishing()
    {
        var body = Release.Value.Job("release").Body;
        var sums = body.IndexOf("sha256sum * > SHA256SUMS.txt", StringComparison.Ordinal);
        var sign = body.IndexOf("-sign \"$keys/private.der\" -keyform DER -out dist/SHA256SUMS.txt.sig dist/SHA256SUMS.txt", StringComparison.Ordinal);
        var verify = body.IndexOf("-verify \"$keys/public.der\" -keyform DER -signature dist/SHA256SUMS.txt.sig", StringComparison.Ordinal);
        var publish = body.IndexOf("gh release create", StringComparison.Ordinal);
        Assert.IsTrue(sums >= 0 && sums < sign && sign < verify && verify < publish, "checksums are signed and re-verified before the release is created");
        StringAssert.Contains(body, "${{ secrets.UPDATE_SIGNING_KEY }}");
        StringAssert.Contains(body, "trap 'rm -rf \"$keys\"' EXIT");
    }

    [TestMethod]
    public void SigningKeyIsOnlyExposedToSigningJobs()
    {
        var release = Release.Value;
        var withKey = release.Jobs.Values.Where(j => j.Body.Contains("secrets.UPDATE_SIGNING_KEY", StringComparison.Ordinal)).Select(j => j.Id).ToArray();
        CollectionAssert.AreEquivalent(new[] { "version", "release" }, withKey);
        Assert.IsFalse(Ci.Value.Jobs.Values.Any(j => j.Body.Contains("UPDATE_SIGNING_KEY", StringComparison.Ordinal)), "CI never sees the private key");
    }

    [TestMethod]
    public void OfficialActionsUseNode24Majors()
    {
        // Older majors target Node.js 20, which runners force onto Node.js 24 with a deprecation warning.
        var minimumMajor = new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["checkout"] = 7,
            ["setup-dotnet"] = 6,
            ["cache"] = 6,
            ["upload-artifact"] = 7,
            ["download-artifact"] = 8,
        };

        var used = 0;
        foreach (var file in new[] { "ci.yml", "release.yml" })
        {
            foreach (Match use in OfficialAction().Matches(Workflow.ReadText(file)))
            {
                var name = use.Groups["name"].Value;
                Assert.IsTrue(minimumMajor.TryGetValue(name, out var min), $"{file}: add actions/{name} to the Node 24 table");
                var major = int.Parse(use.Groups["major"].Value, System.Globalization.CultureInfo.InvariantCulture);
                Assert.IsTrue(major >= min, $"{file}: actions/{name}@v{major} runs on Node.js 20; use v{min} or newer");
                used++;
            }
        }

        Assert.IsTrue(used > 0, "expected the workflows to use official actions");
    }

    [TestMethod]
    public void WindowsPackagingInstallsInnoSetupOnlyWhenMissing()
    {
        var publish = Release.Value.Job("publish").Body;
        StringAssert.Contains(publish, "if (-not (Test-Path $iscc)) { choco install innosetup");
        Assert.IsFalse(UnguardedChoco().IsMatch(publish), "an unconditional choco install warns when the runner already has Inno Setup");
        StringAssert.Contains(publish, "& $iscc /DAppVersion=");
    }

    [TestMethod]
    public void ParserReadsInlineAndBlockNeeds()
    {
        var workflow = Workflow.Parse("""
            on:
              workflow_dispatch:
            jobs:
              a:
                runs-on: x
              b:
                needs: a
              c:
                needs: [a, b]
              d:
                needs:
                  - c
            """);

        CollectionAssert.AreEqual(new[] { "workflow_dispatch" }, workflow.Triggers.ToArray());
        Assert.AreEqual(0, workflow.Job("a").Needs.Count);
        CollectionAssert.AreEqual(new[] { "a" }, workflow.Job("b").Needs.ToArray());
        CollectionAssert.AreEqual(new[] { "a", "b" }, workflow.Job("c").Needs.ToArray());
        CollectionAssert.AreEqual(new[] { "c" }, workflow.Job("d").Needs.ToArray());
        Assert.IsTrue(workflow.DependsOn("d", "a"), "dependencies are transitive");
        Assert.IsFalse(workflow.DependsOn("a", "d"));
    }

    private static void AssertGated(Workflow workflow)
    {
        var testJob = workflow.Jobs.Values.Single(j => j.Body.Contains(TestCommand, StringComparison.Ordinal)).Id;
        var gated = 0;
        foreach (var job in workflow.Jobs.Values)
        {
            if (job.Id == testJob || !BuildOrPublish().IsMatch(job.Body))
            {
                continue;
            }

            Assert.IsTrue(workflow.DependsOn(job.Id, testJob), $"job '{job.Id}' builds/publishes without waiting for '{testJob}'");
            gated++;
        }

        Assert.IsTrue(gated > 0, "expected at least one build/publish job behind the test gate");
    }

    [GeneratedRegex(@"uses:\s*actions/(?<name>[A-Za-z0-9_-]+)@v(?<major>\d+)")]
    private static partial Regex OfficialAction();

    [GeneratedRegex(@"^\s*choco install", RegexOptions.Multiline)]
    private static partial Regex UnguardedChoco();

    [GeneratedRegex(@"fail-fast:\s*true")]
    private static partial Regex FailFastTrue();

    [GeneratedRegex(@"dotnet (build|publish)\b")]
    private static partial Regex BuildOrPublish();

    [GeneratedRegex(@"^  (?<id>[A-Za-z0-9_-]+):\s*$")]
    private static partial Regex JobHeader();

    [GeneratedRegex(@"^    needs:\s*(?<value>.*?)\s*$")]
    private static partial Regex NeedsLine();

    [GeneratedRegex(@"^\s+-\s*(?<value>[A-Za-z0-9_-]+)\s*$")]
    private static partial Regex ListItem();

    [GeneratedRegex(@"^  (?<id>[A-Za-z0-9_]+):")]
    private static partial Regex TriggerHeader();

    private sealed record JobInfo(string Id, IReadOnlyList<string> Needs, string Body);

    /// <summary>Minimal reader for the subset of workflow YAML these tests care about (no YAML dependency).</summary>
    private sealed class Workflow
    {
        private Workflow(IReadOnlyList<string> triggers, IReadOnlyDictionary<string, JobInfo> jobs)
        {
            Triggers = triggers;
            Jobs = jobs;
        }

        public IReadOnlyList<string> Triggers { get; }
        public IReadOnlyDictionary<string, JobInfo> Jobs { get; }

        public static string ReadText(string name) =>
            File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Workflows", name));

        public static Workflow Load(string name) => Parse(ReadText(name));

        public static Workflow Parse(string yaml)
        {
            var lines = yaml.ReplaceLineEndings("\n").Split('\n');
            var triggers = new List<string>();
            var jobs = new Dictionary<string, JobInfo>(StringComparer.Ordinal);
            string? section = null;
            string? jobId = null;
            List<string>? needs = null;
            var body = new List<string>();
            var inNeedsList = false;

            void Flush()
            {
                if (jobId is not null)
                {
                    jobs[jobId] = new JobInfo(jobId, needs!, string.Join('\n', body));
                }

                jobId = null;
            }

            foreach (var raw in lines)
            {
                var line = raw.TrimEnd();
                if (line.Length == 0 || line.TrimStart().StartsWith('#'))
                {
                    continue;
                }

                if (!char.IsWhiteSpace(line[0]))
                {
                    Flush();
                    section = line.TrimEnd(':');
                    continue;
                }

                if (section == "on")
                {
                    var trigger = TriggerHeader().Match(line);
                    if (trigger.Success)
                    {
                        triggers.Add(trigger.Groups["id"].Value);
                    }

                    continue;
                }

                if (section != "jobs")
                {
                    continue;
                }

                var header = JobHeader().Match(line);
                if (header.Success)
                {
                    Flush();
                    jobId = header.Groups["id"].Value;
                    needs = [];
                    body.Clear();
                    inNeedsList = false;
                    continue;
                }

                if (jobId is null)
                {
                    continue;
                }

                body.Add(line);
                var needsLine = NeedsLine().Match(line);
                if (needsLine.Success)
                {
                    var value = needsLine.Groups["value"].Value.Trim('[', ']');
                    inNeedsList = value.Length == 0;
                    needs!.AddRange(value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries));
                    continue;
                }

                if (inNeedsList)
                {
                    var item = ListItem().Match(line);
                    if (item.Success)
                    {
                        needs!.Add(item.Groups["value"].Value);
                        continue;
                    }

                    inNeedsList = false;
                }
            }

            Flush();
            return new Workflow(triggers, jobs);
        }

        public JobInfo Job(string id)
        {
            Assert.IsTrue(Jobs.TryGetValue(id, out var job), $"workflow has no '{id}' job");
            return job;
        }

        public bool DependsOn(string job, string target)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var pending = new Stack<string>(Job(job).Needs);
            while (pending.TryPop(out var next))
            {
                if (next == target)
                {
                    return true;
                }

                if (seen.Add(next) && Jobs.TryGetValue(next, out var dep))
                {
                    foreach (var n in dep.Needs)
                    {
                        pending.Push(n);
                    }
                }
            }

            return false;
        }
    }
}
