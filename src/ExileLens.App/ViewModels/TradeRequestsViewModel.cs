using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ExileLens.Application.Capture;
using ExileLens.Application.Localization;
using ExileLens.Application.Settings;
using ExileLens.Application.Whispers;
using ExileLens.Core.Trade;

namespace ExileLens.App.ViewModels;

/// <summary>One trade request toast with its reply buttons.</summary>
public sealed partial class TradeRequestItemViewModel : ObservableObject
{
    private readonly TradeRequestsViewModel _owner;

    public TradeRequestItemViewModel(TradeRequestsViewModel owner, TradeRequestEntry entry)
    {
        _owner = owner;
        Entry = entry;
    }

    public TradeRequestEntry Entry { get; }

    private TradeRequest Request => Entry.Request;

    public string Buyer => Request.Buyer;

    public string Title => Request.IsBulk && Request.Quantity is { } q
        ? string.Concat(q.ToString("0.##", CultureInfo.InvariantCulture), " × ", Request.Item)
        : Request.Item;

    /// <summary>"5 divine" for an item, "for 1 Divine Orb" for an exchange; null when the buyer named no price.</summary>
    public string? PriceText => Request.PriceText is { } p ? (Request.IsBulk ? Loc.F(Texts.TradeFor, p) : p) : null;

    public string? LocationText => Request.LocationText;

    public string? Note => Request.Note;

    public bool HasNote => Request.Note is not null;

    public bool HasLocation => Request.LocationText is not null;

    /// <summary>Repeat whispers: "×3".</summary>
    public string? RepeatText => Entry.Count > 1 ? "×" + Entry.Count.ToString(CultureInfo.InvariantCulture) : null;

    [ObservableProperty]
    private bool _buyerArrived;

    [ObservableProperty]
    private string _ageText = Loc.T(Texts.TradeNow);

    [ObservableProperty]
    private string? _error;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(InviteCommand), nameof(TradeCommand), nameof(KickCommand), nameof(ThanksCommand), nameof(SoldCommand), nameof(BusyCommand))]
    private bool _isSending;

    private bool CanReply => !IsSending;

    /// <summary>Refreshes what a repeat whisper or an arrival changed.</summary>
    internal void Refresh()
    {
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(PriceText));
        OnPropertyChanged(nameof(LocationText));
        OnPropertyChanged(nameof(Note));
        OnPropertyChanged(nameof(HasNote));
        OnPropertyChanged(nameof(HasLocation));
        OnPropertyChanged(nameof(RepeatText));
        BuyerArrived = Entry.BuyerArrived;
    }

    [RelayCommand(CanExecute = nameof(CanReply))]
    private Task Invite() => _owner.ReplyAsync(this, TradeReply.Invite);

    [RelayCommand(CanExecute = nameof(CanReply))]
    private Task Trade() => _owner.ReplyAsync(this, TradeReply.Trade);

    [RelayCommand(CanExecute = nameof(CanReply))]
    private Task Kick() => _owner.ReplyAsync(this, TradeReply.Kick);

    [RelayCommand(CanExecute = nameof(CanReply))]
    private Task Thanks() => _owner.ReplyAsync(this, TradeReply.Thanks);

    [RelayCommand(CanExecute = nameof(CanReply))]
    private Task Sold() => _owner.ReplyAsync(this, TradeReply.Sold);

    [RelayCommand(CanExecute = nameof(CanReply))]
    private Task Busy() => _owner.ReplyAsync(this, TradeReply.Busy);

    [RelayCommand]
    private void Dismiss() => _owner.Remove(this);
}

/// <summary>
/// The open trade requests shown in the toast window, fed by the Client.txt watcher. Everything runs on the UI thread:
/// watcher events are posted to it.
/// </summary>
public sealed partial class TradeRequestsViewModel : ObservableObject
{
    private static readonly TimeSpan AgeRefresh = TimeSpan.FromSeconds(15);

    private readonly ITradeWhisperService _whispers;
    private readonly GameActionCoordinator _coordinator;
    private readonly ISettingsService _settings;
    private readonly TimeProvider _time;
    private readonly TradeRequestQueue _queue = new();
    private DispatcherTimer? _timer;

    public TradeRequestsViewModel(ITradeWhisperService whispers, GameActionCoordinator coordinator, ISettingsService settings, TimeProvider time)
    {
        _whispers = whispers;
        _coordinator = coordinator;
        _settings = settings;
        _time = time;
    }

    public ObservableCollection<TradeRequestItemViewModel> Requests { get; } = [];

    public bool HasRequests => Requests.Count > 0;

    /// <summary>Raised when the list turns empty or non-empty, or a request arrives (the window shows or hides).</summary>
    public event EventHandler? Changed;

    public void Attach()
    {
        _whispers.RequestReceived += (_, e) => Dispatcher.UIThread.Post(() => Add(e));
        _whispers.PlayerJoined += (_, e) => Dispatcher.UIThread.Post(() => Arrived(e));
        _timer = new DispatcherTimer(AgeRefresh, DispatcherPriority.Background, (_, _) => Tick());
    }

    private void Add(TradeRequestEventArgs e)
    {
        if (!_settings.Current.Whispers.Enabled)
        {
            return;
        }

        var (entry, dropped) = _queue.Add(e.Game, e.Request, _time.GetUtcNow());
        var existing = Requests.FirstOrDefault(r => ReferenceEquals(r.Entry, entry));
        if (existing is not null)
        {
            Requests.Move(Requests.IndexOf(existing), 0);
            existing.Refresh();
            existing.AgeText = Loc.T(Texts.TradeNow);
        }
        else
        {
            Requests.Insert(0, new TradeRequestItemViewModel(this, entry));
        }

        if (dropped is not null && Requests.FirstOrDefault(r => ReferenceEquals(r.Entry, dropped)) is { } gone)
        {
            Requests.Remove(gone);
        }

        _timer?.Start();
        Notify();
    }

    private void Arrived(PlayerJoinedEventArgs e)
    {
        foreach (var entry in _queue.MarkArrived(e.Game, e.Player))
        {
            Requests.FirstOrDefault(r => ReferenceEquals(r.Entry, entry))?.Refresh();
        }
    }

    private void Tick()
    {
        var now = _time.GetUtcNow();
        var minutes = Math.Clamp(_settings.Current.Whispers.ExpireMinutes, 1, WhisperSettings.MaxExpireMinutes);
        foreach (var expired in _queue.Expire(now, TimeSpan.FromMinutes(minutes)))
        {
            if (Requests.FirstOrDefault(r => ReferenceEquals(r.Entry, expired)) is { } row)
            {
                Requests.Remove(row);
            }
        }

        foreach (var row in Requests)
        {
            row.AgeText = Formatting.Age(row.Entry.Received, now);
        }

        if (Requests.Count == 0)
        {
            _timer?.Stop();
        }

        Notify();
    }

    internal async Task ReplyAsync(TradeRequestItemViewModel row, TradeReply reply)
    {
        var text = TradeReplies.Build(reply, row.Entry.Request, _settings.Current.Whispers);
        if (text is null)
        {
            row.Error = Loc.T(Texts.TradeErrName);
            return;
        }

        row.IsSending = true;
        row.Error = null;
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            if (!await _coordinator.SendChatToGameAsync(text, cts.Token))
            {
                row.Error = Loc.T(Texts.TradeErrGame);
                return;
            }
        }
        catch (OperationCanceledException)
        {
            row.Error = Loc.T(Texts.TradeErrTimeout);
            return;
        }
        finally
        {
            row.IsSending = false;
        }

        if (TradeReplies.Concludes(reply))
        {
            Remove(row);
        }
    }

    internal void Remove(TradeRequestItemViewModel row)
    {
        _queue.Remove(row.Entry);
        Requests.Remove(row);
        Notify();
    }

    [RelayCommand]
    private void DismissAll()
    {
        foreach (var row in Requests.ToList())
        {
            _queue.Remove(row.Entry);
        }

        Requests.Clear();
        Notify();
    }

    private void Notify()
    {
        OnPropertyChanged(nameof(HasRequests));
        Changed?.Invoke(this, EventArgs.Empty);
    }
}
