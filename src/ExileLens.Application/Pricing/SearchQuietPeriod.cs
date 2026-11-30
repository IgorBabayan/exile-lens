namespace ExileLens.Application.Pricing;

/// <summary>
/// When a scheduled trade search may run: once its delay has passed with no user activity on the overlay. Activity
/// (moving over, clicking, scrolling or typing in the overlay) restarts the wait, so a user still reading or editing
/// filters never gets a search with filters they are about to change. Postponing is only a timestamp write, cheap
/// enough for every pointer move; the caller's timer re-arms itself from <see cref="TryComplete"/>.
/// </summary>
public sealed class SearchQuietPeriod(TimeProvider time)
{
    private long _since;

    /// <summary>A search is scheduled and has not run yet.</summary>
    public bool IsPending { get; private set; }

    /// <summary>How long the overlay must stay quiet before the scheduled search runs.</summary>
    public TimeSpan Delay { get; private set; }

    /// <summary>Schedules (or reschedules) the search <paramref name="delay"/> from now.</summary>
    public void Start(TimeSpan delay)
    {
        Delay = delay < TimeSpan.Zero ? TimeSpan.Zero : delay;
        _since = time.GetTimestamp();
        IsPending = true;
    }

    /// <summary>Drops the scheduled search.</summary>
    public void Cancel() => IsPending = false;

    /// <summary>User activity: restarts the wait of a scheduled search. Returns false when nothing is scheduled.</summary>
    public bool Postpone()
    {
        if (!IsPending)
        {
            return false;
        }

        _since = time.GetTimestamp();
        return true;
    }

    /// <summary>Time left before the scheduled search may run; zero when due or when nothing is scheduled.</summary>
    public TimeSpan Remaining
    {
        get
        {
            if (!IsPending)
            {
                return TimeSpan.Zero;
            }

            var left = Delay - time.GetElapsedTime(_since);
            return left > TimeSpan.Zero ? left : TimeSpan.Zero;
        }
    }

    /// <summary>
    /// Called when the caller's timer fires. True when the search is due: it is no longer pending and should run now.
    /// False with the time left when activity postponed it (re-arm the timer), or with zero when nothing is scheduled.
    /// </summary>
    public bool TryComplete(out TimeSpan remaining)
    {
        remaining = Remaining;
        if (!IsPending || remaining > TimeSpan.Zero)
        {
            return false;
        }

        IsPending = false;
        return true;
    }
}
