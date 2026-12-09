using System.Collections.ObjectModel;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ExileLens.App.Services;
using ExileLens.Application.Capture;
using ExileLens.Application.Games;
using ExileLens.Application.History;
using ExileLens.Application.Localization;
using ExileLens.Application.Platform;
using ExileLens.Application.Pricing;
using ExileLens.Application.Settings;
using ExileLens.Core.Economy;
using ExileLens.Core.Items;
using ExileLens.Core.Rewards;
using ExileLens.Core.Trade;

namespace ExileLens.App.ViewModels;

public sealed partial class FilterItemViewModel : ObservableObject
{
    private readonly Action _changed;

    public FilterItemViewModel(SearchFilter filter, Action changed)
    {
        Filter = filter;
        _changed = changed;
        _enabled = filter.Enabled;
        _minText = Formatting.Format(filter.Min);
        _maxText = Formatting.Format(filter.Max);
        if (filter.Extra.Count > 0)
        {
            // Head line first, then the continuation lines: the multi-line template renders them as one stacked block.
            var lines = new FilterLineViewModel[filter.Extra.Count + 1];
            lines[0] = new FilterLineViewModel(filter, filter, changed);
            for (var i = 1; i < lines.Length; i++)
            {
                lines[i] = new FilterLineViewModel(filter, filter.Extra[i - 1], changed);
            }

            Lines = lines;
        }
    }

    public SearchFilter Filter { get; }

    /// <summary>
    /// Every line of a multi-line (hybrid) affix, head line first; empty for single-line rows.
    /// One checkbox toggles them all, each line keeps its own minimum.
    /// </summary>
    public IReadOnlyList<FilterLineViewModel> Lines { get; } = [];

    public bool HasExtraLines => Lines.Count > 1;

    /// <summary>Option stats (an imbued gem's support), mercenary skills/supports and temple rooms are present-or-not: no minimum.</summary>
    public bool HasMinBox => Filter.OptionId is null && !IsMercenary && !IsTempleRoom;

    /// <summary>Chronicle of Atzoatl room row: grouped under "Open rooms" / "Closed rooms" with its tier numeral.</summary>
    public bool IsTempleRoom => Filter.Kind == FilterKind.TempleRoom;

    /// <summary>Obstructed (closed) temple room: dimmed; when searched it matches open or obstructed copies.</summary>
    public bool IsClosedRoom => IsTempleRoom && Filter.BoolValue == false;

    /// <summary>Heading shown above the first room of its group ("Open rooms (11)"); null for every other row.</summary>
    public string? RoomGroupTitle { get; internal set; }

    public bool HasRoomGroupTitle => RoomGroupTitle is not null;

    public string? RoomTip => !IsSearchable
        ? Loc.T(Texts.FilterNotSearchable)
        : IsClosedRoom ? Loc.T(Texts.FilterObstructedTip) : null;

    private bool IsMercenary => Filter.Kind is FilterKind.MercenarySkill or FilterKind.MercenarySupport;

    private List<FilterItemViewModel>? _supports;
    private FilterItemViewModel? _skill;

    /// <summary>Mercenary skill row: rendered as a group with its linked supports as toggle chips.</summary>
    public bool IsMercenarySkill => Filter.Kind == FilterKind.MercenarySkill;

    /// <summary>Supports linked to this mercenary skill, in copy order; empty for every other row.</summary>
    public IReadOnlyList<FilterItemViewModel> Supports => (IReadOnlyList<FilterItemViewModel>?)_supports ?? [];

    public bool HasSupports => _supports is { Count: > 0 };

    /// <summary>
    /// Supports of this skill are shown. Starts expanded only for a skill with supports already in the search (the main
    /// skill), so the other skills stay one line each and the overlay keeps its height.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowSupports))]
    private bool _isExpanded;

    public bool ShowSupports => IsExpanded && HasSupports;

    /// <summary>Support tier as the game shows it on the gem icon (I, II, III).</summary>
    public string? TierText => Filter.Tier switch
    {
        null => null,
        1 => "I",
        2 => "II",
        3 => "III",
        4 => "IV",
        { } t => t.ToString(System.Globalization.CultureInfo.InvariantCulture),
    };

    /// <summary>Top-tier support (III or gilded): highlighted, it is what makes a warrant valuable.</summary>
    public bool IsTopTier => Filter.Tier >= 3;

    /// <summary>A mercenary line the trade data knows (a support also needs its skill to be known); others are listed, greyed out.</summary>
    public bool IsSearchable => Filter.StatId is not null && (_skill is null || _skill.Filter.StatId is not null);

    public string? MercenaryTip => !IsSearchable
        ? Loc.T(Texts.FilterNotSearchable)
        : Filter.Kind == FilterKind.MercenarySupport && Filter.Tier is { } tier
            ? Loc.F(Texts.FilterLinkedTip, _skill?.Label, tier)
            : null;

    /// <summary>Attaches a support row to this skill. Called before the row is shown, so no change notification.</summary>
    internal void AddSupport(FilterItemViewModel support)
    {
        support._skill = this;
        (_supports ??= new List<FilterItemViewModel>(6)).Add(support);
        _isExpanded |= support.Enabled; // field, not property: no notification needed before the row exists
    }

    public string Label => Filter.Kind switch
    {
        // Item level keeps the builder's meaning ("Item level", "Corpse level", "Mercenary level").
        FilterKind.ItemLevel => Filter.Label switch
        {
            "Corpse level" => Loc.T(Texts.FilterCorpseLevel),
            "Mercenary level" => Loc.T(Texts.FilterMercenaryLevel),
            _ => Loc.T(Texts.FilterItemLevel),
        },
        FilterKind.AreaLevel => Loc.T(Texts.FilterAreaLevel),
        FilterKind.Corrupted => Loc.T(Filter.BoolValue == true ? Texts.FilterCorrupted : Texts.FilterNotCorrupted),
        FilterKind.Quality => Loc.T(Texts.FilterQuality),
        FilterKind.Sockets => Loc.T(Texts.FilterSockets),
        FilterKind.Links => Loc.T(Texts.FilterLinks),
        FilterKind.GemLevel => Loc.T(Texts.FilterGemLevel),
        FilterKind.MapTier => Loc.T(Texts.FilterTier),
        _ => Filter.Label,
    };

    public bool IsStat => Filter.Kind is FilterKind.Stat or FilterKind.MercenarySkill or FilterKind.MercenarySupport or FilterKind.TempleRoom;

    public bool HasRange => Filter.Kind is not (FilterKind.Corrupted or FilterKind.Rarity or FilterKind.Name or FilterKind.Imbued
        or FilterKind.MercenarySkill or FilterKind.MercenarySupport or FilterKind.TempleRoom);

    public bool HasMax => Filter.Kind is FilterKind.MapTier or FilterKind.GemLevel or FilterKind.ItemLevel;

    /// <summary>Origin tag shown before the modifier text ("pseudo: ", "fractured: ", "crafted: ", ...); null for plain explicits.</summary>
    public string? KindTag => Filter.IsPseudo ? "pseudo: " : Filter.ModifierKind switch
    {
        ModifierKind.Implicit => "implicit: ",
        ModifierKind.Crafted => "crafted: ",
        ModifierKind.Fractured => "fractured: ",
        ModifierKind.Enchant => "enchant: ",
        ModifierKind.Rune => "rune: ",
        ModifierKind.Desecrated => "desecrated: ",
        ModifierKind.Mutated => "foulborn: ",
        ModifierKind.Crucible => "crucible: ",
        _ => null,
    };

    /// <summary>Drives the in-game fractured color on the modifier line.</summary>
    public bool IsFractured => Filter.ModifierKind == ModifierKind.Fractured;

    /// <summary>Drives the in-game crafted color on the modifier line.</summary>
    public bool IsCrafted => Filter.ModifierKind == ModifierKind.Crafted;

    /// <summary>Drives the in-game Foulborn (mutated) color on the modifier line.</summary>
    public bool IsFoulborn => Filter.ModifierKind == ModifierKind.Mutated;

    /// <summary>Drives the in-game crucible passive color on the modifier line.</summary>
    public bool IsCrucible => Filter.ModifierKind == ModifierKind.Crucible;

    /// <summary>Plain explicit prefix (advanced copy only): tinted with the prefix color from the settings.</summary>
    public bool IsPrefix => Filter.Slot == AffixSlot.Prefix && Filter.ModifierKind == ModifierKind.Explicit;

    /// <summary>Plain explicit suffix (advanced copy only): tinted with the suffix color from the settings.</summary>
    public bool IsSuffix => Filter.Slot == AffixSlot.Suffix && Filter.ModifierKind == ModifierKind.Explicit;

    [ObservableProperty]
    private bool _enabled;

    [ObservableProperty]
    private string? _minText;

    [ObservableProperty]
    private string? _maxText;

    partial void OnEnabledChanged(bool value)
    {
        Filter.Enabled = value;

        // A support is searched linked to its skill, so the skill is ticked with it; unticking a skill drops its supports.
        if (value && _skill is { Enabled: false } skill)
        {
            skill.Enabled = true;
        }
        else if (!value && _supports is not null)
        {
            foreach (var support in _supports)
            {
                support.Enabled = false;
            }
        }

        _changed();
    }

    /// <summary>Set while the boxes are refreshed from the filter (roll range moved): no edit, no search of its own.</summary>
    private bool _syncing;

    /// <summary>Shows the filter's current minimum (and its hybrid lines') after it was changed outside the row.</summary>
    internal void SyncMin()
    {
        _syncing = true;
        try
        {
            MinText = Formatting.Format(Filter.Min);
        }
        finally
        {
            _syncing = false;
        }

        foreach (var line in Lines)
        {
            line.SyncMin();
        }
    }

    partial void OnMinTextChanged(string? value)
    {
        if (!_syncing && Formatting.TryParseDouble(value, out var v))
        {
            Filter.Min = v;
            if (Filter.Enabled)
            {
                _changed();
            }
        }
    }

    partial void OnMaxTextChanged(string? value)
    {
        if (Formatting.TryParseDouble(value, out var v))
        {
            Filter.Max = v;
            if (Filter.Enabled)
            {
                _changed();
            }
        }
    }
}

/// <summary>A continuation line of a hybrid affix row; enabled together with its head filter.</summary>
public sealed partial class FilterLineViewModel : ObservableObject
{
    private readonly SearchFilter _head;
    private readonly Action _changed;

    public FilterLineViewModel(SearchFilter head, SearchFilter line, Action changed)
    {
        _head = head;
        _changed = changed;
        Line = line;
        _minText = Formatting.Format(line.Min);
    }

    public SearchFilter Line { get; }

    public string Label => Line.Label;

    public bool HasMinBox => Line.OptionId is null;

    public bool IsFractured => Line.ModifierKind == ModifierKind.Fractured;

    public bool IsCrafted => Line.ModifierKind == ModifierKind.Crafted;

    public bool IsFoulborn => Line.ModifierKind == ModifierKind.Mutated;

    public bool IsCrucible => Line.ModifierKind == ModifierKind.Crucible;

    public bool IsPrefix => Line.Slot == AffixSlot.Prefix && Line.ModifierKind == ModifierKind.Explicit;

    public bool IsSuffix => Line.Slot == AffixSlot.Suffix && Line.ModifierKind == ModifierKind.Explicit;

    [ObservableProperty]
    private string? _minText;

    private bool _syncing;

    /// <summary>Shows the line's current minimum after it was changed outside the row (roll range moved).</summary>
    internal void SyncMin()
    {
        _syncing = true;
        try
        {
            MinText = Formatting.Format(Line.Min);
        }
        finally
        {
            _syncing = false;
        }
    }

    partial void OnMinTextChanged(string? value)
    {
        if (!_syncing && Formatting.TryParseDouble(value, out var v))
        {
            Line.Min = v;
            if (_head.Enabled)
            {
                _changed();
            }
        }
    }
}

/// <summary>One market listing. <see cref="CurrencyIcon"/> is set only when prices are shown with currency art.</summary>
public sealed partial class ListingItemViewModel(
    string amount, string currencyName, string price, string seller, bool online, string age, string? summary,
    string? accountName = null)
    : ObservableObject
{
    /// <summary>Seller account ("Name#1234"); null when the listing names none. Its profile URL is built only on click.</summary>
    public string? AccountName { get; } = accountName;

    public bool HasProfile => AccountName is not null;

    /// <summary>Opens the seller's pathofexile.com profile in the default browser.</summary>
    [RelayCommand]
    private void OpenProfile()
    {
        if (TradeAccounts.ProfileUrl(AccountName) is { } url)
        {
            Formatting.OpenUrl(url);
        }
    }

    public string Amount { get; } = amount;

    /// <summary>Singular currency name ("Chaos Orb"): icon lookup key and the icon's tooltip.</summary>
    public string CurrencyName { get; } = currencyName;

    /// <summary>Amount with the currency name, shown while no icon is available.</summary>
    public string Price { get; } = price;

    public string Seller { get; } = seller;

    public bool Online { get; } = online;

    public string Age { get; } = age;

    public string? Summary { get; } = summary;

    [ObservableProperty]
    private Bitmap? _currencyIcon;
}

public sealed record KeyValueRow(string Label, string Value);

/// <summary>One unique in the "which unique is this?" picker. The art arrives after the list is shown.</summary>
public sealed partial class UniqueChoiceViewModel(string name) : ObservableObject
{
    public string Name { get; } = name;

    /// <summary>Art URL once known; passed on so the chosen unique's header shows the same art at once.</summary>
    public string? IconUrl { get; set; }

    [ObservableProperty]
    private Bitmap? _icon;
}

public sealed partial class PriceCheckOverlayViewModel : ObservableObject, IOverlayContent
{
    /// <summary>Quiet period after the last filter edit before a search is sent (avoids a request per click/keystroke).</summary>
    private static readonly TimeSpan FilterSearchDelay = TimeSpan.FromMilliseconds(2500);

    private readonly IPriceEstimationService _pricing;
    private readonly IHistoryService _history;
    private readonly ISettingsService _settings;
    private readonly IClipboardService _clipboard;
    private readonly IOverlayService _overlay;
    private readonly ItemIconLoader _icons;
    private readonly CurrencyIconProvider _currencyIcons;
    private readonly TimeProvider _time;
    private readonly DispatcherTimer _debounce;
    private readonly SearchQuietPeriod _quiet;
    private CancellationTokenSource? _cts;
    private CancellationTokenSource? _iconCts;
    private CancellationTokenSource? _currencyIconCts;
    private CancellationTokenSource? _uniqueCts;
    private CancellationTokenSource? _uniqueIconCts;
    private string? _iconUrl;
    private PriceCheckSession? _session;
    private bool _historyRecorded;
    private bool _startRequested;
    private bool _resultShown;

    public PriceCheckOverlayViewModel(
        IPriceEstimationService pricing,
        IHistoryService history,
        ISettingsService settings,
        IClipboardService clipboard,
        IOverlayService overlay,
        ItemIconLoader icons,
        CurrencyIconProvider currencyIcons,
        TimeProvider time)
    {
        _pricing = pricing;
        _history = history;
        _settings = settings;
        _clipboard = clipboard;
        _overlay = overlay;
        _icons = icons;
        _currencyIcons = currencyIcons;
        _time = time;
        // One timer for both quiet periods (opening delay and filter edits): whichever comes last decides, so a filter
        // edit during the opening wait still ends in a single search. User activity postpones it without touching the
        // timer; a tick that finds it postponed re-arms for the time left.
        _quiet = new SearchQuietPeriod(time);
        _debounce = new DispatcherTimer(FilterSearchDelay, DispatcherPriority.Background, (_, _) =>
        {
            _debounce!.Stop();
            if (_quiet.TryComplete(out var left))
            {
                StopPendingSearch();
                _ = RunAsync();
            }
            else if (_quiet.IsPending)
            {
                _debounce.Interval = left;
                _debounce.Start();
            }
        });
    }

    /// <summary>True when shown inside the main window rather than as an in-game overlay.</summary>
    public bool IsEmbedded { get; set; }

    public bool ShowWindowControls => !IsEmbedded;

    /// <summary>Only the market listings scroll; the overlay window must not add a page-level scrollbar.</summary>
    public bool ManagesOwnScrolling => true;

    [ObservableProperty]
    private string _gameLabel = string.Empty;

    [ObservableProperty]
    private string _itemName = string.Empty;

    [ObservableProperty]
    private string? _baseLine;

    [ObservableProperty]
    private string _metaLine = string.Empty;

    [ObservableProperty]
    private IBrush _nameBrush = Brushes.Gray;

    [ObservableProperty]
    private string _initial = "?";

    /// <summary>Item art; null shows the initial-letter placeholder.</summary>
    [ObservableProperty]
    private Bitmap? _icon;

    /// <summary>Filters changed and a search is scheduled once the user stops editing.</summary>
    [ObservableProperty]
    private bool _isSearchPending;

    /// <summary>
    /// The overlay just opened and its first trade search waits out the opening delay; nothing has been sent yet.
    /// Closing the overlay or checking another item meanwhile cancels it, refresh searches at once.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsPricePlaceholder))]
    private bool _isWaitingToSearch;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsPricePlaceholder))]
    private bool _isLoading;

    /// <summary>The price card shows its loading placeholder: a search is running or about to start.</summary>
    public bool ShowsPricePlaceholder => IsLoading || IsWaitingToSearch;

    [ObservableProperty]
    private bool _hasPrice;

    [ObservableProperty]
    private string _priceMain = string.Empty;

    [ObservableProperty]
    private string _priceCurrency = string.Empty;

    /// <summary>Art of the estimate's currency; null shows <see cref="PriceCurrency"/> as text.</summary>
    [ObservableProperty]
    private Bitmap? _priceCurrencyIcon;

    [ObservableProperty]
    private string _priceDetail = string.Empty;

    /// <summary>Recent price movement of an exchange-priced item (poe.ninja sparkline); false hides the trend row.</summary>
    [ObservableProperty]
    private bool _hasTrend;

    /// <summary>
    /// Sparkline inside a <see cref="TrendWidth"/> × <see cref="TrendHeight"/> box; never null, because a
    /// <c>Polyline</c> bound to null points throws while rendering (even with its row hidden), so "no trend" is
    /// <see cref="NoTrendPoints"/>.
    /// </summary>
    [ObservableProperty]
    private IList<Avalonia.Point> _trendPoints = NoTrendPoints;

    /// <summary>Shared empty sparkline: hides the line without allocating per check.</summary>
    private static readonly Avalonia.Point[] NoTrendPoints = [];

    /// <summary>"+12.3%", "−4%".</summary>
    [ObservableProperty]
    private string? _trendText;

    /// <summary>"7 days".</summary>
    [ObservableProperty]
    private string? _trendPeriod;

    [ObservableProperty]
    private IBrush _trendBrush = Brushes.Gray;

    public const double TrendWidth = 64;
    public const double TrendHeight = 18;

    [ObservableProperty]
    private string? _priceNote;

    [ObservableProperty]
    private string? _error;

    [ObservableProperty]
    private bool _isPinned;

    /// <summary>Market listings are expanded by default; a manual collapse is kept while this overlay is open.</summary>
    [ObservableProperty]
    private bool _showListings = true;

    [ObservableProperty]
    private bool _hasRewards;

    [ObservableProperty]
    private string _rewardTitle = Loc.T(Texts.RewardDisenchantment);

    /// <summary>Caveat for the reward estimate (e.g. corruption implicits need advanced copy).</summary>
    [ObservableProperty]
    private string? _rewardNote;

    [ObservableProperty]
    private string? _recommendation;

    [ObservableProperty]
    private IBrush _recommendationBrush = Brushes.Gray;

    [ObservableProperty]
    private bool _canOpenTrade;

    /// <summary>The item is an unidentified unique: the overlay asks which unique it is before searching.</summary>
    [ObservableProperty]
    private bool _isChoosingUnique;

    /// <summary>The unique list is still being fetched (first use only; it is disk cached afterwards).</summary>
    [ObservableProperty]
    private bool _isLoadingUniques;

    /// <summary>Uniques the unidentified item may be, with their art as it loads.</summary>
    [ObservableProperty]
    private IReadOnlyList<UniqueChoiceViewModel> _uniqueChoices = [];

    public IBrush UniqueBrush { get; } = DangerPalette.Rarity(ItemRarity.Unique);

    public ObservableCollection<FilterItemViewModel> StatFilters { get; } = [];

    /// <summary>The item has rolled modifiers whose minimums the roll range slider sets.</summary>
    [ObservableProperty]
    private bool _hasRollRange;

    /// <summary>Every modifier minimum as a share of its roll (50–100%, step 5); moving it re-searches.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RollPercentText))]
    private double _rollPercent = RollRange.MaxPercent;

    public string RollPercentText => RollPercent.ToString("0", System.Globalization.CultureInfo.InvariantCulture) + "%";

    /// <summary>Set while a session loads its filters: the slider then only shows the range they were built with.</summary>
    private bool _loadingRollRange;

    partial void OnRollPercentChanged(double value)
    {
        if (_loadingRollRange || _session is null)
        {
            return;
        }

        var searchedChanged = RollRange.Apply(_session.Filters, value);
        foreach (var row in StatFilters)
        {
            row.SyncMin();
        }

        if (searchedChanged)
        {
            OnFilterChanged();
        }
    }

    public ObservableCollection<FilterItemViewModel> PropertyFilters { get; } = [];

    public ObservableCollection<ListingItemViewModel> Listings { get; } = [];

    public ObservableCollection<KeyValueRow> RewardRows { get; } = [];

    public bool HasStatFilters => StatFilters.Count > 0;

    /// <summary>Heading of the modifier list: a Mercenary Warrant lists skills and their linked supports, a Chronicle its rooms.</summary>
    [ObservableProperty]
    private string _statSectionTitle = Loc.T(Texts.SectionItemModifiers);

    public bool HasPropertyFilters => PropertyFilters.Count > 0;

    public bool HasListings => Listings.Count > 0;

    public void Load(PriceCheckSession session)
    {
        CancelUniqueLookup();
        _startRequested = false;
        IsLoadingUniques = false;
        UniqueChoices = [];
        IsChoosingUnique = false;
        var lookupUniques = false;

        if (_pricing.NeedsUniqueChoice(session))
        {
            var candidates = _pricing.PeekUniqueCandidates(session);
            if (candidates is { Count: 1 })
            {
                // Only one unique on this base: nothing to ask.
                session = _pricing.ChooseUnique(session, candidates[0]);
            }
            else if (candidates is null)
            {
                // Unique list not loaded yet (first run or startup still warming it): ask once it arrives.
                IsChoosingUnique = true;
                IsLoadingUniques = true;
                lookupUniques = true;
            }
            else if (candidates.Count > 1)
            {
                IsChoosingUnique = true;
                ShowUniqueChoices(session, candidates);
            }

            // No known unique on this base: search any unique of the base.
        }

        LoadSession(session);
        if (lookupUniques)
        {
            // After LoadSession: the lookup compares its session with the current one when it completes.
            _uniqueCts = new CancellationTokenSource();
            _ = LookupUniquesAsync(session, _uniqueCts.Token);
        }
    }

    private void LoadSession(PriceCheckSession session)
    {
        _session = session;
        _historyRecorded = false;
        var item = session.Item;
        GameLabel = session.Game.ShortName;
        ItemName = item.DisplayName;
        BaseLine = item.Name is not null ? item.BaseType : null;
        NameBrush = DangerPalette.Rarity(item.Rarity);
        Initial = item.DisplayName.Length > 0 ? item.DisplayName[..1] : "?";
        MetaLine = BuildMeta(item);
        ResetIcon();
        if (_pricing.PeekIconUrl(session) is { } iconUrl)
        {
            ShowIcon(iconUrl);
        }
        else
        {
            // Not known yet: static-data or unique art (disk cached) usually arrives long before any search result.
            _iconCts = new CancellationTokenSource();
            _ = ResolveIconAsync(session, _iconCts.Token);
        }

        StopPendingSearch();
        _resultShown = false;

        StatFilters.Clear();
        PropertyFilters.Clear();
        StatSectionTitle = item.Category switch
        {
            ItemCategory.MercenaryWarrant => Loc.T(Texts.SectionMercenarySkills),
            ItemCategory.Temple => Loc.T(Texts.SectionTempleRooms),
            _ => Loc.T(Texts.SectionItemModifiers),
        };
        FilterItemViewModel? skill = null;
        bool? roomGroup = null; // open (true) / closed (false) group of the previous room row
        foreach (var f in session.Filters)
        {
            var vm = new FilterItemViewModel(f, OnFilterChanged);
            if (vm.IsTempleRoom && f.BoolValue is { } open && open != roomGroup)
            {
                // Rooms come grouped (open first): the first row of each group carries the group's heading.
                roomGroup = open;
                vm.RoomGroupTitle = RoomGroupTitle(item, open);
            }

            if (f.Kind == FilterKind.MercenarySupport && skill is not null && f.ParentKey == skill.Filter.Key)
            {
                skill.AddSupport(vm);
                continue;
            }

            // A skill row is added once its supports are attached, so its template is built with them.
            if (skill is not null)
            {
                StatFilters.Add(skill);
                skill = null;
            }

            if (vm.IsMercenarySkill)
            {
                skill = vm;
            }
            else
            {
                (vm.IsStat ? StatFilters : PropertyFilters).Add(vm);
            }
        }

        if (skill is not null)
        {
            StatFilters.Add(skill);
        }

        OnPropertyChanged(nameof(HasStatFilters));
        OnPropertyChanged(nameof(HasPropertyFilters));

        _loadingRollRange = true;
        try
        {
            HasRollRange = RollRange.Any(session.Filters);
            RollPercent = RollRange.DefaultPercent(item, _settings.Current.Trade.ModifierMinPercent);
        }
        finally
        {
            _loadingRollRange = false;
        }

        CancelCurrencyIcons();
        Listings.Clear();
        OnPropertyChanged(nameof(HasListings));
        HasPrice = false;
        PriceCurrencyIcon = null;
        Error = null;
        PriceNote = null;
        CanOpenTrade = !session.UsesBulkPricing;
        ApplyRewards(_pricing.EstimateRewardsLocal(session, null), null);
    }

    public void Start()
    {
        _startRequested = true;
        if (_session is null)
        {
            return;
        }

        if (IsChoosingUnique)
        {
            PriceDetail = string.Empty; // the search starts once a unique is picked
            return;
        }

        if (_session.UsesBulkPricing || _settings.Current.Trade.AutoSearch)
        {
            // The main window's check is an explicit request: no opening delay there.
            var delay = IsEmbedded ? TimeSpan.Zero : _pricing.GetAutoSearchDelay(_session);
            if (delay > TimeSpan.Zero)
            {
                PriceDetail = string.Empty;
                IsWaitingToSearch = true;
                ScheduleSearch(delay);
            }
            else
            {
                _ = RunAsync();
            }
        }
        else
        {
            PriceDetail = "Press refresh to search the market.";
        }
    }

    public void Detach()
    {
        CancelUniqueLookup();
        CancelCurrencyIcons();
        StopPendingSearch();
        _iconCts?.Cancel();
        _iconCts?.Dispose();
        _iconCts = null;
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = null;
    }

    private void OnFilterChanged()
    {
        // A search still running was built from the old filters: drop it so its result never lands after the edit (a
        // shared request still completes into the cache). Until a first result is shown, keep the placeholder up.
        if (IsLoading)
        {
            _cts?.Cancel();
            IsLoading = false;
            IsWaitingToSearch = !_resultShown;
        }

        // Restart the quiet period on every edit; the search runs only once nothing has changed for FilterSearchDelay.
        ScheduleSearch(FilterSearchDelay);
        IsSearchPending = true;
    }

    /// <summary>
    /// The user is working in the overlay (pointer, wheel, keys): a scheduled search waits until they stop, so the
    /// first search is not sent with filters they are still changing. Cheap enough to call on every pointer move.
    /// </summary>
    public void NotifyUserActivity() => _quiet.Postpone();

    private void ScheduleSearch(TimeSpan delay)
    {
        _debounce.Stop();
        _quiet.Start(delay);
        _debounce.Interval = delay;
        _debounce.Start();
    }

    /// <summary>Drops a scheduled search (opening delay or filter quiet period) without sending anything.</summary>
    private void StopPendingSearch()
    {
        _debounce.Stop();
        _quiet.Cancel();
        IsSearchPending = false;
        IsWaitingToSearch = false;
    }

    private async Task LookupUniquesAsync(PriceCheckSession session, CancellationToken token)
    {
        try
        {
            var candidates = await _pricing.GetUniqueCandidatesAsync(session, token);
            if (token.IsCancellationRequested || !ReferenceEquals(_session, session))
            {
                return;
            }

            IsLoadingUniques = false;
            switch (candidates.Count)
            {
                case 0:
                    // Unknown base or no data: price it as any unique of the base.
                    IsChoosingUnique = false;
                    if (_startRequested)
                    {
                        Start();
                    }

                    break;
                case 1:
                    SelectUnique(candidates[0], userChoice: false);
                    break;
                default:
                    ShowUniqueChoices(session, candidates);
                    break;
            }
        }
        catch (OperationCanceledException)
        {
            // another item was opened or the overlay closed
        }
    }

    [RelayCommand]
    private void ChooseUnique(UniqueChoiceViewModel? choice)
    {
        if (choice is not null && IsChoosingUnique && _session is not null)
        {
            SelectUnique(choice.Name, userChoice: true, choice.IconUrl);
        }
    }

    private void ShowUniqueChoices(PriceCheckSession session, IReadOnlyList<string> names)
    {
        var choices = new UniqueChoiceViewModel[names.Count];
        for (var i = 0; i < choices.Length; i++)
        {
            choices[i] = new UniqueChoiceViewModel(names[i]);
        }

        UniqueChoices = choices;
        CancelUniqueIcons();
        _uniqueIconCts = new CancellationTokenSource();
        _ = LoadUniqueIconsAsync(session, choices, _uniqueIconCts.Token);
    }

    /// <summary>
    /// Fills in the picker art: decoded bitmaps already in memory are applied synchronously (no flicker), the rest load
    /// in parallel through the shared icon cache. The list is usable meanwhile; rows without art keep an empty slot.
    /// </summary>
    private async Task LoadUniqueIconsAsync(PriceCheckSession session, UniqueChoiceViewModel[] choices, CancellationToken token)
    {
        IReadOnlyDictionary<string, string> urls;
        try
        {
            urls = await _pricing.GetUniqueIconUrlsAsync(session, token);
        }
        catch (OperationCanceledException)
        {
            return; // another item was opened, a unique was picked or the overlay closed
        }

        if (token.IsCancellationRequested || urls.Count == 0)
        {
            return;
        }

        foreach (var choice in choices)
        {
            if (!urls.TryGetValue(choice.Name, out var url))
            {
                continue;
            }

            choice.IconUrl = url;
            if (_icons.TryGetCached(url) is { } cached)
            {
                choice.Icon = cached;
            }
            else
            {
                _ = LoadUniqueIconAsync(choice, url, token);
            }
        }
    }

    private async Task LoadUniqueIconAsync(UniqueChoiceViewModel choice, string url, CancellationToken token)
    {
        try
        {
            var bitmap = await _icons.LoadAsync(url, token);
            if (!token.IsCancellationRequested && bitmap is not null)
            {
                choice.Icon = bitmap;
            }
        }
        catch (OperationCanceledException)
        {
            // the picker was closed; the shared download still completes and lands in the cache
        }
    }

    /// <summary>Prices the unidentified item as any unique of its base.</summary>
    [RelayCommand]
    private void SkipUniqueChoice()
    {
        if (!IsChoosingUnique || _session is null)
        {
            return;
        }

        CancelUniqueLookup();
        IsLoadingUniques = false;
        UniqueChoices = [];
        IsChoosingUnique = false;
        _ = RunAsync();
    }

    private void SelectUnique(string name, bool userChoice, string? iconUrl = null)
    {
        CancelUniqueLookup();
        IsLoadingUniques = false;
        UniqueChoices = [];
        IsChoosingUnique = false;
        LoadSession(_pricing.ChooseUnique(_session!, name, iconUrl));

        // A pick is an explicit request to price the item; an automatic single match follows the auto-search setting.
        if (userChoice)
        {
            _ = RunAsync();
        }
        else if (_startRequested)
        {
            Start();
        }
    }

    private void CancelUniqueLookup()
    {
        _uniqueCts?.Cancel();
        _uniqueCts?.Dispose();
        _uniqueCts = null;
        CancelUniqueIcons();
    }

    private void CancelUniqueIcons()
    {
        _uniqueIconCts?.Cancel();
        _uniqueIconCts?.Dispose();
        _uniqueIconCts = null;
    }

    private void CancelCurrencyIcons()
    {
        _currencyIconCts?.Cancel();
        _currencyIconCts?.Dispose();
        _currencyIconCts = null;
    }

    [RelayCommand]
    private Task RefreshAsync() => SearchNowAsync();

    /// <summary>The "Search" button next to "Open on trade": sends the search with the filters shown, right now.</summary>
    [RelayCommand]
    private Task SearchAsync() => SearchNowAsync();

    private Task SearchNowAsync()
    {
        if (IsChoosingUnique)
        {
            return Task.CompletedTask;
        }

        // An explicit search wins over every pending wait: the opening delay and the filter quiet period are stopped
        // so the scheduled search never fires on top of this one.
        StopPendingSearch();
        return RunAsync();
    }

    private void ResetIcon()
    {
        _iconCts?.Cancel();
        _iconCts?.Dispose();
        _iconCts = null;
        _iconUrl = null;
        Icon = null;
    }

    private void ShowIcon(string? url)
    {
        if (url is null || url == _iconUrl)
        {
            return;
        }

        _iconUrl = url;
        if (_icons.TryGetCached(url) is { } cached)
        {
            Icon = cached; // already decoded: no async hop, no placeholder flash
            return;
        }

        _iconCts?.Cancel();
        _iconCts?.Dispose();
        _iconCts = new CancellationTokenSource();
        _ = LoadIconAsync(url, _iconCts.Token);
    }

    private async Task ResolveIconAsync(PriceCheckSession session, CancellationToken token)
    {
        try
        {
            var url = await _pricing.ResolveIconUrlAsync(session, token);

            // A search result may have shown art meanwhile; it wins.
            if (url is not null && !token.IsCancellationRequested && ReferenceEquals(_session, session) && _iconUrl is null)
            {
                ShowIcon(url);
            }
        }
        catch (OperationCanceledException)
        {
            // another item was opened or the overlay closed
        }
    }

    private async Task LoadIconAsync(string url, CancellationToken token)
    {
        try
        {
            var bitmap = await _icons.LoadAsync(url, token);
            if (!token.IsCancellationRequested && bitmap is not null && url == _iconUrl)
            {
                Icon = bitmap;
            }
        }
        catch (OperationCanceledException)
        {
            // another item was opened
        }
    }

    private async Task RunAsync()
    {
        if (_session is null)
        {
            return;
        }

        _cts?.Cancel();
        _cts?.Dispose();
        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        IsLoading = true;
        Error = null;
        try
        {
            var result = await _pricing.RunAsync(_session, token);
            if (token.IsCancellationRequested)
            {
                return;
            }

            Apply(result);
        }
        catch (OperationCanceledException)
        {
            // superseded by newer filters or the overlay closed
        }
        finally
        {
            if (!token.IsCancellationRequested)
            {
                IsLoading = false;
            }
        }
    }

    private void Apply(PriceCheckResult result)
    {
        var e = result.Estimate;
        var game = _session!.Game;
        var useIcons = _settings.Current.Trade.ShowCurrencyIcons;
        CancelCurrencyIcons();
        _resultShown = true;
        // A bulk item priced from trade listings (a card missing from the exchange data) can be opened on the trade site.
        CanOpenTrade = !_session!.UsesBulkPricing || result.TradeUrl is not null;
        ShowIcon(result.IconUrl);
        Error = result.Error;

        if (e.HasValue)
        {
            var low = e.RangeLow ?? e.Median!.Value;
            var high = e.RangeHigh ?? e.Median!.Value;
            PriceMain = Formatting.Range(low, high);
            PriceCurrency = Formatting.Plural(e.ValuationCurrency, high);
            PriceCurrencyIcon = useIcons ? _currencyIcons.TryGet(game, e.ValuationCurrency) : null;
            var stack = _session.Item.StackSize is > 1 && _session.UsesBulkPricing
                ? Loc.F(Texts.PriceStackOf, _session.Item.StackSize, Formatting.Amount(e.Median!.Value * _session.Item.StackSize.Value))
                : string.Empty;
            PriceDetail = e.IsListingPrice
                ? Loc.P(Texts.PriceMatchingListings, e.MatchingListings, Formatting.Confidence(e.Confidence))
                : $"{e.Source} · {Formatting.Confidence(e.Confidence)}{stack}";
            HasPrice = true;
            ShowTrend(e.Trend);
        }
        else
        {
            HasPrice = false;
            ShowTrend(null);
            PriceCurrencyIcon = null;
            PriceDetail = e.MatchingListings > 0
                ? Loc.P(Texts.PriceUnvalued, e.MatchingListings)
                : result.Error is null ? Loc.T(Texts.PriceNoListings) : string.Empty;
        }

        // A failed search has no data source or age: the error above is the whole story.
        PriceNote = !result.HasMarketData
            ? null
            : e.IsListingPrice
                ? Loc.F(Texts.PriceAskingNote, Loc.F(result.FromCache ? Texts.PriceCached : Texts.PriceUpdated, Formatting.Age(e.DataTimestamp, _time.GetUtcNow())))
                : Loc.F(Texts.PriceExchangeNote, Formatting.Age(e.DataTimestamp, _time.GetUtcNow()));

        Listings.Clear();
        var missingIcons = false;
        foreach (var l in result.Listings.Take(_settings.Current.Trade.MaxListings))
        {
            var amount = Formatting.Amount(l.ListedPrice.Amount);
            var currency = l.ListedPrice.Currency;
            var row = new ListingItemViewModel(
                amount,
                currency,
                $"{amount} {Formatting.Plural(currency, l.ListedPrice.Amount)}",
                l.AccountName ?? Loc.T(Texts.PriceUnknownSeller),
                l.SellerOnline == true,
                l.IndexedAt is { } at ? Formatting.Age(at, _time.GetUtcNow()) : string.Empty,
                l.ItemSummary,
                string.IsNullOrWhiteSpace(l.AccountName) ? null : l.AccountName);
            if (useIcons)
            {
                row.CurrencyIcon = _currencyIcons.TryGet(game, currency);
                missingIcons |= row.CurrencyIcon is null;
            }

            Listings.Add(row);
        }

        OnPropertyChanged(nameof(HasListings));
        if (useIcons && (missingIcons || (HasPrice && PriceCurrencyIcon is null)))
        {
            _currencyIconCts = new CancellationTokenSource();
            _ = LoadCurrencyIconsAsync(game, e.ValuationCurrency, _currencyIconCts.Token);
        }

        ApplyRewards(result.Rewards, e);
        RecordHistory(result);
    }

    /// <summary>
    /// First use only: fetches the art still missing after <see cref="Apply"/> and fills the rows in place. Each distinct
    /// currency is loaded once; rows keep their text until the icon arrives (or for good, if there is no art).
    /// </summary>
    private async Task LoadCurrencyIconsAsync(IGameModule game, string valuationCurrency, CancellationToken token)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (HasPrice && PriceCurrencyIcon is null)
        {
            names.Add(valuationCurrency);
        }

        foreach (var row in Listings)
        {
            if (row.CurrencyIcon is null)
            {
                names.Add(row.CurrencyName);
            }
        }

        try
        {
            foreach (var name in names)
            {
                var bitmap = await _currencyIcons.GetAsync(game, name, token);
                if (token.IsCancellationRequested)
                {
                    return;
                }

                if (bitmap is null)
                {
                    continue;
                }

                if (HasPrice && PriceCurrencyIcon is null && string.Equals(name, valuationCurrency, StringComparison.OrdinalIgnoreCase))
                {
                    PriceCurrencyIcon = bitmap;
                }

                foreach (var row in Listings)
                {
                    if (row.CurrencyIcon is null && string.Equals(row.CurrencyName, name, StringComparison.OrdinalIgnoreCase))
                    {
                        row.CurrencyIcon = bitmap;
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
            // a newer result or another item replaced these rows
        }
    }

    private void ApplyRewards(RewardSummary rewards, PriceEstimate? market)
    {
        RewardRows.Clear();
        var s = _settings.Current.Rewards;
        var primary = rewards.Disenchant ?? rewards.Vendor;
        if (primary is not null)
        {
            RewardTitle = Loc.T(primary.Kind == RewardKind.Vendor ? Texts.RewardVendorRecipe : Texts.RewardDisenchantment);
            AddRewardRows(primary, Loc.T(Texts.RewardExpected), Loc.T(Texts.RewardEstimatedValue));
        }

        if (rewards.Salvage is { } salvage)
        {
            if (primary is null)
            {
                RewardTitle = Loc.T(Texts.RewardSalvage);
            }

            AddRewardRows(
                salvage,
                Loc.T(primary is null ? Texts.RewardExpected : Texts.RewardSalvageReward),
                Loc.T(primary is null ? Texts.RewardEstimatedValue : Texts.RewardSalvageValue));
        }

        RewardNote = null;
        if (rewards.Dust is { } dust)
        {
            if (primary is null && rewards.Salvage is null)
            {
                RewardTitle = Loc.T(Texts.RewardDisenchantment);
            }

            AddDustRows(dust, market);
            RewardNote = dust.Note;
        }

        HasRewards = RewardRows.Count > 0;

        if (rewards.Comparison is { } c && s.ShowSuggestedAction && market is not null)
        {
            Recommendation = c.Action switch
            {
                SuggestedAction.SellOnTrade => Loc.T(Texts.AdviceSellOnTrade),
                SuggestedAction.Disenchant => Loc.F(Texts.AdviceDisenchant, c.Explanation),
                SuggestedAction.Salvage => Loc.F(Texts.AdviceSalvage, c.Explanation),
                SuggestedAction.SellToVendor => Loc.F(Texts.AdviceVendor, c.Explanation),
                _ => c.Explanation,
            };
            RecommendationBrush = c.Action switch
            {
                SuggestedAction.SellOnTrade => Resource("SafeBrush"),
                SuggestedAction.InsufficientMarketData => Resource("TextSecondaryBrush"),
                _ => Resource("AccentBrush"),
            };
        }
        else
        {
            Recommendation = null;
        }
    }

    private void AddRewardRows(RewardEstimate r, string rewardLabel, string valueLabel)
    {
        var parts = r.Lines.Select(l =>
            l.MinQuantity is { } min && l.MaxQuantity is { } max && min != max
                ? $"{Formatting.Amount(min)}–{Formatting.Amount(max)} {Formatting.Plural(l.Currency, max)}"
                : $"{Formatting.Amount(l.Quantity)} {Formatting.Plural(l.Currency, l.Quantity)}");
        RewardRows.Add(new KeyValueRow(rewardLabel, string.Join(", ", parts)));
        if (_settings.Current.Rewards.ShowComparison)
        {
            RewardRows.Add(new KeyValueRow(valueLabel, r.TotalValue is { } v && r.ValuationCurrency is { } cur
                ? $"{(r.IsExact ? string.Empty : "≈ ")}{Formatting.Amount(v)} {Formatting.Plural(cur, v)}"
                : Loc.T(Texts.RewardNoMarketRate)));
        }
    }

    private void AddDustRows(DustEstimate dust, PriceEstimate? market)
    {
        RewardRows.Add(new KeyValueRow(DustEstimate.CurrencyName, Formatting.Count(dust.Amount)));
        if (dust.AmountAtMaxQuality != dust.Amount)
        {
            RewardRows.Add(new KeyValueRow(Loc.F(Texts.RewardAtQuality, DustEstimate.MaxCommonQuality), Formatting.Count(dust.AmountAtMaxQuality)));
        }

        // Dust is not traded, so "dust per currency" is how disenchanting is compared with selling.
        if (_settings.Current.Rewards.ShowComparison && market is { HasValue: true, Median: { } median } && median > 0)
        {
            RewardRows.Add(new KeyValueRow(Loc.F(Texts.RewardDustPer, market.ValuationCurrency), Formatting.Count((long)Math.Round(dust.Amount / median))));
        }
    }

    private void RecordHistory(PriceCheckResult result)
    {
        if (_historyRecorded || _session is null)
        {
            return;
        }

        _historyRecorded = true;
        var item = _session.Item;
        var e = result.Estimate;
        var d = result.Rewards.Disenchant ?? result.Rewards.Vendor;
        _history.Add(new PriceCheckHistoryEntry
        {
            Timestamp = DateTimeOffset.Now,
            Game = item.Game,
            League = _session.League,
            ItemName = item.DisplayName,
            BaseType = item.BaseType,
            Rarity = item.Rarity,
            ItemLevel = item.ItemLevel,
            ValuationCurrency = e.ValuationCurrency,
            MarketLow = e.RangeLow,
            MarketHigh = e.RangeHigh,
            MatchingListings = e.MatchingListings,
            Confidence = e.Confidence.ToString(),
            DisenchantValue = d?.TotalValue,
            DisenchantSummary = d is not null
                ? string.Join(", ", d.Lines.Select(l => $"{Formatting.Amount(l.Quantity)} {Formatting.Plural(l.Currency, l.Quantity)}"))
                : result.Rewards.Dust is { } dust ? $"{Formatting.Count(dust.Amount)} {DustEstimate.CurrencyName}" : null,
        });
    }

    [RelayCommand]
    private async Task CopyPriceAsync()
    {
        if (HasPrice)
        {
            await _clipboard.SetTextAsync($"{PriceMain} {PriceCurrency}");
        }
    }

    [RelayCommand]
    private void OpenTrade()
    {
        if (_session is null)
        {
            return;
        }

        // Always reflects the filters currently shown in the overlay.
        Formatting.OpenUrl(_pricing.BuildTradeUrl(_session));
    }

    [RelayCommand]
    private void Close() => _overlay.Close();

    /// <summary>"Open rooms (11)" / "Closed rooms (2)".</summary>
    internal static string RoomGroupTitle(ParsedItem item, bool open)
    {
        var count = 0;
        foreach (var room in item.TempleRooms)
        {
            if (room.IsOpen == open)
            {
                count++;
            }
        }

        return Loc.F(open ? Texts.SectionOpenRooms : Texts.SectionClosedRooms, count);
    }

    private static string BuildMeta(ParsedItem item)
    {
        if (item.Mercenary is { } merc)
        {
            var build = merc.Build is { } b ? Loc.F(Texts.MetaBuild, b) : Loc.T(Texts.MetaMercenary);
            return merc.Level is { } level ? $"{build} · {Loc.F(Texts.MetaLevel, level)}" : build;
        }

        var parts = new List<string>(4);
        parts.Add(item.Rarity switch
        {
            _ when item.Category == ItemCategory.Temple => Loc.T(Texts.MetaTemple),
            _ when item.Category == ItemCategory.Viscera => item.VisceraSlot is { } slot ? Loc.T(Texts.MetaViscera) + " · " + slot : Loc.T(Texts.MetaViscera),
            ItemRarity.DivinationCard => Loc.T(Texts.MetaDivinationCard),
            ItemRarity.Unknown => item.ItemClass ?? Loc.T(Texts.MetaItem),
            ItemRarity.Normal => Loc.T(Texts.RarityNormal),
            ItemRarity.Magic => Loc.T(Texts.RarityMagic),
            ItemRarity.Rare => Loc.T(Texts.RarityRare),
            ItemRarity.Unique => Loc.T(Texts.RarityUnique),
            ItemRarity.Currency => Loc.T(Texts.RarityCurrency),
            ItemRarity.Gem => Loc.T(Texts.RarityGem),
            ItemRarity.Quest => Loc.T(Texts.RarityQuest),
            _ => item.Rarity.ToString(),
        });
        if (item.MapTier is { } tier)
        {
            parts.Add(Loc.F(Texts.MetaTier, tier));
        }

        if (item.GemLevel is { } gl)
        {
            parts.Add(Loc.F(Texts.MetaLevel, gl));
        }

        if (item.ItemLevel is { } ilvl && item.Category is not (ItemCategory.Currency or ItemCategory.Gem))
        {
            parts.Add(Loc.F(Texts.MetaItemLevel, ilvl));
        }

        if (item.AreaLevel is { } areaLevel)
        {
            parts.Add(Loc.F(Texts.MetaAreaLevel, areaLevel));
        }

        if (item.Quality is > 0)
        {
            parts.Add(Loc.F(Texts.MetaQuality, item.Quality));
        }

        if (item.StackSize is { } stack && item.MaxStackSize is { } max)
        {
            parts.Add(Loc.F(Texts.MetaStack, stack, max));
        }

        if (item.IsCorrupted)
        {
            parts.Add(Loc.T(Texts.MetaCorrupted));
        }

        if (!item.IsIdentified)
        {
            parts.Add(Loc.T(Texts.MetaUnidentified));
        }

        return string.Join(" · ", parts);
    }

    /// <summary>Fills the trend row from the estimate's sparkline, or hides it.</summary>
    private void ShowTrend(PriceTrend? trend)
    {
        if (trend is null)
        {
            HasTrend = false;
            TrendPoints = NoTrendPoints;
            return;
        }

        // Inset by half the stroke so the extremes are not clipped.
        const double inset = 1;
        var projected = trend.Project(TrendWidth, TrendHeight - (2 * inset));
        var points = new List<Avalonia.Point>(projected.Length);
        foreach (var (x, y) in projected)
        {
            points.Add(new Avalonia.Point(x, y + inset));
        }

        TrendPoints = points;
        TrendText = trend.ChangeText;
        TrendPeriod = Loc.P(Texts.PriceTrendDays, trend.Days);
        TrendBrush = trend.Direction switch
        {
            TrendDirection.Up => Resource("SafeBrush"),
            TrendDirection.Down => Resource("DangerBrush"),
            _ => Resource("TextSecondaryBrush"),
        };
        HasTrend = true;
    }

    private static IBrush Resource(string key) =>
        Avalonia.Application.Current is { } app && app.TryGetResource(key, app.ActualThemeVariant, out var v) && v is IBrush b ? b : Brushes.Gray;
}
