using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GpuPreferenceManager.App.Services;
using GpuPreferenceManager.App.Theming;
using GpuPreferenceManager.Core.Adapters;
using GpuPreferenceManager.Core.Applications;
using GpuPreferenceManager.Core.History;
using GpuPreferenceManager.Core.Metrics;
using GpuPreferenceManager.Windows.Diagnostics;
using GpuPreferenceManager.Windows.Storage;
using Microsoft.Win32;

namespace GpuPreferenceManager.App.ViewModels;

public sealed partial class MainViewModel : ObservableObject, IAsyncDisposable
{
    private readonly IApplicationInventoryService _inventory;
    private readonly IGpuPreferenceChangeService _changes;
    private readonly IHistoryStore _history;
    private readonly IRollbackService _rollback;
    private readonly IIgnoredApplicationStore _ignored;
    private readonly SettingsService _settingsService;
    private readonly DiagnosticsExportService _diagnostics;
    private readonly AppIconService? _iconService;
    private readonly Action<string>? _applyTheme;
    private readonly Func<bool>? _isDarkThemeProvider;
    private readonly CancellationTokenSource _shutdown = new();
    private readonly Dictionary<string, ApplicationRowViewModel> _rowMap = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, AdapterTrendCardViewModel> _adapterTrendCardMap = new(StringComparer.OrdinalIgnoreCase);
    private readonly VramTrendTracker _appTrendTracker = new();
    private readonly VramTrendTracker _adapterTrendTracker = new();
    private CancellationTokenSource? _monitorLoopCts;
    private Task? _monitorTask;
    private AppSettings _settings;
    private IReadOnlyList<ExecutableGpuUsage> _lastSnapshot = [];
    private IReadOnlyList<ExecutableGpuUsage>? _deferredContextMenuSnapshot;
    private DateTimeOffset _lastSampleTimeUtc = DateTimeOffset.UtcNow;
    private bool _isRowContextMenuOpen;
    private bool _isUpdatingSettingsControl;

    [ObservableProperty]
    private bool _isPaused;

    [ObservableProperty]
    private string _status = "正在初始化…";

    [ObservableProperty]
    private string _searchText = string.Empty;

    [ObservableProperty]
    private int _selectedNavIndex;

    [ObservableProperty]
    private ApplicationRowViewModel? _selectedItem;

    [ObservableProperty]
    private HistoryEntry? _selectedHistory;

    [ObservableProperty]
    private bool _isLoadingHistoryItems;

    [ObservableProperty]
    private int _selectedCount;

    [ObservableProperty]
    private bool _hasWritableSelection;

    [ObservableProperty]
    private int _pendingCount;

    [ObservableProperty]
    private int _assignedCount;

    [ObservableProperty]
    private int _allCount;

    [ObservableProperty]
    private int _ignoredCount;

    [ObservableProperty]
    private int _exceptionalCount;

    [ObservableProperty]
    private int _discreteActiveCount;

    [ObservableProperty]
    private int _activeAdapterCount;

    [ObservableProperty]
    private int _excludedAdapterCount;

    [ObservableProperty]
    private string _discreteGpuSummary = "检测中…";

    [ObservableProperty]
    private string _integratedGpuSummary = "检测中…";

    [ObservableProperty]
    private bool _hasDiscreteGpu;

    [ObservableProperty]
    private bool _hasIntegratedGpu;

    [ObservableProperty]
    private int _usageFilterIndex;

    [ObservableProperty]
    private bool _isCustomUsageFilter;

    [ObservableProperty]
    private int _customFilterTargetIndex;

    [ObservableProperty]
    private double _customFilterMinimumMiB = 10;

    [ObservableProperty]
    private string _selectedThemeMode = "System";

    [ObservableProperty]
    private bool _isDarkTheme = true;

    [ObservableProperty]
    private int _samplingIntervalSeconds = 1;

    [ObservableProperty]
    private int _selectedTrendWindowIndex = 1;

    [ObservableProperty]
    private int _trendStatusFilterIndex;

    [ObservableProperty]
    private ApplicationRowViewModel? _selectedLeakItem;

    [ObservableProperty]
    private int _leakSuspectedCount;

    [ObservableProperty]
    private int _leakRisingCount;

    [ObservableProperty]
    private int _leakAlertCount;

    [ObservableProperty]
    private bool _hasLeakAlert;

    [ObservableProperty]
    private bool _hasSuspectedLeak;

    [ObservableProperty]
    private string _leakAlertBadgeText = string.Empty;

    [ObservableProperty]
    private string _leakOverviewSummary = "正在收集显存样本，积累 60 秒数据后开始判断趋势。";

    public MainViewModel(
        IApplicationInventoryService inventory,
        IGpuPreferenceChangeService changes,
        IHistoryStore history,
        IRollbackService rollback,
        IIgnoredApplicationStore ignored,
        SettingsService settingsService,
        DiagnosticsExportService diagnostics,
        AppSettings settings,
        AppIconService? iconService = null,
        Action<string>? applyTheme = null,
        string? dataDirectoryPath = null,
        Func<bool>? isDarkThemeProvider = null)
    {
        _inventory = inventory;
        _changes = changes;
        _history = history;
        _rollback = rollback;
        _ignored = ignored;
        _settingsService = settingsService;
        _diagnostics = diagnostics;
        _settings = settings;
        _iconService = iconService;
        _applyTheme = applyTheme;
        _isDarkThemeProvider = isDarkThemeProvider;
        DataDirectoryPath = string.IsNullOrWhiteSpace(dataDirectoryPath)
            ? ApplicationDataPaths.CreateDefault().Root
            : dataDirectoryPath;

        _isUpdatingSettingsControl = true;
        _selectedThemeMode = ThemeManager.NormalizeMode(settings.Theme);
        _samplingIntervalSeconds = Math.Clamp(settings.SamplingIntervalSeconds, 1, 10);
        _isDarkTheme = isDarkThemeProvider?.Invoke() ?? !string.Equals(_selectedThemeMode, "Light", StringComparison.OrdinalIgnoreCase);
        _isUpdatingSettingsControl = false;

        PendingRows = CreateView(ApplicationCategory.Pending);
        AssignedRows = CreateView(ApplicationCategory.Assigned);
        AllRows = CreateView(null);
        IgnoredRows = CreateView(ApplicationCategory.Ignored);
        ExceptionalRows = CreateView(ApplicationCategory.Exceptional);
        LeakRows = CreateLeakView();

        ApplyIntegratedCommand = new AsyncRelayCommand(
            () => ApplySpecificAsync(GpuAdapterRole.IntegratedOrPowerSaving),
            () => CanApplySpecific(GpuAdapterRole.IntegratedOrPowerSaving));
        ApplyDiscreteCommand = new AsyncRelayCommand(
            () => ApplySpecificAsync(GpuAdapterRole.DiscreteOrHighPerformance),
            () => CanApplySpecific(GpuAdapterRole.DiscreteOrHighPerformance));
        ApplyPowerSavingCommand = new AsyncRelayCommand(() => ApplyAsync(GpuPreferenceTarget.GenericPowerSaving, null), CanApplyGeneric);
        ApplyHighPerformanceCommand = new AsyncRelayCommand(() => ApplyAsync(GpuPreferenceTarget.GenericHighPerformance, null), CanApplyGeneric);
        ClearPreferenceCommand = new AsyncRelayCommand(() => ApplyAsync(GpuPreferenceTarget.WindowsDecides, null), CanApplyGeneric);
        IgnoreCommand = new AsyncRelayCommand(() => SetIgnoredAsync(true), HasSelection);
        UnignoreCommand = new AsyncRelayCommand(() => SetIgnoredAsync(false), HasSelection);

        QuickApplyIntegratedCommand = new AsyncRelayCommand(
            () => ApplyForSelectedItemAsync(SinglePreferenceAction.SpecificPowerSaving),
            () => CanApplyForSelectedItem(SinglePreferenceAction.SpecificPowerSaving));
        QuickApplyDiscreteCommand = new AsyncRelayCommand(
            () => ApplyForSelectedItemAsync(SinglePreferenceAction.SpecificHighPerformance),
            () => CanApplyForSelectedItem(SinglePreferenceAction.SpecificHighPerformance));
        QuickApplyPowerSavingCommand = new AsyncRelayCommand(
            () => ApplyForSelectedItemAsync(SinglePreferenceAction.GenericPowerSaving),
            () => CanApplyForSelectedItem(SinglePreferenceAction.GenericPowerSaving));
        QuickApplyHighPerformanceCommand = new AsyncRelayCommand(
            () => ApplyForSelectedItemAsync(SinglePreferenceAction.GenericHighPerformance),
            () => CanApplyForSelectedItem(SinglePreferenceAction.GenericHighPerformance));
        QuickClearPreferenceCommand = new AsyncRelayCommand(
            () => ApplyForSelectedItemAsync(SinglePreferenceAction.WindowsDecides),
            () => CanApplyForSelectedItem(SinglePreferenceAction.WindowsDecides));
        QuickToggleIgnoreCommand = new AsyncRelayCommand(
            ToggleIgnoreForSelectedItemAsync,
            () => SelectedItem is not null);

        SelectAllCurrentViewCommand = new RelayCommand(SelectAllInCurrentView);
        ClearSelectionCommand = new RelayCommand(ClearAllSelection, HasSelection);
        ClearSearchCommand = new RelayCommand(() => SearchText = string.Empty);
        CopyTextCommand = new RelayCommand<string>(CopyText);
        OpenContainingFolderCommand = new RelayCommand<string>(OpenContainingFolder, CanOpenContainingFolder);
        OpenDataDirectoryCommand = new RelayCommand(OpenDataDirectory);
        ToggleQuickThemeCommand = new RelayCommand(ToggleQuickTheme);
        SetThemeModeCommand = new RelayCommand<string>(mode =>
        {
            if (!string.IsNullOrWhiteSpace(mode))
            {
                SelectedThemeMode = ThemeManager.NormalizeMode(mode);
            }
        });
        SetSamplingIntervalCommand = new RelayCommand<int>(seconds =>
        {
            if (seconds is >= 1 and <= 10)
            {
                SamplingIntervalSeconds = seconds;
            }
        });

        RefreshHistoryCommand = new AsyncRelayCommand(RefreshHistoryAsync);
        UndoLatestCommand = new AsyncRelayCommand(UndoLatestAsync, () => CanUndoLatest);
        RollbackToSelectedCommand = new AsyncRelayCommand(RollbackToSelectedAsync, () => CanRollbackToSelected);
        RestoreBaselineCommand = new AsyncRelayCommand(RestoreBaselineAsync);
        ExportDiagnosticsCommand = new AsyncRelayCommand(ExportDiagnosticsAsync);
        ExcludeAdapterCommand = new AsyncRelayCommand<AdapterCardViewModel>(
            ExcludeAdapterAsync,
            static card => card?.CanExclude == true);
        RestoreAdapterCommand = new AsyncRelayCommand<AdapterCardViewModel>(
            RestoreAdapterAsync,
            static card => card?.CanRestore == true);
        ResetAdapterInclusionCommand = new AsyncRelayCommand<AdapterCardViewModel>(
            ResetAdapterInclusionAsync,
            static card => card?.IsForceIncluded == true);
        ApplySinglePreferenceCommand = new AsyncRelayCommand<SinglePreferenceRequest>(
            ApplySinglePreferenceAsync,
            CanApplySinglePreference);
        SetSingleIgnoredCommand = new AsyncRelayCommand<SingleIgnoreRequest>(SetSingleIgnoredAsync);
        OpenLeakMonitorCommand = new RelayCommand(() => SelectedNavIndex = 8);
        SetTrendWindowCommand = new RelayCommand<int>(index =>
        {
            if (index is >= 0 and <= 3)
            {
                SelectedTrendWindowIndex = index;
            }
        });
        ResetAllTrendBaselinesCommand = new RelayCommand(ResetAllTrendBaselines);
        ResetAppTrendBaselineCommand = new RelayCommand<ApplicationRowViewModel>(ResetAppTrendBaseline);
        ExportTrendCsvCommand = new AsyncRelayCommand(ExportTrendCsvAsync);
        LocateInAllAppsCommand = new RelayCommand<ApplicationRowViewModel>(LocateInAllApps);
    }

    public ObservableCollection<ApplicationRowViewModel> Rows { get; } = [];

    public ObservableCollection<GpuAdapterInfo> Adapters { get; } = [];

    public ObservableCollection<AdapterCardViewModel> AdapterCards { get; } = [];

    public ObservableCollection<AdapterCardViewModel> ExcludedAdapterCards { get; } = [];

    public ObservableCollection<AdapterTrendCardViewModel> AdapterTrendCards { get; } = [];

    public ObservableCollection<HistoryEntry> History { get; } = [];

    public ObservableCollection<TransactionItemState> SelectedHistoryItems { get; } = [];

    public ICollectionView PendingRows { get; }

    public ICollectionView AssignedRows { get; }

    public ICollectionView AllRows { get; }

    public ICollectionView IgnoredRows { get; }

    public ICollectionView ExceptionalRows { get; }

    public ICollectionView LeakRows { get; }

    public ICollectionView CurrentApplicationView => SelectedNavIndex switch
    {
        1 => AssignedRows,
        2 => AllRows,
        3 => IgnoredRows,
        4 => ExceptionalRows,
        _ => PendingRows,
    };

    public bool IsApplicationPage => SelectedNavIndex is >= 0 and <= 4;

    public bool IsHistoryPage => SelectedNavIndex == 5;

    public bool IsAdaptersPage => SelectedNavIndex == 6;

    public bool IsSettingsPage => SelectedNavIndex == 7;

    public bool IsLeakMonitorPage => SelectedNavIndex == 8;

    public VramTrendWindow SelectedTrendWindow => SelectedTrendWindowIndex switch
    {
        0 => VramTrendWindow.FiveMinutes,
        2 => VramTrendWindow.ThirtyMinutes,
        3 => VramTrendWindow.All,
        _ => VramTrendWindow.FifteenMinutes,
    };

    public bool IsTrendWindow5m
    {
        get => SelectedTrendWindowIndex == 0;
        set { if (value) SelectedTrendWindowIndex = 0; }
    }

    public bool IsTrendWindow15m
    {
        get => SelectedTrendWindowIndex == 1;
        set { if (value) SelectedTrendWindowIndex = 1; }
    }

    public bool IsTrendWindow30m
    {
        get => SelectedTrendWindowIndex == 2;
        set { if (value) SelectedTrendWindowIndex = 2; }
    }

    public bool IsTrendWindowAll
    {
        get => SelectedTrendWindowIndex == 3;
        set { if (value) SelectedTrendWindowIndex = 3; }
    }

    public string CurrentPageTitle => SelectedNavIndex switch
    {
        0 => "待处理应用",
        1 => "已指定偏好",
        2 => "全部 GPU 占用",
        3 => "已忽略列表",
        4 => "需留意进程",
        5 => "历史与回滚",
        6 => "显卡与系统",
        7 => "偏好与设置",
        8 => "显存趋势与泄露检测",
        _ => "GPU 偏好管理器",
    };

    public string CurrentPageSubtitle => SelectedNavIndex switch
    {
        0 => "正在使用 GPU、尚未设置明确偏好且未被忽略的常规应用程序。",
        1 => "已在 Windows 注册表中配置明确 GPU 偏好规则的程序。",
        2 => "按前台应用与后台进程分区展示实时占用；展开可查看每个子进程 PID 与独立显存。",
        3 => "仅在本工具中隐藏管理的程序，不会修改 Windows 图形设置或注册表。",
        4 => "通常为系统或受保护进程（无法读取完整路径）及包含未知字段的规则，不代表显卡异常。",
        5 => "每次偏好修改都会生成可审计事务并备份注册表，支持一键撤销或回滚至任意节点。",
        6 => "可在本工具内校准高性能 / 节能 GPU 角色或排除虚拟适配器，不改写 Windows 全局设置。",
        7 => "配置界面主题、实时采样周期及本地数据与诊断包导出。",
        8 => "持续追踪整卡与各程序的显存基线、谷值抬升及增长斜率，区分正常波动回落与疑似泄露。",
        _ => string.Empty,
    };

    public string DataDirectoryPath { get; }

    public bool IsThemeSystem
    {
        get => string.Equals(SelectedThemeMode, "System", StringComparison.OrdinalIgnoreCase);
        set { if (value) SelectedThemeMode = "System"; }
    }

    public bool IsThemeDark
    {
        get => string.Equals(SelectedThemeMode, "Dark", StringComparison.OrdinalIgnoreCase);
        set { if (value) SelectedThemeMode = "Dark"; }
    }

    public bool IsThemeLight
    {
        get => string.Equals(SelectedThemeMode, "Light", StringComparison.OrdinalIgnoreCase);
        set { if (value) SelectedThemeMode = "Light"; }
    }

    public bool IsInterval1
    {
        get => SamplingIntervalSeconds == 1;
        set { if (value) SamplingIntervalSeconds = 1; }
    }

    public bool IsInterval2
    {
        get => SamplingIntervalSeconds == 2;
        set { if (value) SamplingIntervalSeconds = 2; }
    }

    public bool IsInterval3
    {
        get => SamplingIntervalSeconds == 3;
        set { if (value) SamplingIntervalSeconds = 3; }
    }

    public bool IsInterval5
    {
        get => SamplingIntervalSeconds == 5;
        set { if (value) SamplingIntervalSeconds = 5; }
    }

    public string QuickThemeTooltip => IsDarkTheme ? "切换为浅色主题" : "切换为深色主题";

    public string PauseButtonText => IsPaused ? "已暂停采样 · 点击恢复" : "暂停实时采样";

    public bool HasHistory => History.Count > 0;

    public int HistoryCount => History.Count;

    public bool HasSelectedHistory => SelectedHistory is not null;

    public bool CanUndoLatest => History.Any(static entry => entry.Status == TransactionStatus.Applied);

    public bool CanRollbackToSelected => SelectedHistory is not null;

    public IAsyncRelayCommand ApplyIntegratedCommand { get; }

    public IAsyncRelayCommand ApplyDiscreteCommand { get; }

    public IAsyncRelayCommand ApplyPowerSavingCommand { get; }

    public IAsyncRelayCommand ApplyHighPerformanceCommand { get; }

    public IAsyncRelayCommand ClearPreferenceCommand { get; }

    public IAsyncRelayCommand IgnoreCommand { get; }

    public IAsyncRelayCommand UnignoreCommand { get; }

    public IAsyncRelayCommand QuickApplyIntegratedCommand { get; }

    public IAsyncRelayCommand QuickApplyDiscreteCommand { get; }

    public IAsyncRelayCommand QuickApplyPowerSavingCommand { get; }

    public IAsyncRelayCommand QuickApplyHighPerformanceCommand { get; }

    public IAsyncRelayCommand QuickClearPreferenceCommand { get; }

    public IAsyncRelayCommand QuickToggleIgnoreCommand { get; }

    public IRelayCommand SelectAllCurrentViewCommand { get; }

    public IRelayCommand ClearSelectionCommand { get; }

    public IRelayCommand ClearSearchCommand { get; }

    public IRelayCommand<string> CopyTextCommand { get; }

    public IRelayCommand<string> OpenContainingFolderCommand { get; }

    public IRelayCommand OpenDataDirectoryCommand { get; }

    public IRelayCommand ToggleQuickThemeCommand { get; }

    public IRelayCommand<string> SetThemeModeCommand { get; }

    public IRelayCommand<int> SetSamplingIntervalCommand { get; }

    public IAsyncRelayCommand RefreshHistoryCommand { get; }

    public IAsyncRelayCommand UndoLatestCommand { get; }

    public IAsyncRelayCommand RollbackToSelectedCommand { get; }

    public IAsyncRelayCommand RestoreBaselineCommand { get; }

    public IAsyncRelayCommand ExportDiagnosticsCommand { get; }

    public IAsyncRelayCommand<AdapterCardViewModel> ExcludeAdapterCommand { get; }

    public IAsyncRelayCommand<AdapterCardViewModel> RestoreAdapterCommand { get; }

    public IAsyncRelayCommand<AdapterCardViewModel> ResetAdapterInclusionCommand { get; }

    public IAsyncRelayCommand<SinglePreferenceRequest> ApplySinglePreferenceCommand { get; }

    public IAsyncRelayCommand<SingleIgnoreRequest> SetSingleIgnoredCommand { get; }

    public IRelayCommand OpenLeakMonitorCommand { get; }

    public IRelayCommand<int> SetTrendWindowCommand { get; }

    public IRelayCommand ResetAllTrendBaselinesCommand { get; }

    public IRelayCommand<ApplicationRowViewModel> ResetAppTrendBaselineCommand { get; }

    public IAsyncRelayCommand ExportTrendCsvCommand { get; }

    public IRelayCommand<ApplicationRowViewModel> LocateInAllAppsCommand { get; }

    public AppSettings Settings => _settings;

    public void Start()
    {
        StartMonitorLoop();
        _ = RefreshHistoryAsync();
    }

    public void SyncEffectiveThemeState()
    {
        if (_isDarkThemeProvider is not null)
        {
            IsDarkTheme = _isDarkThemeProvider();
            OnPropertyChanged(nameof(QuickThemeTooltip));
        }
    }

    /// <summary>
    /// 右键菜单打开时冻结表格视图，采样仍在后台继续且只保留最新样本。
    /// </summary>
    public void SetRowContextMenuOpen(bool isOpen)
    {
        _isRowContextMenuOpen = isOpen;
        if (isOpen || _deferredContextMenuSnapshot is null)
        {
            return;
        }

        IReadOnlyList<ExecutableGpuUsage> latest = _deferredContextMenuSnapshot;
        _deferredContextMenuSnapshot = null;
        ApplySnapshot(latest);
    }

    public async ValueTask DisposeAsync()
    {
        _shutdown.Cancel();
        if (_monitorLoopCts is not null)
        {
            await _monitorLoopCts.CancelAsync();
        }

        if (_monitorTask is not null)
        {
            try
            {
                await _monitorTask;
            }
            catch (OperationCanceledException)
            {
            }
        }

        _monitorLoopCts?.Dispose();
        await _inventory.DisposeAsync();
        _shutdown.Dispose();
    }

    public async Task SaveWindowSettingsAsync(double width, double height, double left, double top)
    {
        _settings = _settings with
        {
            WindowWidth = width,
            WindowHeight = height,
            WindowLeft = left,
            WindowTop = top,
        };
        await _settingsService.SaveAsync(_settings, CancellationToken.None);
    }

    partial void OnIsPausedChanged(bool value)
    {
        OnPropertyChanged(nameof(PauseButtonText));
        if (value)
        {
            Status = $"已暂停采样 · 当前显示 {Rows.Count} 个程序";
        }
    }

    partial void OnSelectedNavIndexChanged(int value)
    {
        OnPropertyChanged(nameof(CurrentApplicationView));
        OnPropertyChanged(nameof(IsApplicationPage));
        OnPropertyChanged(nameof(IsHistoryPage));
        OnPropertyChanged(nameof(IsAdaptersPage));
        OnPropertyChanged(nameof(IsSettingsPage));
        OnPropertyChanged(nameof(IsLeakMonitorPage));
        OnPropertyChanged(nameof(CurrentPageTitle));
        OnPropertyChanged(nameof(CurrentPageSubtitle));
    }

    partial void OnSelectedTrendWindowIndexChanged(int value)
    {
        OnPropertyChanged(nameof(SelectedTrendWindow));
        OnPropertyChanged(nameof(IsTrendWindow5m));
        OnPropertyChanged(nameof(IsTrendWindow15m));
        OnPropertyChanged(nameof(IsTrendWindow30m));
        OnPropertyChanged(nameof(IsTrendWindowAll));
        RefreshTrendAnalyses();
        LeakRows.Refresh();
    }

    partial void OnTrendStatusFilterIndexChanged(int value) => LeakRows.Refresh();

    partial void OnSelectedThemeModeChanged(string value)
    {
        OnPropertyChanged(nameof(IsThemeSystem));
        OnPropertyChanged(nameof(IsThemeDark));
        OnPropertyChanged(nameof(IsThemeLight));
        if (_isUpdatingSettingsControl)
        {
            return;
        }

        string normalized = ThemeManager.NormalizeMode(value);
        _applyTheme?.Invoke(normalized);
        SyncEffectiveThemeState();
        _ = PersistSettingsAsync(_settings with { Theme = normalized }, $"已切换外观主题：{FormatThemeMode(normalized)}");
    }

    partial void OnIsDarkThemeChanged(bool value) => OnPropertyChanged(nameof(QuickThemeTooltip));

    partial void OnSamplingIntervalSecondsChanged(int value)
    {
        OnPropertyChanged(nameof(IsInterval1));
        OnPropertyChanged(nameof(IsInterval2));
        OnPropertyChanged(nameof(IsInterval3));
        OnPropertyChanged(nameof(IsInterval5));
        if (_isUpdatingSettingsControl)
        {
            return;
        }

        int clamped = Math.Clamp(value, 1, 10);
        _ = PersistSettingsAsync(_settings with { SamplingIntervalSeconds = clamped }, $"采样间隔已更新为每 {clamped} 秒。");
        _ = RestartMonitorLoopAsync();
    }

    partial void OnSearchTextChanged(string value)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            foreach (ApplicationRowViewModel row in Rows.Where(row => row.Processes.Any(process =>
                         process.DisplayName.Contains(value, StringComparison.OrdinalIgnoreCase)
                         || process.ProcessName.Contains(value, StringComparison.OrdinalIgnoreCase)
                         || process.ExecutablePath.Contains(value, StringComparison.OrdinalIgnoreCase)
                         || process.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture).Contains(value, StringComparison.OrdinalIgnoreCase))))
            {
                row.AreProcessesExpanded = true;
            }
        }

        RefreshViews();
    }

    partial void OnUsageFilterIndexChanged(int value)
    {
        IsCustomUsageFilter = value == 4;
        RefreshViews();
    }

    partial void OnCustomFilterTargetIndexChanged(int value) => RefreshViews();

    partial void OnCustomFilterMinimumMiBChanged(double value) => RefreshViews();

    partial void OnSelectedItemChanged(ApplicationRowViewModel? oldValue, ApplicationRowViewModel? newValue)
    {
        if (oldValue is not null)
        {
            oldValue.IsDetailSelected = false;
        }

        if (newValue is not null)
        {
            newValue.IsDetailSelected = true;
            newValue.EnsureIconLoaded(_iconService);
            SelectedLeakItem ??= newValue;
        }

        NotifyCommandStates();
    }

    partial void OnSelectedHistoryChanged(HistoryEntry? value)
    {
        OnPropertyChanged(nameof(HasSelectedHistory));
        OnPropertyChanged(nameof(CanRollbackToSelected));
        RollbackToSelectedCommand.NotifyCanExecuteChanged();
        _ = LoadHistoryItemsAsync(value);
    }

    private void StartMonitorLoop()
    {
        if (_monitorTask is not null)
        {
            return;
        }

        _monitorLoopCts = CancellationTokenSource.CreateLinkedTokenSource(_shutdown.Token);
        _monitorTask = MonitorAsync(_monitorLoopCts.Token);
    }

    private async Task RestartMonitorLoopAsync()
    {
        if (_monitorTask is null)
        {
            return;
        }

        CancellationTokenSource? previousCts = _monitorLoopCts;
        Task? previousTask = _monitorTask;
        _monitorLoopCts = null;
        _monitorTask = null;

        if (previousCts is not null)
        {
            await previousCts.CancelAsync();
        }

        if (previousTask is not null)
        {
            try
            {
                await previousTask;
            }
            catch (OperationCanceledException)
            {
            }
        }

        previousCts?.Dispose();
        if (!_shutdown.IsCancellationRequested)
        {
            StartMonitorLoop();
        }
    }

    private async Task PersistSettingsAsync(AppSettings updated, string successMessage)
    {
        try
        {
            _settings = updated;
            await _settingsService.SaveAsync(updated, CancellationToken.None);
            OnPropertyChanged(nameof(Settings));
            Status = successMessage;
        }
        catch (Exception exception)
        {
            Status = $"保存设置失败：{exception.Message}";
        }
    }

    private void ToggleQuickTheme()
    {
        SelectedThemeMode = IsDarkTheme ? "Light" : "Dark";
    }

    private static string FormatThemeMode(string mode) => mode.ToUpperInvariant() switch
    {
        "DARK" => "深色模式",
        "LIGHT" => "浅色模式",
        _ => "跟随系统",
    };

    private ListCollectionView CreateView(ApplicationCategory? category)
    {
        ListCollectionView view = new(Rows);
        view.Filter = item => item is ApplicationRowViewModel row
            && (category is null || row.Category == category)
            && MatchesUsageFilter(row)
            && (string.IsNullOrWhiteSpace(SearchText) || row.MatchesSearch(SearchText));
        PropertyGroupDescription sectionGroup = new(nameof(ApplicationRowViewModel.ProcessSection));
        sectionGroup.GroupNames.Add("前台应用");
        sectionGroup.GroupNames.Add("后台进程");
        view.GroupDescriptions.Add(sectionGroup);
        view.SortDescriptions.Add(new SortDescription(nameof(ApplicationRowViewModel.TotalDedicatedBytes), ListSortDirection.Descending));
        if (view.CanChangeLiveFiltering)
        {
            view.LiveFilteringProperties.Add(nameof(ApplicationRowViewModel.Category));
            view.LiveFilteringProperties.Add(nameof(ApplicationRowViewModel.TotalDedicatedBytes));
            view.LiveFilteringProperties.Add(nameof(ApplicationRowViewModel.DedicatedBytes));
            view.IsLiveFiltering = true;
        }

        if (view.CanChangeLiveGrouping)
        {
            view.LiveGroupingProperties.Add(nameof(ApplicationRowViewModel.ProcessSection));
            view.IsLiveGrouping = true;
        }

        if (view.CanChangeLiveSorting)
        {
            view.LiveSortingProperties.Add(nameof(ApplicationRowViewModel.TotalDedicatedBytes));
            view.LiveSortingProperties.Add(nameof(ApplicationRowViewModel.DisplayName));
            view.LiveSortingProperties.Add(nameof(ApplicationRowViewModel.ActualGpuTable));
            view.LiveSortingProperties.Add(nameof(ApplicationRowViewModel.Preference));
            view.IsLiveSorting = true;
        }

        return view;
    }

    private ListCollectionView CreateLeakView()
    {
        ListCollectionView view = new(Rows);
        view.Filter = item => item is ApplicationRowViewModel row
            && MatchesTrendFilter(row)
            && (string.IsNullOrWhiteSpace(SearchText) || row.MatchesSearch(SearchText));
        view.SortDescriptions.Add(new SortDescription(nameof(ApplicationRowViewModel.TrendRiskScore), ListSortDirection.Descending));
        view.SortDescriptions.Add(new SortDescription(nameof(ApplicationRowViewModel.TotalDedicatedBytes), ListSortDirection.Descending));
        if (view.CanChangeLiveFiltering)
        {
            view.LiveFilteringProperties.Add(nameof(ApplicationRowViewModel.TrendStatus));
            view.LiveFilteringProperties.Add(nameof(ApplicationRowViewModel.HasTrendAlert));
            view.LiveFilteringProperties.Add(nameof(ApplicationRowViewModel.IsTrendRecovered));
            view.LiveFilteringProperties.Add(nameof(ApplicationRowViewModel.TotalDedicatedBytes));
            view.IsLiveFiltering = true;
        }

        if (view.CanChangeLiveSorting)
        {
            view.LiveSortingProperties.Add(nameof(ApplicationRowViewModel.TrendRiskScore));
            view.LiveSortingProperties.Add(nameof(ApplicationRowViewModel.TotalDedicatedBytes));
            view.LiveSortingProperties.Add(nameof(ApplicationRowViewModel.DisplayName));
            view.IsLiveSorting = true;
        }

        return view;
    }

    private bool MatchesTrendFilter(ApplicationRowViewModel row) => TrendStatusFilterIndex switch
    {
        1 => row.HasTrendAlert,
        2 => row.HasTrendAlert || row.IsTrendRecovered,
        3 => true,
        _ => row.TotalDedicatedBytes >= 100 * 1024 || row.HasTrendAlert || row.IsTrendRecovered,
    };

    private async Task MonitorAsync(CancellationToken cancellationToken)
    {
        try
        {
            await foreach (IReadOnlyList<ExecutableGpuUsage> snapshot in _inventory.MonitorAsync(
                               TimeSpan.FromSeconds(Math.Clamp(_settings.SamplingIntervalSeconds, 1, 10)),
                               cancellationToken))
            {
                if (IsPaused)
                {
                    continue;
                }

                await Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    if (_isRowContextMenuOpen)
                    {
                        _deferredContextMenuSnapshot = snapshot;
                    }
                    else
                    {
                        ApplySnapshot(snapshot);
                    }
                });
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            Status = $"GPU 采样不可用：{exception.Message}；注册表管理仍可使用。";
        }
    }

    private void ApplySnapshot(IReadOnlyList<ExecutableGpuUsage> snapshot)
    {
        _lastSnapshot = snapshot;
        RefreshAdapterCollections();
        HashSet<GpuAdapterId> excludedAdapterIds = _inventory.Adapters
            .Where(static adapter => adapter.Role == GpuAdapterRole.Excluded)
            .Select(static adapter => adapter.Id)
            .ToHashSet();
        DateTimeOffset sampleTimeUtc = snapshot.Count > 0
            ? snapshot.Max(static item => item.LastSeenUtc)
            : DateTimeOffset.UtcNow;
        _lastSampleTimeUtc = sampleTimeUtc;

        Dictionary<GpuAdapterId, (long Dedicated, long Shared)> adapterTotals = [];
        HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);
        foreach (ExecutableGpuUsage item in snapshot)
        {
            seen.Add(item.ExecutablePath);
            if (!_rowMap.TryGetValue(item.ExecutablePath, out ApplicationRowViewModel? row))
            {
                row = new() { ExecutablePath = item.ExecutablePath };
                row.PropertyChanged += (_, args) =>
                {
                    if (args.PropertyName == nameof(ApplicationRowViewModel.IsSelected))
                    {
                        if (row.IsSelected)
                        {
                            SelectedItem = row;
                        }

                        UpdateSelectionState();
                        NotifyCommandStates();
                    }
                    else if (args.PropertyName == nameof(ApplicationRowViewModel.SelectedPreferenceTarget)
                        || args.PropertyName == nameof(ApplicationRowViewModel.HasReadablePath))
                    {
                        NotifyCommandStates();
                    }
                };
                _rowMap[item.ExecutablePath] = row;
                Rows.Add(row);
            }

            row.Update(item, _inventory.Adapters);
            row.EnsureIconLoaded(_iconService);

            long appDedicated = 0;
            long appShared = 0;
            foreach ((GpuAdapterId adapterId, AggregatedAdapterUsage usage) in item.AdapterUsages)
            {
                if (excludedAdapterIds.Contains(adapterId))
                {
                    continue;
                }

                appDedicated += usage.DedicatedBytes;
                appShared += usage.SharedBytes;
                (long curDed, long curShared) = adapterTotals.GetValueOrDefault(adapterId);
                adapterTotals[adapterId] = (curDed + usage.DedicatedBytes, curShared + usage.SharedBytes);
            }

            _appTrendTracker.Record(item.ExecutablePath, item.LastSeenUtc, appDedicated, appShared);
        }

        foreach (AdapterTrendCardViewModel card in AdapterTrendCards)
        {
            GpuAdapterInfo? matchingAdapter = _inventory.Adapters.FirstOrDefault(
                adapter => $"{adapter.Id.LuidHighPart:X8}:{adapter.Id.LuidLowPart:X8}" == card.AdapterKey);
            if (matchingAdapter is null)
            {
                continue;
            }

            (long totalDed, long totalShared) = adapterTotals.GetValueOrDefault(matchingAdapter.Id);
            _adapterTrendTracker.Record(card.AdapterKey, sampleTimeUtc, totalDed, totalShared);
        }

        foreach (ApplicationRowViewModel row in Rows.ToList())
        {
            if (!seen.Contains(row.ExecutablePath) && ++row.MissingSamples >= 2)
            {
                if (ReferenceEquals(SelectedItem, row))
                {
                    SelectedItem = null;
                }

                if (ReferenceEquals(SelectedLeakItem, row))
                {
                    SelectedLeakItem = null;
                }

                Rows.Remove(row);
                _rowMap.Remove(row.ExecutablePath);
                _appTrendTracker.Reset(row.ExecutablePath);
            }
        }

        RefreshTrendAnalyses();
        if (SelectedLeakItem is null)
        {
            SelectedLeakItem = LeakRows.Cast<ApplicationRowViewModel>().FirstOrDefault()
                ?? Rows.OrderByDescending(static row => row.TrendRiskScore).FirstOrDefault();
        }

        UpdateCategoryCounts();
        UpdateSelectionState();
        Status = $"实时监控中 · {DateTimeOffset.Now:T} · {Rows.Count} 个程序";
        NotifyCommandStates();
    }

    private void UpdateCategoryCounts()
    {
        int pending = 0;
        int assigned = 0;
        int all = 0;
        int ignored = 0;
        int exceptional = 0;
        int discreteActive = 0;

        foreach (ApplicationRowViewModel row in Rows)
        {
            if (row.UsesDiscreteGpu)
            {
                discreteActive++;
            }

            if (!MatchesUsageFilter(row))
            {
                continue;
            }

            if (!string.IsNullOrWhiteSpace(SearchText) && !row.MatchesSearch(SearchText))
            {
                continue;
            }

            all++;
            switch (row.Category)
            {
                case ApplicationCategory.Pending:
                    pending++;
                    break;
                case ApplicationCategory.Assigned:
                    assigned++;
                    break;
                case ApplicationCategory.Ignored:
                    ignored++;
                    break;
                case ApplicationCategory.Exceptional:
                    exceptional++;
                    break;
            }
        }

        PendingCount = pending;
        AssignedCount = assigned;
        AllCount = all;
        IgnoredCount = ignored;
        ExceptionalCount = exceptional;
        DiscreteActiveCount = discreteActive;
    }

    private void RefreshAdapterCollections()
    {
        if (Adapters.SequenceEqual(_inventory.Adapters))
        {
            return;
        }

        Adapters.Clear();
        AdapterCards.Clear();
        ExcludedAdapterCards.Clear();
        ExcludedAdapterCount = 0;
        foreach (GpuAdapterInfo adapter in _inventory.Adapters)
        {
            Adapters.Add(adapter);
            AdapterCardViewModel card = new(adapter, UpdateAdapterRoleAsync);
            if (adapter.Role == GpuAdapterRole.Excluded)
            {
                ExcludedAdapterCount++;
                ExcludedAdapterCards.Add(card);
            }
            else
            {
                AdapterCards.Add(card);
            }
        }

        ActiveAdapterCount = AdapterCards.Count;
        SyncAdapterTrendCards();
        GpuAdapterInfo? discrete = Adapters.FirstOrDefault(static item => item.Role == GpuAdapterRole.DiscreteOrHighPerformance && item.IsAssignable);
        GpuAdapterInfo? integrated = Adapters.FirstOrDefault(static item => item.Role == GpuAdapterRole.IntegratedOrPowerSaving && item.IsAssignable);
        HasDiscreteGpu = discrete is not null;
        HasIntegratedGpu = integrated is not null;
        DiscreteGpuSummary = discrete?.Name ?? "未识别唯一可分配独显";
        IntegratedGpuSummary = integrated?.Name ?? "未识别唯一可分配核显";
    }

    private void SyncAdapterTrendCards()
    {
        HashSet<string> activeKeys = new(StringComparer.OrdinalIgnoreCase);
        foreach (GpuAdapterInfo adapter in Adapters.Where(static item => item.Role != GpuAdapterRole.Excluded))
        {
            string key = $"{adapter.Id.LuidHighPart:X8}:{adapter.Id.LuidLowPart:X8}";
            activeKeys.Add(key);
            if (!_adapterTrendCardMap.ContainsKey(key))
            {
                AdapterTrendCardViewModel card = new(adapter);
                _adapterTrendCardMap[key] = card;
                AdapterTrendCards.Add(card);
            }
        }

        foreach (AdapterTrendCardViewModel card in AdapterTrendCards.ToList())
        {
            if (!activeKeys.Contains(card.AdapterKey))
            {
                AdapterTrendCards.Remove(card);
                _adapterTrendCardMap.Remove(card.AdapterKey);
                _adapterTrendTracker.Reset(card.AdapterKey);
            }
        }
    }

    private void RefreshTrendAnalyses()
    {
        VramTrendWindow window = SelectedTrendWindow;
        int suspected = 0;
        int rising = 0;
        int recovered = 0;
        int warming = 0;

        foreach (ApplicationRowViewModel row in Rows)
        {
            VramTrendAnalysis analysis = _appTrendTracker.Analyze(row.ExecutablePath, window, _lastSampleTimeUtc);
            row.ApplyTrend(analysis);
            switch (analysis.Status)
            {
                case VramTrendStatus.SuspectedLeak:
                    suspected++;
                    break;
                case VramTrendStatus.Rising:
                    rising++;
                    break;
                case VramTrendStatus.Recovered:
                    recovered++;
                    break;
                case VramTrendStatus.WarmingUp:
                    warming++;
                    break;
            }
        }

        foreach (AdapterTrendCardViewModel card in AdapterTrendCards)
        {
            VramTrendAnalysis analysis = _adapterTrendTracker.Analyze(card.AdapterKey, window, _lastSampleTimeUtc);
            card.ApplyTrend(analysis);
        }

        LeakSuspectedCount = suspected;
        LeakRisingCount = rising;
        LeakAlertCount = suspected + rising;
        HasLeakAlert = LeakAlertCount > 0;
        HasSuspectedLeak = suspected > 0;
        LeakAlertBadgeText = suspected > 0
            ? $"疑似泄露 {suspected}"
            : rising > 0
                ? $"持续上涨 {rising}"
                : string.Empty;

        string windowLabel = VramTrendTracker.GetWindowLabel(window);
        LeakOverviewSummary = suspected > 0
            ? $"在“{windowLabel}”窗口内发现 {suspected} 个疑似显存泄露、{rising} 个持续上涨程序，请优先查看下方曲线。"
            : rising > 0
                ? $"在“{windowLabel}”窗口内暂无确认泄露，有 {rising} 个程序正在持续上涨（已回落 {recovered} 个）。"
                : warming == Rows.Count && Rows.Count > 0
                    ? $"正在积累“{windowLabel}”窗口数据，满 60 秒后开始趋势与泄露判断。"
                    : $"在“{windowLabel}”窗口内暂未发现明显显存泄露（已回落 {recovered} 个）。";
    }

    private void ResetAllTrendBaselines()
    {
        _appTrendTracker.ResetAll();
        _adapterTrendTracker.ResetAll();
        if (_lastSnapshot.Count > 0)
        {
            ApplySnapshot(_lastSnapshot);
        }
        else
        {
            RefreshTrendAnalyses();
        }

        Status = "已重置全部显存趋势基线，开始重新观察。";
    }

    private void ResetAppTrendBaseline(ApplicationRowViewModel? row)
    {
        ApplicationRowViewModel? target = row ?? SelectedLeakItem ?? SelectedItem;
        if (target is null)
        {
            return;
        }

        _appTrendTracker.Reset(target.ExecutablePath);
        _appTrendTracker.Record(
            target.ExecutablePath,
            _lastSampleTimeUtc,
            target.TotalDedicatedBytes,
            target.SharedBytes);
        target.ApplyTrend(_appTrendTracker.Analyze(target.ExecutablePath, SelectedTrendWindow, _lastSampleTimeUtc));
        Status = $"已重置 {target.DisplayName} 的显存趋势基线。";
    }

    private void LocateInAllApps(ApplicationRowViewModel? row)
    {
        ApplicationRowViewModel? target = row ?? SelectedLeakItem;
        if (target is null)
        {
            return;
        }

        UsageFilterIndex = 3;
        SelectedNavIndex = 2;
        SelectedItem = target;
    }

    private async Task ExportTrendCsvAsync()
    {
        SaveFileDialog dialog = new()
        {
            Title = "导出显存趋势记录",
            Filter = "CSV 文件 (*.csv)|*.csv",
            FileName = string.Create(CultureInfo.InvariantCulture, $"vram-trend-{DateTime.Now:yyyyMMdd-HHmmss}.csv"),
        };
        if (dialog.ShowDialog() != true)
        {
            return;
        }

        VramTrendWindow window = SelectedTrendWindow;
        StringBuilder csv = new();
        csv.AppendLine("类型,名称,状态,观察时长(秒),采样数,起始专用(MiB),当前专用(MiB),最低专用(MiB),峰值专用(MiB),净增专用(MiB),专用斜率(MiB/分),专用R²,起始共享(MiB),当前共享(MiB),净增共享(MiB),共享斜率(MiB/分),结论,路径");
        const double MiB = 1024d * 1024d;
        foreach (AdapterTrendCardViewModel card in AdapterTrendCards)
        {
            VramTrendAnalysis analysis = _adapterTrendTracker.Analyze(card.AdapterKey, window, _lastSampleTimeUtc);
            AppendCsvRow(csv, "显卡总计", card.Name, analysis, card.AdapterKey, MiB);
        }

        foreach (ApplicationRowViewModel row in Rows.OrderByDescending(static r => r.TrendRiskScore))
        {
            VramTrendAnalysis analysis = _appTrendTracker.Analyze(row.ExecutablePath, window, _lastSampleTimeUtc);
            AppendCsvRow(csv, "应用程序", row.DisplayName, analysis, row.ExecutablePath, MiB);
        }

        csv.AppendLine();
        csv.AppendLine("时间(本地),类型,名称,专用(MiB),共享(MiB)");
        foreach (AdapterTrendCardViewModel card in AdapterTrendCards)
        {
            foreach (VramSamplePoint sample in _adapterTrendTracker.GetRawSamples(card.AdapterKey, window, _lastSampleTimeUtc))
            {
                csv.AppendLine(string.Create(
                    CultureInfo.InvariantCulture,
                    $"{sample.SampleTimeUtc.ToLocalTime():yyyy-MM-dd HH:mm:ss},显卡总计,{EscapeCsv(card.Name)},{sample.DedicatedBytes / MiB:F2},{sample.SharedBytes / MiB:F2}"));
            }
        }

        foreach (ApplicationRowViewModel row in Rows.OrderByDescending(static r => r.TrendRiskScore))
        {
            foreach (VramSamplePoint sample in _appTrendTracker.GetRawSamples(row.ExecutablePath, window, _lastSampleTimeUtc))
            {
                csv.AppendLine(string.Create(
                    CultureInfo.InvariantCulture,
                    $"{sample.SampleTimeUtc.ToLocalTime():yyyy-MM-dd HH:mm:ss},应用程序,{EscapeCsv(row.DisplayName)},{sample.DedicatedBytes / MiB:F2},{sample.SharedBytes / MiB:F2}"));
            }
        }

        try
        {
            await File.WriteAllTextAsync(dialog.FileName, csv.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
            Status = $"已导出显存趋势 CSV：{dialog.FileName}";
        }
        catch (Exception exception)
        {
            Status = $"导出显存趋势失败：{exception.Message}";
        }
    }

    private static void AppendCsvRow(StringBuilder csv, string kind, string name, VramTrendAnalysis analysis, string path, double mib) =>
        csv.AppendLine(string.Create(
            CultureInfo.InvariantCulture,
            $"{kind},{EscapeCsv(name)},{EscapeCsv(analysis.StatusLabel)},{analysis.ObservedDuration.TotalSeconds:F0},{analysis.SampleCount},{analysis.BaselineDedicatedBytes / mib:F2},{analysis.CurrentDedicatedBytes / mib:F2},{analysis.MinDedicatedBytes / mib:F2},{analysis.MaxDedicatedBytes / mib:F2},{analysis.DeltaDedicatedBytes / mib:F2},{analysis.DedicatedSlopeMiBPerMinute:F2},{analysis.DedicatedRSquared:F3},{analysis.BaselineSharedBytes / mib:F2},{analysis.CurrentSharedBytes / mib:F2},{analysis.DeltaSharedBytes / mib:F2},{analysis.SharedSlopeMiBPerMinute:F2},{EscapeCsv(analysis.Summary)},{EscapeCsv(path)}"));

    private static string EscapeCsv(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        return value.ContainsAny([',', '"', '\r', '\n'])
            ? $"\"{value.Replace("\"", "\"\"", StringComparison.Ordinal)}\""
            : value;
    }

    private bool MatchesUsageFilter(ApplicationRowViewModel row) => UsageFilterIndex switch
    {
        1 => row.DedicatedBytes >= 100 * 1024,
        2 => row.DedicatedBytes >= 10L * 1024 * 1024,
        3 => true,
        4 => (CustomFilterTargetIndex == 1 ? row.DedicatedBytes : row.TotalDedicatedBytes) >= CustomFilterThresholdBytes,
        5 => row.HasTrendAlert,
        _ => row.TotalDedicatedBytes >= 100 * 1024,
    };

    private long CustomFilterThresholdBytes => double.IsFinite(CustomFilterMinimumMiB)
        ? checked((long)(Math.Clamp(CustomFilterMinimumMiB, 0, 1024 * 1024) * 1024 * 1024))
        : 0;

    private void SelectAllInCurrentView()
    {
        foreach (object item in CurrentApplicationView)
        {
            if (item is ApplicationRowViewModel row)
            {
                row.IsSelected = true;
            }
        }
    }

    private void ClearAllSelection()
    {
        foreach (ApplicationRowViewModel row in Rows)
        {
            row.IsSelected = false;
        }
    }

    private void CopyText(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        try
        {
            Clipboard.SetText(text);
            Status = "已复制到剪贴板。";
        }
        catch (Exception exception)
        {
            Status = $"复制失败：{exception.Message}";
        }
    }

    private static bool CanOpenContainingFolder(string? executablePath) =>
        !string.IsNullOrWhiteSpace(executablePath)
        && !executablePath.StartsWith("<pid:", StringComparison.Ordinal)
        && File.Exists(executablePath);

    private void OpenContainingFolder(string? executablePath)
    {
        if (!CanOpenContainingFolder(executablePath))
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{executablePath}\"")
            {
                UseShellExecute = true,
            });
        }
        catch (Exception exception)
        {
            Status = $"打开文件位置失败：{exception.Message}";
        }
    }

    private void OpenDataDirectory()
    {
        try
        {
            Directory.CreateDirectory(DataDirectoryPath);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{DataDirectoryPath}\"")
            {
                UseShellExecute = true,
            });
        }
        catch (Exception exception)
        {
            Status = $"打开数据目录失败：{exception.Message}";
        }
    }

    private async Task ApplySpecificAsync(GpuAdapterRole role)
    {
        GpuAdapterInfo? adapter = Adapters.SingleOrDefault(item => item.Role == role && item.IsAssignable);
        if (adapter is null)
        {
            Status = "没有身份唯一且可分配的目标适配器。";
            return;
        }

        await ApplyAsync(GpuPreferenceTarget.SpecificAdapter, adapter.SpecificAdapterKey);
    }

    private async Task ApplyAsync(GpuPreferenceTarget target, string? key)
    {
        string[] paths = Rows
            .Where(static row => row.IsSelected && row.HasReadablePath)
            .Select(static row => row.EffectivePreferencePath)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        ChangeResult result = await _changes.ApplyPreferenceAsync(paths, target, key, CancellationToken.None);
        Status = result.Message;
        await RefreshHistoryAsync();
    }

    private Task ApplyForSelectedItemAsync(SinglePreferenceAction action)
    {
        if (SelectedItem is null)
        {
            return Task.CompletedTask;
        }

        return ApplySinglePreferenceAsync(new(SelectedItem, SelectedItem.EffectivePreferencePath, action));
    }

    private bool CanApplyForSelectedItem(SinglePreferenceAction action) =>
        SelectedItem is not null
        && CanApplySinglePreference(new(SelectedItem, SelectedItem.EffectivePreferencePath, action));

    private Task ToggleIgnoreForSelectedItemAsync()
    {
        if (SelectedItem is null)
        {
            return Task.CompletedTask;
        }

        return SetSingleIgnoredAsync(new(SelectedItem, !SelectedItem.IsIgnored));
    }

    private async Task ApplySinglePreferenceAsync(SinglePreferenceRequest? request)
    {
        if (request is null || !CanApplySinglePreference(request))
        {
            Status = "该目标当前不能设置所选 GPU 偏好。";
            return;
        }

        (GpuPreferenceTarget target, string? key) = request.Action switch
        {
            SinglePreferenceAction.SpecificPowerSaving => ResolveSpecificTarget(GpuAdapterRole.IntegratedOrPowerSaving),
            SinglePreferenceAction.SpecificHighPerformance => ResolveSpecificTarget(GpuAdapterRole.DiscreteOrHighPerformance),
            SinglePreferenceAction.GenericPowerSaving => (GpuPreferenceTarget.GenericPowerSaving, null),
            SinglePreferenceAction.GenericHighPerformance => (GpuPreferenceTarget.GenericHighPerformance, null),
            _ => (GpuPreferenceTarget.WindowsDecides, null),
        };
        ChangeResult result = await _changes.ApplyPreferenceAsync(
            [request.ExecutablePath],
            target,
            key,
            CancellationToken.None);
        Status = result.Message;
        await RefreshHistoryAsync();
    }

    private bool CanApplySinglePreference(SinglePreferenceRequest? request)
    {
        if (request is null
            || string.IsNullOrWhiteSpace(request.ExecutablePath)
            || request.ExecutablePath.StartsWith("<pid:", StringComparison.Ordinal))
        {
            return false;
        }

        return request.Action switch
        {
            SinglePreferenceAction.SpecificPowerSaving => HasUniqueSpecificTarget(GpuAdapterRole.IntegratedOrPowerSaving),
            SinglePreferenceAction.SpecificHighPerformance => HasUniqueSpecificTarget(GpuAdapterRole.DiscreteOrHighPerformance),
            _ => true,
        };
    }

    private (GpuPreferenceTarget Target, string? Key) ResolveSpecificTarget(GpuAdapterRole role)
    {
        GpuAdapterInfo adapter = Adapters.Single(item => item.Role == role && item.IsAssignable);
        return (GpuPreferenceTarget.SpecificAdapter, adapter.SpecificAdapterKey);
    }

    private bool HasUniqueSpecificTarget(GpuAdapterRole role) =>
        Adapters.Count(item => item.Role == role && item.IsAssignable) == 1;

    private async Task SetIgnoredAsync(bool ignored)
    {
        foreach (ApplicationRowViewModel row in Rows.Where(static row => row.IsSelected).ToList())
        {
            await _ignored.SetIgnoredAsync(row.ExecutablePath, ignored, CancellationToken.None);
            row.IsSelected = false;
        }

        Status = ignored ? "已加入忽略列表。" : "已取消忽略。";
    }

    private async Task SetSingleIgnoredAsync(SingleIgnoreRequest? request)
    {
        if (request is null)
        {
            return;
        }

        await _ignored.SetIgnoredAsync(request.Row.ExecutablePath, request.Ignored, CancellationToken.None);
        Status = request.Ignored ? "已加入忽略列表。" : "已取消忽略。";
    }

    private async Task UpdateAdapterRoleAsync(AdapterCardViewModel card, AdapterOverrideRole role)
    {
        if (!card.CanCustomize)
        {
            throw new InvalidOperationException("该适配器缺少可持久化身份，不能自定义角色。");
        }

        List<GpuAdapterOverride> overrides = _settings.EffectiveAdapterOverrides.ToList();
        if (role != AdapterOverrideRole.Automatic)
        {
            for (int index = overrides.Count - 1; index >= 0; index--)
            {
                if (overrides[index].Role == role
                    && !GpuAdapterIdentity.Matches(overrides[index].AdapterIdentity, card.Source.AdapterIdentity))
                {
                    overrides[index] = overrides[index] with { Role = AdapterOverrideRole.Automatic };
                }
            }
        }

        UpsertAdapterOverride(overrides, card.Source.AdapterIdentity, current => current with { Role = role });
        await SaveAdapterOverridesAsync(overrides, role == AdapterOverrideRole.Automatic
            ? "已恢复自动角色判断。"
            : $"已将 {card.Name} 手动指定为 {(role == AdapterOverrideRole.DiscreteOrHighPerformance ? "高性能 GPU" : "节能 GPU")}。");
    }

    private async Task ExcludeAdapterAsync(AdapterCardViewModel? card)
    {
        if (card is null)
        {
            return;
        }

        List<GpuAdapterOverride> overrides = _settings.EffectiveAdapterOverrides.ToList();
        UpsertAdapterOverride(overrides, card.Source.AdapterIdentity, current => current with
        {
            Role = AdapterOverrideRole.Automatic,
            ExclusionMode = AdapterExclusionMode.Excluded,
        });
        await SaveAdapterOverridesAsync(overrides, $"已手动排除 {card.Name}。");
    }

    private async Task RestoreAdapterAsync(AdapterCardViewModel? card)
    {
        if (card is null)
        {
            return;
        }

        bool requiresForce = card.Source.AutomaticExclusionReasons != AdapterAutomaticExclusionReason.None;
        if (!card.IsManuallyExcluded && requiresForce)
        {
            MessageBoxResult answer = MessageBox.Show(
                "该适配器被安全规则自动排除。强制恢复后，如果它与物理 GPU 的设备键重复，相关显卡都会暂时无法精确分配。\n\n仍要强制恢复吗？",
                "强制恢复适配器",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);
            if (answer != MessageBoxResult.Yes)
            {
                return;
            }
        }

        List<GpuAdapterOverride> overrides = _settings.EffectiveAdapterOverrides.ToList();
        AdapterExclusionMode mode = requiresForce
            ? AdapterExclusionMode.ForceIncluded
            : AdapterExclusionMode.Automatic;
        UpsertAdapterOverride(overrides, card.Source.AdapterIdentity, current => current with { ExclusionMode = mode });
        await SaveAdapterOverridesAsync(overrides, requiresForce
            ? $"已强制恢复 {card.Name}；设备键安全检查仍然有效。"
            : $"已恢复 {card.Name}。");
    }

    private async Task ResetAdapterInclusionAsync(AdapterCardViewModel? card)
    {
        if (card is null)
        {
            return;
        }

        List<GpuAdapterOverride> overrides = _settings.EffectiveAdapterOverrides.ToList();
        UpsertAdapterOverride(overrides, card.Source.AdapterIdentity, current => current with
        {
            Role = AdapterOverrideRole.Automatic,
            ExclusionMode = AdapterExclusionMode.Automatic,
        });
        await SaveAdapterOverridesAsync(overrides, $"{card.Name} 已恢复自动排除规则。");
    }

    private async Task SaveAdapterOverridesAsync(List<GpuAdapterOverride> overrides, string successMessage)
    {
        overrides.RemoveAll(static item => item.Role == AdapterOverrideRole.Automatic
            && item.ExclusionMode == AdapterExclusionMode.Automatic);
        AppSettings previous = _settings;
        AppSettings updated = _settings with { AdapterOverrides = overrides.ToArray() };
        try
        {
            await _settingsService.SaveAsync(updated, CancellationToken.None);
            _settings = updated;
            _inventory.ApplyAdapterOverrides(updated.EffectiveAdapterOverrides);
            ApplySnapshot(_lastSnapshot);
            Status = successMessage;
        }
        catch (Exception exception)
        {
            _settings = previous;
            _inventory.ApplyAdapterOverrides(previous.EffectiveAdapterOverrides);
            ApplySnapshot(_lastSnapshot);
            Status = $"保存显卡设置失败：{exception.Message}";
            throw;
        }
    }

    private static void UpsertAdapterOverride(
        List<GpuAdapterOverride> overrides,
        string identity,
        Func<GpuAdapterOverride, GpuAdapterOverride> update)
    {
        int index = overrides.FindIndex(item => GpuAdapterIdentity.Matches(item.AdapterIdentity, identity));
        GpuAdapterOverride current = index >= 0
            ? overrides[index]
            : new(identity);
        GpuAdapterOverride updated = update(current) with { AdapterIdentity = identity };
        if (index >= 0)
        {
            overrides[index] = updated;
        }
        else
        {
            overrides.Add(updated);
        }
    }

    private async Task RefreshHistoryAsync()
    {
        IReadOnlyList<HistoryEntry> entries = await _history.QueryAsync(CancellationToken.None);
        void ApplyEntries()
        {
            long? selectedId = SelectedHistory?.Id;
            History.Clear();
            foreach (HistoryEntry entry in entries)
            {
                History.Add(entry);
            }

            SelectedHistory = selectedId is not null
                ? History.FirstOrDefault(entry => entry.Id == selectedId)
                : History.FirstOrDefault();
            OnPropertyChanged(nameof(HasHistory));
            OnPropertyChanged(nameof(HistoryCount));
            OnPropertyChanged(nameof(CanUndoLatest));
            UndoLatestCommand.NotifyCanExecuteChanged();
        }

        if (Application.Current?.Dispatcher is { } dispatcher)
        {
            await dispatcher.InvokeAsync(ApplyEntries);
        }
        else
        {
            ApplyEntries();
        }
    }

    private async Task LoadHistoryItemsAsync(HistoryEntry? entry)
    {
        if (entry is null)
        {
            SelectedHistoryItems.Clear();
            return;
        }

        IsLoadingHistoryItems = true;
        try
        {
            IReadOnlyList<TransactionItemState> items = await _history.GetItemsAsync(entry.Id, CancellationToken.None);
            void ApplyItems()
            {
                if (SelectedHistory?.Id != entry.Id)
                {
                    return;
                }

                SelectedHistoryItems.Clear();
                foreach (TransactionItemState item in items)
                {
                    SelectedHistoryItems.Add(item);
                }
            }

            if (Application.Current?.Dispatcher is { } dispatcher)
            {
                await dispatcher.InvokeAsync(ApplyItems);
            }
            else
            {
                ApplyItems();
            }
        }
        finally
        {
            IsLoadingHistoryItems = false;
        }
    }

    private async Task UndoLatestAsync()
    {
        HistoryEntry? latest = History.FirstOrDefault(static entry => entry.Status == TransactionStatus.Applied);
        if (latest is null)
        {
            Status = "没有可撤销的已应用事务。";
            return;
        }

        ChangeResult result = await _rollback.UndoAsync(latest.Id, ConflictPolicy.Stop, CancellationToken.None);
        Status = result.Message;
        await RefreshHistoryAsync();
    }

    private async Task RollbackToSelectedAsync()
    {
        if (SelectedHistory is null)
        {
            Status = "请先选择一个历史节点。";
            return;
        }

        ChangeResult result = await _rollback.RollbackToAsync(SelectedHistory.Id, ConflictPolicy.Stop, CancellationToken.None);
        Status = result.Message;
        await RefreshHistoryAsync();
    }

    private async Task RestoreBaselineAsync()
    {
        ChangeResult result = await _rollback.RestoreBaselineAsync(ConflictPolicy.Stop, CancellationToken.None);
        Status = result.Message;
        await RefreshHistoryAsync();
    }

    private async Task ExportDiagnosticsAsync()
    {
        string path = await _diagnostics.ExportAsync(CancellationToken.None);
        Status = $"诊断包已导出：{path}";
    }

    private void RefreshViews()
    {
        PendingRows.Refresh();
        AssignedRows.Refresh();
        AllRows.Refresh();
        IgnoredRows.Refresh();
        ExceptionalRows.Refresh();
        LeakRows.Refresh();
        UpdateCategoryCounts();
    }

    private bool HasSelection() => Rows.Any(static row => row.IsSelected);

    private bool CanApplyGeneric() => Rows.Any(static row =>
        row.IsSelected && row.HasReadablePath);

    private bool CanApplySpecific(GpuAdapterRole role) => CanApplyGeneric()
        && Adapters.Count(item => item.Role == role && item.IsAssignable) == 1;

    private void UpdateSelectionState()
    {
        SelectedCount = Rows.Count(static row => row.IsSelected);
        HasWritableSelection = Rows.Any(static row => row.IsSelected && row.HasReadablePath);
    }

    private void NotifyCommandStates()
    {
        ApplyIntegratedCommand.NotifyCanExecuteChanged();
        ApplyDiscreteCommand.NotifyCanExecuteChanged();
        ApplyPowerSavingCommand.NotifyCanExecuteChanged();
        ApplyHighPerformanceCommand.NotifyCanExecuteChanged();
        ClearPreferenceCommand.NotifyCanExecuteChanged();
        IgnoreCommand.NotifyCanExecuteChanged();
        UnignoreCommand.NotifyCanExecuteChanged();
        QuickApplyIntegratedCommand.NotifyCanExecuteChanged();
        QuickApplyDiscreteCommand.NotifyCanExecuteChanged();
        QuickApplyPowerSavingCommand.NotifyCanExecuteChanged();
        QuickApplyHighPerformanceCommand.NotifyCanExecuteChanged();
        QuickClearPreferenceCommand.NotifyCanExecuteChanged();
        QuickToggleIgnoreCommand.NotifyCanExecuteChanged();
        ClearSelectionCommand.NotifyCanExecuteChanged();
        OpenContainingFolderCommand.NotifyCanExecuteChanged();
        ExcludeAdapterCommand.NotifyCanExecuteChanged();
        RestoreAdapterCommand.NotifyCanExecuteChanged();
        ResetAdapterInclusionCommand.NotifyCanExecuteChanged();
        ApplySinglePreferenceCommand.NotifyCanExecuteChanged();
    }
}
