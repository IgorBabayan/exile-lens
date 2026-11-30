using ExileLens.Application.Pricing;

namespace ExileLens.Tests;

/// <summary>
/// The scheduled trade search waits until the overlay has been quiet for its delay, so a user still editing filters
/// (e.g. a gem's level or quality right after the overlay opens) never gets a search with the defaults first.
/// </summary>
[TestClass]
public sealed class SearchQuietPeriodTests
{
    private static readonly TimeSpan Delay = TimeSpan.FromSeconds(3);

    [TestMethod]
    public void RunsOnceTheDelayPassesWithoutActivity()
    {
        var (time, quiet) = Create();
        quiet.Start(Delay);

        time.Advance(TimeSpan.FromSeconds(2));
        Assert.IsFalse(quiet.TryComplete(out var left));
        Assert.AreEqual(TimeSpan.FromSeconds(1), left);
        Assert.IsTrue(quiet.IsPending);

        time.Advance(TimeSpan.FromSeconds(1));
        Assert.IsTrue(quiet.TryComplete(out left));
        Assert.AreEqual(TimeSpan.Zero, left);
        Assert.IsFalse(quiet.IsPending, "a completed search does not run twice");
        Assert.IsFalse(quiet.TryComplete(out _));
    }

    [TestMethod]
    public void ActivityRestartsTheWait()
    {
        var (time, quiet) = Create();
        quiet.Start(Delay);

        time.Advance(TimeSpan.FromSeconds(2.5));
        Assert.IsTrue(quiet.Postpone(), "the user starts editing just before the opening search");
        time.Advance(TimeSpan.FromSeconds(1));

        Assert.IsFalse(quiet.TryComplete(out var left), "the original due time no longer sends the default search");
        Assert.AreEqual(TimeSpan.FromSeconds(2), left, "the timer re-arms for the time left");

        time.Advance(left);
        Assert.IsTrue(quiet.TryComplete(out _));
    }

    [TestMethod]
    public void RestartingReplacesTheDelay()
    {
        var (time, quiet) = Create();
        quiet.Start(Delay);
        time.Advance(TimeSpan.FromSeconds(2));

        quiet.Start(TimeSpan.FromSeconds(2.5)); // a filter edit switches to the filter quiet period
        Assert.AreEqual(TimeSpan.FromSeconds(2.5), quiet.Delay);
        time.Advance(TimeSpan.FromSeconds(1));
        Assert.IsFalse(quiet.TryComplete(out var left));
        Assert.AreEqual(TimeSpan.FromSeconds(1.5), left);
    }

    [TestMethod]
    public void CancelledOrIdleNeverRuns()
    {
        var (time, quiet) = Create();
        Assert.IsFalse(quiet.Postpone(), "activity without a scheduled search does nothing");
        Assert.IsFalse(quiet.TryComplete(out var left));
        Assert.AreEqual(TimeSpan.Zero, left);

        quiet.Start(Delay);
        quiet.Cancel(); // overlay closed or another item checked
        time.Advance(Delay);
        Assert.IsFalse(quiet.IsPending);
        Assert.IsFalse(quiet.TryComplete(out left));
        Assert.AreEqual(TimeSpan.Zero, left, "a stale timer tick does not re-arm");
    }

    [TestMethod]
    public void NegativeDelayIsDueAtOnce()
    {
        var (_, quiet) = Create();
        quiet.Start(TimeSpan.FromSeconds(-1));

        Assert.AreEqual(TimeSpan.Zero, quiet.Delay);
        Assert.IsTrue(quiet.TryComplete(out _));
    }

    private static (ManualTimeProvider Time, SearchQuietPeriod Quiet) Create()
    {
        var time = new ManualTimeProvider(DateTimeOffset.UnixEpoch);
        return (time, new SearchQuietPeriod(time));
    }
}
