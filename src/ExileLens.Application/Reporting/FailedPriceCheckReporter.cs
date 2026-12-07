using System.Threading.Channels;
using ExileLens.Application.Pricing;
using ExileLens.Application.Settings;
using ExileLens.Core.Items;
using Microsoft.Extensions.Logging;

namespace ExileLens.Application.Reporting;

/// <summary>Why a price check was reported.</summary>
public enum FailedPriceCheckReason
{
    /// <summary>The market or trade API could not be reached or answered with unreadable data.</summary>
    MarketUnavailable,

    /// <summary>The search worked but found no listings, or none that could be valued.</summary>
    NoListings,
}

/// <summary>One failed price check, as sent to the report endpoint.</summary>
public sealed record FailedPriceCheckReport(
    FailedPriceCheckReason Reason,
    GameId Game,
    string League,
    string ItemName,
    string ItemText,
    string? Error,
    int MatchingListings,
    int EnabledFilters,
    DateTimeOffset OccurredAt);

/// <summary>Delivers a report to the endpoint. Throws on failure; the reporter logs and drops it.</summary>
public interface IFailedPriceCheckSender
{
    Task SendAsync(Uri endpoint, FailedPriceCheckReport report, CancellationToken cancellationToken);
}

public interface IFailedPriceCheckReporter
{
    /// <summary>
    /// Queues a report when reporting is enabled and <paramref name="result"/> is a reportable failure. Never blocks
    /// and never throws: the send happens on a background loop, repeats are dropped and the rate is capped.
    /// </summary>
    void Report(PriceCheckSession session, PriceCheckResult result);
}

public sealed class FailedPriceCheckReporter : IFailedPriceCheckReporter
{
    /// <summary>At most this many reports per rolling hour, so an outage or a long session never floods the inbox.</summary>
    internal const int MaxReportsPerHour = 20;

    /// <summary>Remembered report keys; cleared when full (a later repeat may then be reported once more).</summary>
    internal const int MaxRememberedReports = 512;

    /// <summary>Clipboard item text is capped: real items are a few KB, anything larger is not item text.</summary>
    internal const int MaxItemTextLength = 8000;

    /// <summary>Room for a full hour of reports, so nothing within the budget is dropped while a send is slow.</summary>
    private const int QueueCapacity = MaxReportsPerHour;
    private static readonly TimeSpan Window = TimeSpan.FromHours(1);
    private static readonly TimeSpan SendTimeout = TimeSpan.FromSeconds(20);

    private readonly ISettingsService _settings;
    private readonly IFailedPriceCheckSender _sender;
    private readonly TimeProvider _time;
    private readonly ILogger<FailedPriceCheckReporter> _logger;
    private readonly Lock _gate = new();
    private readonly HashSet<int> _reported = [];
    private readonly Queue<DateTimeOffset> _sentAt = new();
    private readonly Channel<(Uri Endpoint, FailedPriceCheckReport Report)> _queue =
        Channel.CreateBounded<(Uri, FailedPriceCheckReport)>(new BoundedChannelOptions(QueueCapacity)
        {
            // Wait, not DropWrite: only then does TryWrite report a full queue (it never waits).
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = true,
        });

    private Task? _pump;

    public FailedPriceCheckReporter(
        ISettingsService settings, IFailedPriceCheckSender sender, TimeProvider time, ILogger<FailedPriceCheckReporter> logger)
    {
        _settings = settings;
        _sender = sender;
        _time = time;
        _logger = logger;
    }

    /// <summary>The background send loop; null until the first report is queued.</summary>
    internal Task? Pump => Volatile.Read(ref _pump);

    /// <summary>The reason to report <paramref name="result"/>, or null when it is a success or a rate limit.</summary>
    public static FailedPriceCheckReason? Classify(PriceCheckResult result) => result.Failure switch
    {
        PriceCheckFailure.MarketUnavailable => FailedPriceCheckReason.MarketUnavailable,
        PriceCheckFailure.None when !result.Estimate.HasValue => FailedPriceCheckReason.NoListings,
        _ => null, // priced, or rate limited (our own request budget, nothing wrong with the item or the market)
    };

    public void Report(PriceCheckSession session, PriceCheckResult result)
    {
        var settings = _settings.Current.Reporting;
        if (!settings.SendFailedPriceChecks || Classify(result) is not { } reason)
        {
            return; // the common path: one settings read, no allocation
        }

        try
        {
            if (settings.ResolveEndpoint() is not { } endpoint)
            {
                return;
            }

            var item = session.Item;
            var key = HashCode.Combine(item.Game, session.League, reason, item.RawText);
            var now = _time.GetUtcNow();
            lock (_gate)
            {
                if (_reported.Contains(key) || !TryTakeSlot(now))
                {
                    return; // filter edits and refreshes of the same item are reported once
                }

                if (_reported.Count >= MaxRememberedReports)
                {
                    _reported.Clear();
                }

                _reported.Add(key);
            }

            var text = item.RawText.Length > MaxItemTextLength ? item.RawText[..MaxItemTextLength] : item.RawText;
            var enabledFilters = 0;
            foreach (var filter in session.Filters)
            {
                enabledFilters += filter.Enabled ? 1 : 0;
            }

            var report = new FailedPriceCheckReport(reason, item.Game, session.League, item.DisplayName, text, result.Error,
                result.Estimate.MatchingListings, enabledFilters, now);
            if (_queue.Writer.TryWrite((endpoint, report)))
            {
                EnsurePump();
            }
            else
            {
                lock (_gate)
                {
                    _reported.Remove(key); // queue full (endpoint stalled): a later check of this item may report it
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Failed price check report was not queued");
        }
    }

    /// <summary>Takes one slot of the hourly budget. Caller holds <see cref="_gate"/>.</summary>
    private bool TryTakeSlot(DateTimeOffset now)
    {
        while (_sentAt.Count > 0 && now - _sentAt.Peek() >= Window)
        {
            _sentAt.Dequeue();
        }

        if (_sentAt.Count >= MaxReportsPerHour)
        {
            return false;
        }

        _sentAt.Enqueue(now);
        return true;
    }

    private void EnsurePump()
    {
        if (Volatile.Read(ref _pump) is null)
        {
            var pump = new Task<Task>(PumpAsync);
            if (Interlocked.CompareExchange(ref _pump, pump.Unwrap(), null) is null)
            {
                pump.Start(TaskScheduler.Default);
            }
        }
    }

    /// <summary>One long-lived loop sends reports one at a time, off the UI and pricing paths.</summary>
    private async Task PumpAsync()
    {
        await foreach (var (endpoint, report) in _queue.Reader.ReadAllAsync().ConfigureAwait(false))
        {
            try
            {
                using var cts = new CancellationTokenSource(SendTimeout, _time);
                await _sender.SendAsync(endpoint, report, cts.Token).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogInformation(ex, "Failed price check report for {Item} could not be sent", report.ItemName);
            }
        }
    }

    /// <summary>Stops accepting reports; the returned task completes after queued ones are sent. For shutdown and tests.</summary>
    internal Task CompleteAsync()
    {
        _queue.Writer.TryComplete();
        return Volatile.Read(ref _pump) ?? Task.CompletedTask;
    }
}
