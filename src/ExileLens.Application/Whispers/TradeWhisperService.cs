using ExileLens.Application.Games;
using ExileLens.Application.Settings;
using ExileLens.Core.Items;
using ExileLens.Core.Trade;
using Microsoft.Extensions.Logging;

namespace ExileLens.Application.Whispers;

public sealed class TradeRequestEventArgs(GameId game, TradeRequest request) : EventArgs
{
    public GameId Game { get; } = game;
    public TradeRequest Request { get; } = request;
}

public sealed class PlayerJoinedEventArgs(GameId game, string player) : EventArgs
{
    public GameId Game { get; } = game;
    public string Player { get; } = player;
}

public interface ITradeWhisperService
{
    /// <summary>A trade site whisper arrived. Raised on a background thread.</summary>
    event EventHandler<TradeRequestEventArgs>? RequestReceived;

    /// <summary>A player entered the user's area (a buyer arriving). Raised on a background thread.</summary>
    event EventHandler<PlayerJoinedEventArgs>? PlayerJoined;

    /// <summary>Which log is followed changed (found, lost, path edited). Raised on a background thread.</summary>
    event EventHandler? StatusChanged;

    /// <summary>The Client.txt followed for the game; null when none was found (or the feature is off).</summary>
    string? WatchedPath(GameId game);

    void Start();
}

/// <summary>
/// Follows both games' Client.txt (whichever exist) and turns trade whispers into <see cref="RequestReceived"/>. One
/// poll every half second: a file length check when nothing was written; lines other than whispers and area joins are
/// never turned into strings. A log that is not found is looked for again every <see cref="RetryInterval"/>.
/// </summary>
public sealed class TradeWhisperService : ITradeWhisperService, IDisposable
{
    public static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(500);
    public static readonly TimeSpan RetryInterval = TimeSpan.FromSeconds(15);

    private static readonly LogLineFilter Relevant = static line =>
        line.Contains("] @From ", StringComparison.Ordinal) || line.EndsWith(" has joined the area.", StringComparison.Ordinal);

    private readonly ISettingsService _settings;
    private readonly ClientLogLocator _locator;
    private readonly IGameRegistry _games;
    private readonly TimeProvider _time;
    private readonly ILogger<TradeWhisperService> _logger;
    private readonly Dictionary<GameId, Watch> _watches = [];
    private readonly List<string> _lines = new(16);
    private readonly Lock _gate = new();
    private CancellationTokenSource? _cts;
    private volatile bool _settingsChanged = true;

    public TradeWhisperService(ISettingsService settings, ClientLogLocator locator, IGameRegistry games, TimeProvider time, ILogger<TradeWhisperService> logger)
    {
        _settings = settings;
        _locator = locator;
        _games = games;
        _time = time;
        _logger = logger;
        _settings.Changed += (_, _) => _settingsChanged = true;
    }

    public event EventHandler<TradeRequestEventArgs>? RequestReceived;

    public event EventHandler<PlayerJoinedEventArgs>? PlayerJoined;

    public event EventHandler? StatusChanged;

    private sealed class Watch
    {
        public string? Configured;
        public ClientLogTail? Tail;
        public DateTimeOffset NextLookup;
    }

    public string? WatchedPath(GameId game)
    {
        lock (_gate)
        {
            return _watches.TryGetValue(game, out var w) && w.Tail is { IsOpen: true } tail ? tail.Path : null;
        }
    }

    public void Start()
    {
        if (_cts is not null)
        {
            return;
        }

        _cts = new CancellationTokenSource();
        _ = RunAsync(_cts.Token);
    }

    private async Task RunAsync(CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(PollInterval, _time);
        try
        {
            while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
            {
                try
                {
                    Poll();
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Client log poll failed");
                }
            }
        }
        catch (OperationCanceledException)
        {
            // stopped
        }
    }

    /// <summary>One poll of every game's log: locate missing logs when due, read new lines, raise events.</summary>
    internal void Poll()
    {
        var whispers = _settings.Current.Whispers;
        var statusChanged = false;
        if (!whispers.Enabled)
        {
            lock (_gate)
            {
                if (_watches.Count > 0)
                {
                    foreach (var w in _watches.Values)
                    {
                        w.Tail?.Dispose();
                    }

                    _watches.Clear();
                    statusChanged = true;
                }
            }

            if (statusChanged)
            {
                StatusChanged?.Invoke(this, EventArgs.Empty);
            }

            return;
        }

        var reload = _settingsChanged;
        _settingsChanged = false;
        var now = _time.GetUtcNow();
        foreach (var module in _games.All)
        {
            var game = module.Game;
            Watch watch;
            lock (_gate)
            {
                if (!_watches.TryGetValue(game, out watch!))
                {
                    watch = new Watch();
                    _watches[game] = watch;
                }
            }

            var configured = whispers.LogPathFor(game);
            if (reload && !string.Equals(configured, watch.Configured, StringComparison.Ordinal))
            {
                // Path edited: look again right away.
                watch.Configured = configured;
                lock (_gate)
                {
                    watch.Tail?.Dispose();
                    watch.Tail = null;
                }

                watch.NextLookup = now;
                statusChanged = true;
            }

            if (watch.Tail is null)
            {
                if (now < watch.NextLookup)
                {
                    continue;
                }

                watch.NextLookup = now + RetryInterval;
                if (_locator.Resolve(game, watch.Configured) is not { } path)
                {
                    continue;
                }

                lock (_gate)
                {
                    watch.Tail = new ClientLogTail(path);
                }
            }

            var wasOpen = watch.Tail.IsOpen;
            _lines.Clear();
            if (!watch.Tail.ReadNewLines(_lines, Relevant) && !wasOpen && now >= watch.NextLookup)
            {
                // Still missing: drop it so the next lookup can find the log somewhere else.
                lock (_gate)
                {
                    watch.Tail.Dispose();
                    watch.Tail = null;
                }

                continue;
            }

            statusChanged |= wasOpen != watch.Tail.IsOpen;
            foreach (var line in _lines)
            {
                Dispatch(game, line);
            }
        }

        if (statusChanged)
        {
            StatusChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private void Dispatch(GameId game, string line)
    {
        if (!ClientLogParser.TryParse(line, out var e) || e is null)
        {
            return;
        }

        if (e.Kind == ClientLogEventKind.JoinedArea)
        {
            PlayerJoined?.Invoke(this, new PlayerJoinedEventArgs(game, e.Player));
        }
        else if (TradeWhisperParser.TryParse(e, out var request) && request is not null)
        {
            RequestReceived?.Invoke(this, new TradeRequestEventArgs(game, request));
        }
    }

    public void Dispose()
    {
        _cts?.Cancel();
        _cts?.Dispose();
        lock (_gate)
        {
            foreach (var w in _watches.Values)
            {
                w.Tail?.Dispose();
            }

            _watches.Clear();
        }
    }
}
