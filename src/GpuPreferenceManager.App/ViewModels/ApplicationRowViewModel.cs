using System.Globalization;
using System.Windows;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using GpuPreferenceManager.App.Services;
using GpuPreferenceManager.Core.Adapters;
using GpuPreferenceManager.Core.Applications;
using GpuPreferenceManager.Core.Metrics;
using GpuPreferenceManager.Core.Registry;

namespace GpuPreferenceManager.App.ViewModels;

public enum PreferenceBadgeTone
{
    Default,
    Discrete,
    Integrated,
    Specific,
    Multiple,
    Warning,
}

public sealed partial class ApplicationRowViewModel : ObservableObject
{
    private const long DisplayUsageThresholdBytes = 100 * 1024;
    private IReadOnlyList<GpuAdapterInfo> _currentAdapters = [];
    private bool _iconRequested;

    [ObservableProperty]
    private bool _isSelected;

    [ObservableProperty]
    private bool _isDetailSelected;

    [ObservableProperty]
    private bool _areProcessesExpanded;

    [ObservableProperty]
    private ImageSource? _appIcon;

    [ObservableProperty]
    private string _displayName = string.Empty;

    [ObservableProperty]
    private int _processCount;

    [ObservableProperty]
    private long _dedicatedBytes;

    [ObservableProperty]
    private long _otherDedicatedBytes;

    [ObservableProperty]
    private long _sharedBytes;

    [ObservableProperty]
    private long _peakBytes;

    [ObservableProperty]
    private string _engine = string.Empty;

    [ObservableProperty]
    private string _preference = string.Empty;

    [ObservableProperty]
    private string _preferenceSummary = string.Empty;

    [ObservableProperty]
    private string _preferenceShortSummary = string.Empty;

    [ObservableProperty]
    private PreferenceBadgeTone _preferenceBadgeTone = PreferenceBadgeTone.Default;

    [ObservableProperty]
    private string _actualGpu = "尚未检测到 GPU 活动";

    [ObservableProperty]
    private string _actualGpuTable = "无 GPU 活动";

    [ObservableProperty]
    private string _primaryGpuName = "无 GPU 活动";

    [ObservableProperty]
    private string _secondaryGpuText = string.Empty;

    [ObservableProperty]
    private bool _hasSecondaryGpu;

    [ObservableProperty]
    private bool _hasGpuActivity;

    [ObservableProperty]
    private bool _usesDiscreteGpu;

    [ObservableProperty]
    private string _adapterUsageDetails = string.Empty;

    [ObservableProperty]
    private IReadOnlyList<AdapterUsageDetailViewModel> _adapterUsages = [];

    [ObservableProperty]
    private string _processDetails = string.Empty;

    [ObservableProperty]
    private string _rowStatus = string.Empty;

    [ObservableProperty]
    private string _rawRule = string.Empty;

    [ObservableProperty]
    private IReadOnlyList<ProcessRowViewModel> _processes = [];

    [ObservableProperty]
    private IReadOnlyList<PreferenceTargetViewModel> _preferenceTargets = [];

    [ObservableProperty]
    private PreferenceTargetViewModel? _selectedPreferenceTarget;

    [ObservableProperty]
    private ApplicationCategory _category;

    [ObservableProperty]
    private DateTimeOffset _lastSeenUtc;

    [ObservableProperty]
    private bool _isForegroundApplication;

    [ObservableProperty]
    private VramTrendStatus _trendStatus = VramTrendStatus.WarmingUp;

    [ObservableProperty]
    private string _trendStatusLabel = "观察中";

    [ObservableProperty]
    private string _trendSummary = "正在积累显存样本，满 60 秒后开始趋势判断。";

    [ObservableProperty]
    private string _trendDeltaDisplay = "—";

    [ObservableProperty]
    private string _trendRateDisplay = "—";

    [ObservableProperty]
    private string _trendBaselineDisplay = "—";

    [ObservableProperty]
    private string _trendCurrentDisplay = "—";

    [ObservableProperty]
    private string _trendMinDisplay = "—";

    [ObservableProperty]
    private string _trendMaxDisplay = "—";

    [ObservableProperty]
    private string _trendFloorShiftDisplay = "—";

    [ObservableProperty]
    private string _trendDurationDisplay = "0 秒";

    [ObservableProperty]
    private string _trendRSquaredDisplay = "—";

    [ObservableProperty]
    private string _trendSharedSummary = "共享 0.0 MiB";

    [ObservableProperty]
    private string _trendMetricTag = "专用显存";

    [ObservableProperty]
    private long _trendBaselineDedicatedBytes;

    [ObservableProperty]
    private long _trendDeltaBytes;

    [ObservableProperty]
    private double _trendRiskScore;

    [ObservableProperty]
    private bool _isSuspectedLeak;

    [ObservableProperty]
    private bool _isTrendRising;

    [ObservableProperty]
    private bool _isTrendRecovered;

    [ObservableProperty]
    private bool _hasTrendAlert;

    [ObservableProperty]
    private bool _isTrendSharedDriven;

    [ObservableProperty]
    private IReadOnlyList<VramSamplePoint> _trendSamples = [];

    public VramTrendAnalysis? LatestTrend { get; private set; }

    public required string ExecutablePath { get; init; }

    public int MissingSamples { get; set; }

    public string EffectivePreferencePath => SelectedPreferenceTarget?.ExecutablePath ?? ExecutablePath;

    public bool HasReadablePath => !EffectivePreferencePath.StartsWith("<pid:", StringComparison.Ordinal);

    public bool HasMultiplePreferenceTargets => PreferenceTargets.Count > 1;

    public bool HasMultipleProcesses => ProcessCount > 1;

    public string GroupDisplayName => HasMultipleProcesses ? $"{DisplayName} ({ProcessCount})" : DisplayName;

    public string ProcessCountBadge => $"{ProcessCount} 进程";

    public string FallbackInitial => string.IsNullOrWhiteSpace(DisplayName)
        ? "?"
        : char.ToUpperInvariant(DisplayName.Trim()[0]).ToString();

    public string ProcessSection => IsForegroundApplication ? "前台应用" : "后台进程";

    public string DedicatedDisplay => FormatBytes(DedicatedBytes);

    public string OtherDedicatedDisplay => FormatBytes(OtherDedicatedBytes);

    public string SharedDisplay => FormatBytes(SharedBytes);

    public string PeakDisplay => FormatBytes(PeakBytes);

    public long TotalDedicatedBytes => DedicatedBytes + OtherDedicatedBytes;

    public string MemorySummary => BuildMemorySummary(DedicatedBytes, OtherDedicatedBytes);

    public string PrimaryMemoryValue => DedicatedBytes >= DisplayUsageThresholdBytes
        ? FormatBytes(DedicatedBytes)
        : OtherDedicatedBytes >= DisplayUsageThresholdBytes
            ? FormatBytes(OtherDedicatedBytes)
            : "—";

    public string PrimaryMemoryLabel => DedicatedBytes >= DisplayUsageThresholdBytes
        ? "独显"
        : OtherDedicatedBytes >= DisplayUsageThresholdBytes
            ? "核显/其他"
            : string.Empty;

    public bool HasPrimaryMemoryLabel => !string.IsNullOrEmpty(PrimaryMemoryLabel);

    public string SecondaryMemoryText => DedicatedBytes >= DisplayUsageThresholdBytes && OtherDedicatedBytes >= DisplayUsageThresholdBytes
        ? $"其他 {FormatBytes(OtherDedicatedBytes)}"
        : string.Empty;

    public bool HasSecondaryMemory => !string.IsNullOrEmpty(SecondaryMemoryText);

    public bool IsIgnored => Category == ApplicationCategory.Ignored;

    public string IgnoreActionText => IsIgnored ? "取消忽略" : "忽略";

    public string CategoryLabel => Category switch
    {
        ApplicationCategory.Pending => "待处理",
        ApplicationCategory.Assigned => "已指定",
        ApplicationCategory.Ignored => "已忽略",
        ApplicationCategory.Exceptional => "需留意",
        _ => "运行中",
    };

    public string RelatedProcessesHeader => $"相关进程（{ProcessCount}）";

    public void EnsureIconLoaded(AppIconService? iconService)
    {
        if (_iconRequested || iconService is null || !HasReadablePath)
        {
            return;
        }

        _iconRequested = true;
        string path = ExecutablePath;
        if (iconService.TryGetCached(path, out ImageSource? cached))
        {
            AppIcon = cached;
            return;
        }

        _ = LoadIconAsync(iconService, path);
    }

    private async Task LoadIconAsync(AppIconService iconService, string path)
    {
        ImageSource? icon = await iconService.GetIconAsync(path).ConfigureAwait(false);
        if (icon is null)
        {
            return;
        }

        if (Application.Current?.Dispatcher is { } dispatcher)
        {
            await dispatcher.InvokeAsync(() => AppIcon = icon);
        }
        else
        {
            AppIcon = icon;
        }
    }

    public void Update(ExecutableGpuUsage source, IReadOnlyList<GpuAdapterInfo> adapters)
    {
        _currentAdapters = adapters;
        string? selectedTargetPath = SelectedPreferenceTarget?.ExecutablePath;
        Dictionary<GpuAdapterId, GpuAdapterInfo> adapterById = adapters.ToDictionary(static adapter => adapter.Id);
        GpuAdapterId? highPerformanceAdapter = adapters.FirstOrDefault(
            static adapter => adapter.Role == GpuAdapterRole.DiscreteOrHighPerformance)?.Id;
        DisplayName = source.DisplayName;
        ProcessCount = source.Processes.Count;
        Processes = BuildProcessRows(source, adapters, adapterById);
        List<PreferenceTargetViewModel> nextPreferenceTargets = BuildPreferenceTargets(source);
        if (!PreferenceTargetsEquivalent(PreferenceTargets, nextPreferenceTargets))
        {
            PreferenceTargets = nextPreferenceTargets;
        }

        SelectedPreferenceTarget = PreferenceTargets.FirstOrDefault(target =>
                string.Equals(target.ExecutablePath, selectedTargetPath, StringComparison.OrdinalIgnoreCase))
            ?? PreferenceTargets.FirstOrDefault(target =>
                string.Equals(target.ExecutablePath, source.ExecutablePath, StringComparison.OrdinalIgnoreCase))
            ?? (PreferenceTargets.Count > 0 ? PreferenceTargets[0] : null);
        RefreshSelectedPreferenceDisplay();

        string[] preferenceDescriptions = PreferenceTargets
            .Select(target => FormatPreference(target.Rule, adapters))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        PreferenceSummary = preferenceDescriptions.Length switch
        {
            0 => "Windows 决定",
            1 => preferenceDescriptions[0],
            _ => $"多个 EXE：{preferenceDescriptions.Length} 种规则",
        };
        string[] shortPreferenceDescriptions = PreferenceTargets
            .Select(target => FormatShortPreference(target.Rule, adapters))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        PreferenceShortSummary = shortPreferenceDescriptions.Length switch
        {
            0 => "Windows 决定",
            1 => shortPreferenceDescriptions[0],
            _ => $"多个 EXE：{shortPreferenceDescriptions.Length} 种规则",
        };
        PreferenceBadgeTone = ResolvePreferenceTone(PreferenceTargets, source.Category, adapters);

        DedicatedBytes = highPerformanceAdapter is not null
            && source.AdapterUsages.TryGetValue(highPerformanceAdapter.Value, out AggregatedAdapterUsage? highUsage)
            && IsMeaningfulUsage(highUsage)
                ? highUsage.DedicatedBytes
                : 0;
        OtherDedicatedBytes = source.AdapterUsages
            .Where(pair => (highPerformanceAdapter is null || pair.Key != highPerformanceAdapter.Value)
                && IsDisplayableAdapter(pair.Key, adapterById)
                && IsMeaningfulUsage(pair.Value))
            .Sum(static pair => pair.Value.DedicatedBytes);
        SharedBytes = source.AdapterUsages.Values.Sum(static usage => usage.SharedBytes);
        PeakBytes = source.PeakDedicatedBytes30Seconds;
        Engine = source.AdapterUsages.Values.SelectMany(static usage => usage.EngineUtilization)
            .OrderByDescending(static engine => engine.Value)
            .Select(static engine => $"{engine.Key} {engine.Value:F1}%")
            .FirstOrDefault() ?? "无活动引擎";
        Category = source.Category;
        LastSeenUtc = source.LastSeenUtc;
        IsForegroundApplication = source.IsForegroundApplication;
        ProcessDetails = $"{source.Processes.Count} 个相关进程（按进程树归组）\nPID：{string.Join("、", source.Processes.Select(static process => process.ProcessId))}";
        RowStatus = FormatStatus(source);

        List<(string Name, GpuAdapterRole Role, AggregatedAdapterUsage Usage)> active = source.AdapterUsages
            .Where(pair => IsDisplayableAdapter(pair.Key, adapterById)
                && IsMeaningfulUsage(pair.Value))
            .OrderByDescending(static pair => pair.Value.DedicatedBytes + pair.Value.SharedBytes)
            .Select(pair =>
            {
                bool found = adapterById.TryGetValue(pair.Key, out GpuAdapterInfo? adapter);
                return (
                    found ? adapter!.Name : $"未知适配器 LUID {pair.Key.LuidHighPart:X8}:{pair.Key.LuidLowPart:X8}",
                    found ? adapter!.Role : GpuAdapterRole.Unknown,
                    pair.Value);
            })
            .ToList();

        HasGpuActivity = active.Count > 0;
        UsesDiscreteGpu = DedicatedBytes >= DisplayUsageThresholdBytes
            || active.Any(static item => item.Role == GpuAdapterRole.DiscreteOrHighPerformance);

        ActualGpu = active.Count switch
        {
            0 => "尚未检测到 GPU 活动",
            1 => active[0].Name,
            _ => $"同时使用 {active.Count} 张：{string.Join(" / ", active.Select(static item => item.Name))}",
        };
        ActualGpuTable = active.Count == 0
            ? "无 GPU 活动"
            : string.Join("\n", active.Select(static item => item.Name));
        PrimaryGpuName = active.Count == 0 ? "无 GPU 活动" : active[0].Name;
        SecondaryGpuText = active.Count <= 1
            ? string.Empty
            : active.Count == 2
                ? $"+ {active[1].Name}"
                : $"+ 另 {active.Count - 1} 张 GPU";
        HasSecondaryGpu = active.Count > 1;

        AdapterUsageDetails = active.Count == 0
            ? "当前样本没有可显示的适配器占用。"
            : string.Join(
                "\n\n",
                active.Select(static item =>
                    $"{item.Name}\n专用 {FormatBytes(item.Usage.DedicatedBytes)}  ·  共享 {FormatBytes(item.Usage.SharedBytes)}  ·  {FormatEngine(item.Usage)}"));
        AdapterUsages = active.Select(static item => new AdapterUsageDetailViewModel(
            item.Name,
            $"专用 {FormatBytes(item.Usage.DedicatedBytes)}",
            $"共享 {FormatBytes(item.Usage.SharedBytes)}",
            FormatEngine(item.Usage),
            item.Role == GpuAdapterRole.DiscreteOrHighPerformance,
            item.Role == GpuAdapterRole.DiscreteOrHighPerformance
                ? "高性能独显"
                : item.Role == GpuAdapterRole.IntegratedOrPowerSaving
                    ? "节能核显"
                    : "显卡")).ToList();
        MissingSamples = 0;

        OnPropertyChanged(nameof(HasReadablePath));
        OnPropertyChanged(nameof(HasMultipleProcesses));
        OnPropertyChanged(nameof(GroupDisplayName));
        OnPropertyChanged(nameof(ProcessCountBadge));
        OnPropertyChanged(nameof(FallbackInitial));
        OnPropertyChanged(nameof(DedicatedDisplay));
        OnPropertyChanged(nameof(OtherDedicatedDisplay));
        OnPropertyChanged(nameof(SharedDisplay));
        OnPropertyChanged(nameof(PeakDisplay));
        OnPropertyChanged(nameof(TotalDedicatedBytes));
        OnPropertyChanged(nameof(MemorySummary));
        OnPropertyChanged(nameof(PrimaryMemoryValue));
        OnPropertyChanged(nameof(PrimaryMemoryLabel));
        OnPropertyChanged(nameof(HasPrimaryMemoryLabel));
        OnPropertyChanged(nameof(SecondaryMemoryText));
        OnPropertyChanged(nameof(HasSecondaryMemory));
        OnPropertyChanged(nameof(IsIgnored));
        OnPropertyChanged(nameof(IgnoreActionText));
        OnPropertyChanged(nameof(CategoryLabel));
        OnPropertyChanged(nameof(HasMultiplePreferenceTargets));
        OnPropertyChanged(nameof(RelatedProcessesHeader));
    }

    partial void OnSelectedPreferenceTargetChanged(PreferenceTargetViewModel? value)
    {
        RefreshSelectedPreferenceDisplay();
        OnPropertyChanged(nameof(EffectivePreferencePath));
        OnPropertyChanged(nameof(HasReadablePath));
    }

    private void RefreshSelectedPreferenceDisplay()
    {
        GpuPreferenceRule rule = SelectedPreferenceTarget?.Rule ?? RegistryRuleParser.Parse(null);
        Preference = FormatPreference(rule, _currentAdapters);
        RawRule = string.IsNullOrEmpty(rule.RawValue) ? "（无注册表规则）" : rule.RawValue;
    }

    partial void OnIsForegroundApplicationChanged(bool value) => OnPropertyChanged(nameof(ProcessSection));

    public bool MatchesSearch(string searchText) => DisplayName.Contains(searchText, StringComparison.OrdinalIgnoreCase)
        || ExecutablePath.Contains(searchText, StringComparison.OrdinalIgnoreCase)
        || ActualGpu.Contains(searchText, StringComparison.OrdinalIgnoreCase)
        || PreferenceSummary.Contains(searchText, StringComparison.OrdinalIgnoreCase)
        || Processes.Any(process => process.DisplayName.Contains(searchText, StringComparison.OrdinalIgnoreCase)
            || process.ProcessName.Contains(searchText, StringComparison.OrdinalIgnoreCase)
            || process.ExecutablePath.Contains(searchText, StringComparison.OrdinalIgnoreCase)
            || process.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture).Contains(searchText, StringComparison.OrdinalIgnoreCase));

    public void ApplyTrend(VramTrendAnalysis analysis)
    {
        ArgumentNullException.ThrowIfNull(analysis);
        LatestTrend = analysis;
        TrendStatus = analysis.Status;
        TrendStatusLabel = analysis.StatusLabel;
        TrendSummary = analysis.Summary;
        TrendBaselineDedicatedBytes = analysis.BaselineDedicatedBytes;
        TrendSamples = analysis.Samples;
        IsSuspectedLeak = analysis.Status == VramTrendStatus.SuspectedLeak;
        IsTrendRising = analysis.Status == VramTrendStatus.Rising;
        IsTrendRecovered = analysis.Status == VramTrendStatus.Recovered;
        HasTrendAlert = IsSuspectedLeak || IsTrendRising;
        IsTrendSharedDriven = analysis.IsSharedDriven;
        TrendMetricTag = analysis.IsSharedDriven ? "共享显存驱动" : "专用显存";
        TrendRiskScore = analysis.RiskScore;

        long displayDelta = analysis.IsSharedDriven ? analysis.DeltaSharedBytes : analysis.DeltaDedicatedBytes;
        double displaySlope = analysis.IsSharedDriven ? analysis.SharedSlopeMiBPerMinute : analysis.DedicatedSlopeMiBPerMinute;
        double displayRSquared = analysis.IsSharedDriven ? analysis.SharedRSquared : analysis.DedicatedRSquared;
        TrendDeltaBytes = displayDelta;

        TrendDeltaDisplay = analysis.SampleCount >= 2
            ? VramTrendTracker.FormatSignedBytes(displayDelta)
            : "—";
        TrendRateDisplay = analysis.ObservedDuration >= TimeSpan.FromSeconds(15) && analysis.SampleCount >= 3
            ? string.Create(CultureInfo.InvariantCulture, $"{(displaySlope >= 0 ? "+" : string.Empty)}{displaySlope:F1} MiB/分")
            : "—";
        TrendBaselineDisplay = analysis.SampleCount > 0
            ? VramTrendTracker.FormatBytes(analysis.BaselineDedicatedBytes)
            : "—";
        TrendCurrentDisplay = analysis.SampleCount > 0
            ? VramTrendTracker.FormatBytes(analysis.CurrentDedicatedBytes)
            : "—";
        TrendMinDisplay = analysis.SampleCount > 0
            ? VramTrendTracker.FormatBytes(analysis.MinDedicatedBytes)
            : "—";
        TrendMaxDisplay = analysis.SampleCount > 0
            ? VramTrendTracker.FormatBytes(analysis.MaxDedicatedBytes)
            : "—";
        TrendFloorShiftDisplay = analysis.SampleCount >= 4
            ? string.Create(
                CultureInfo.InvariantCulture,
                $"{VramTrendTracker.FormatBytes(analysis.FirstHalfMinDedicatedBytes)} → {VramTrendTracker.FormatBytes(analysis.SecondHalfMinDedicatedBytes)}")
            : "—";
        TrendDurationDisplay = VramTrendTracker.FormatDuration(analysis.ObservedDuration);
        TrendRSquaredDisplay = analysis.SampleCount >= 4
            ? string.Create(CultureInfo.InvariantCulture, $"{displayRSquared:F2}")
            : "—";
        TrendSharedSummary = analysis.SampleCount > 0
            ? string.Create(
                CultureInfo.InvariantCulture,
                $"共享 {VramTrendTracker.FormatBytes(analysis.CurrentSharedBytes)}（{VramTrendTracker.FormatSignedBytes(analysis.DeltaSharedBytes)}）")
            : "共享 —";
    }

    private static PreferenceBadgeTone ResolvePreferenceTone(
        IReadOnlyList<PreferenceTargetViewModel> targets,
        ApplicationCategory category,
        IReadOnlyList<GpuAdapterInfo> adapters)
    {
        if (category == ApplicationCategory.Exceptional)
        {
            return PreferenceBadgeTone.Warning;
        }

        if (targets.Count == 0)
        {
            return PreferenceBadgeTone.Default;
        }

        PreferenceBadgeTone[] tones = targets
            .Select(target => ResolveSingleRuleTone(target.Rule, adapters))
            .Distinct()
            .ToArray();
        if (tones.Length > 1)
        {
            return PreferenceBadgeTone.Multiple;
        }

        return tones[0];
    }

    private static PreferenceBadgeTone ResolveSingleRuleTone(GpuPreferenceRule rule, IReadOnlyList<GpuAdapterInfo> adapters) => rule.Kind switch
    {
        GpuPreferenceKind.GenericHighPerformance => PreferenceBadgeTone.Discrete,
        GpuPreferenceKind.GenericPowerSaving => PreferenceBadgeTone.Integrated,
        GpuPreferenceKind.SpecificAdapter => ResolveSpecificAdapterTone(rule.SpecificAdapterKey, adapters),
        GpuPreferenceKind.NoRule or GpuPreferenceKind.WindowsDecides => PreferenceBadgeTone.Default,
        _ => PreferenceBadgeTone.Warning,
    };

    private static PreferenceBadgeTone ResolveSpecificAdapterTone(string? specificAdapterKey, IReadOnlyList<GpuAdapterInfo> adapters)
    {
        GpuAdapterInfo? matched = GpuAdapterMappingService.ResolveBySpecificAdapterKey(adapters, specificAdapterKey, out bool isAmbiguous);
        if (isAmbiguous)
        {
            return PreferenceBadgeTone.Warning;
        }

        return matched?.Role switch
        {
            GpuAdapterRole.DiscreteOrHighPerformance => PreferenceBadgeTone.Discrete,
            GpuAdapterRole.IntegratedOrPowerSaving => PreferenceBadgeTone.Integrated,
            _ => PreferenceBadgeTone.Specific,
        };
    }

    private static List<ProcessRowViewModel> BuildProcessRows(
        ExecutableGpuUsage source,
        IReadOnlyList<GpuAdapterInfo> adapters,
        Dictionary<GpuAdapterId, GpuAdapterInfo> adapterById)
    {
        if (source.ProcessUsages is null)
        {
            return source.Processes
                .OrderBy(static process => process.ProcessId)
                .Select(process => new ProcessRowViewModel(
                    source.DisplayName,
                    System.IO.Path.GetFileName(source.ExecutablePath),
                    process.ProcessId,
                    FormatCreationTime(process.CreationTimeFileTime),
                    "无可用的逐进程 GPU 数据",
                    "—",
                    source.ExecutablePath))
                .ToList();
        }

        GpuAdapterId? highPerformanceAdapter = adapters.FirstOrDefault(
            static adapter => adapter.Role == GpuAdapterRole.DiscreteOrHighPerformance)?.Id;
        return source.ProcessUsages.Select(process =>
        {
            List<(string Name, AggregatedAdapterUsage Usage)> active = process.AdapterUsages
                .Where(pair => IsDisplayableAdapter(pair.Key, adapterById) && IsMeaningfulUsage(pair.Value))
                .Select(pair => (
                    adapterById.TryGetValue(pair.Key, out GpuAdapterInfo? adapter) ? adapter.Name : "未知适配器",
                    pair.Value))
                .ToList();
            long discrete = highPerformanceAdapter is not null
                && process.AdapterUsages.TryGetValue(highPerformanceAdapter.Value, out AggregatedAdapterUsage? usage)
                && IsMeaningfulUsage(usage)
                    ? usage.DedicatedBytes
                    : 0;
            long other = process.AdapterUsages
                .Where(pair => (highPerformanceAdapter is null || pair.Key != highPerformanceAdapter.Value)
                    && IsDisplayableAdapter(pair.Key, adapterById)
                    && IsMeaningfulUsage(pair.Value))
                .Sum(static pair => pair.Value.DedicatedBytes);
            return new ProcessRowViewModel(
                process.DisplayName,
                process.ProcessName,
                process.Process.ProcessId,
                FormatCreationTime(process.Process.CreationTimeFileTime),
                active.Count == 0 ? "无 GPU 活动" : string.Join(" / ", active.Select(static item => item.Name)),
                BuildMemorySummary(discrete, other),
                process.ExecutablePath ?? source.ExecutablePath);
        }).ToList();
    }

    private static List<PreferenceTargetViewModel> BuildPreferenceTargets(ExecutableGpuUsage source)
    {
        List<PreferenceTargetViewModel> targets =
        [
            new(
                source.ExecutablePath,
                System.IO.Path.GetFileName(source.ExecutablePath),
                source.DisplayName,
                source.Rule),
        ];
        if (source.ProcessUsages is not null)
        {
            targets.AddRange(source.ProcessUsages
                .Where(static process => !string.IsNullOrWhiteSpace(process.ExecutablePath))
                .Select(process => new PreferenceTargetViewModel(
                    process.ExecutablePath!,
                    process.ProcessName,
                    process.DisplayName,
                    process.Rule ?? RegistryRuleParser.Parse(null))));
        }

        return targets
            .Where(static target => !target.ExecutablePath.StartsWith("<pid:", StringComparison.Ordinal))
            .DistinctBy(static target => target.ExecutablePath, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static bool PreferenceTargetsEquivalent(
        IReadOnlyList<PreferenceTargetViewModel> current,
        List<PreferenceTargetViewModel> next) =>
        current.Count == next.Count
        && current.Zip(next).All(static pair =>
            string.Equals(pair.First.ExecutablePath, pair.Second.ExecutablePath, StringComparison.OrdinalIgnoreCase)
            && string.Equals(pair.First.DisplayName, pair.Second.DisplayName, StringComparison.Ordinal)
            && string.Equals(pair.First.ProcessName, pair.Second.ProcessName, StringComparison.Ordinal)
            && string.Equals(pair.First.Rule.RawValue, pair.Second.Rule.RawValue, StringComparison.Ordinal));

    private static string FormatPreference(GpuPreferenceRule rule, IReadOnlyList<GpuAdapterInfo> adapters) => rule.Kind switch
    {
        GpuPreferenceKind.NoRule or GpuPreferenceKind.WindowsDecides => "Windows 决定",
        GpuPreferenceKind.GenericPowerSaving => "通用节能",
        GpuPreferenceKind.GenericHighPerformance => "通用高性能",
        GpuPreferenceKind.SpecificAdapter => FormatSpecificAdapterPreference(rule.SpecificAdapterKey, adapters),
        _ => "未知或部分可识别规则",
    };

    private static string FormatSpecificAdapterPreference(string? specificAdapterKey, IReadOnlyList<GpuAdapterInfo> adapters)
    {
        GpuAdapterInfo? matched = GpuAdapterMappingService.ResolveBySpecificAdapterKey(adapters, specificAdapterKey, out bool isAmbiguous);
        if (matched is not null)
        {
            return $"指定：{matched.Name}";
        }

        return isAmbiguous
            ? $"指定适配器（键重复）：{specificAdapterKey}"
            : $"指定适配器：{specificAdapterKey}";
    }

    private static string FormatShortPreference(GpuPreferenceRule rule, IReadOnlyList<GpuAdapterInfo> adapters) => rule.Kind switch
    {
        GpuPreferenceKind.NoRule or GpuPreferenceKind.WindowsDecides => "Windows 决定",
        GpuPreferenceKind.GenericPowerSaving => "通用节能",
        GpuPreferenceKind.GenericHighPerformance => "通用高性能",
        GpuPreferenceKind.SpecificAdapter => FormatShortSpecificAdapterPreference(rule.SpecificAdapterKey, adapters),
        _ => "需留意规则",
    };

    private static string FormatShortSpecificAdapterPreference(string? specificAdapterKey, IReadOnlyList<GpuAdapterInfo> adapters)
    {
        GpuAdapterInfo? matched = GpuAdapterMappingService.ResolveBySpecificAdapterKey(adapters, specificAdapterKey, out bool isAmbiguous);
        if (matched is null)
        {
            return isAmbiguous ? "指定 · 键重复" : "指定适配器";
        }

        string compact = CompactAdapterName(matched.Name);
        return matched.Role switch
        {
            GpuAdapterRole.DiscreteOrHighPerformance => $"独显 · {compact}",
            GpuAdapterRole.IntegratedOrPowerSaving => $"核显 · {compact}",
            _ => $"指定 · {compact}",
        };
    }

    private static string CompactAdapterName(string name)
    {
        string result = name
            .Replace("NVIDIA GeForce ", string.Empty, StringComparison.OrdinalIgnoreCase)
            .Replace("AMD Radeon(TM) ", string.Empty, StringComparison.OrdinalIgnoreCase)
            .Replace("AMD Radeon ", string.Empty, StringComparison.OrdinalIgnoreCase)
            .Replace("Intel(R) ", string.Empty, StringComparison.OrdinalIgnoreCase)
            .Trim();
        return string.IsNullOrWhiteSpace(result) ? name : result;
    }

    private static string FormatStatus(ExecutableGpuUsage source)
    {
        if (!source.IsPathAccessible)
        {
            return "系统或受保护进程：无法读取完整 EXE 路径，因此不能写入应用偏好。";
        }

        return source.Category switch
        {
            ApplicationCategory.Ignored => "已在本工具中忽略；Windows 注册表未因此改变。",
            ApplicationCategory.Assigned => "已存在明确 GPU 偏好；修改后需重启目标程序。",
            ApplicationCategory.Exceptional => "规则包含未知字段或无法安全解释，请先查看详情。",
            _ => "尚未设置明确 GPU 偏好。",
        };
    }

    private static string FormatEngine(AggregatedAdapterUsage usage) => usage.EngineUtilization
        .OrderByDescending(static engine => engine.Value)
        .Select(static engine => $"{engine.Key} {engine.Value:F1}%")
        .FirstOrDefault() ?? "无引擎活动";

    private static string FormatCreationTime(long fileTime)
    {
        try
        {
            return DateTime.FromFileTimeUtc(fileTime).ToLocalTime().ToString("HH:mm:ss", System.Globalization.CultureInfo.CurrentCulture);
        }
        catch (ArgumentOutOfRangeException)
        {
            return "未知时间";
        }
    }

    private static bool IsDisplayableAdapter(
        GpuAdapterId id,
        Dictionary<GpuAdapterId, GpuAdapterInfo> adapterById) =>
        !adapterById.TryGetValue(id, out GpuAdapterInfo? adapter)
        || adapter.Role != GpuAdapterRole.Excluded;

    private static bool IsMeaningfulUsage(AggregatedAdapterUsage usage) =>
        usage.DedicatedBytes >= DisplayUsageThresholdBytes
        || usage.EngineUtilization.Values.Any(static value => value > 0.01);

    private static string BuildMemorySummary(long discrete, long other)
    {
        List<string> lines = [];
        if (discrete >= DisplayUsageThresholdBytes)
        {
            lines.Add($"独显 {FormatBytes(discrete)}");
        }

        if (other >= DisplayUsageThresholdBytes)
        {
            lines.Add($"其他 {FormatBytes(other)}");
        }

        return lines.Count == 0 ? "—" : string.Join("\n", lines);
    }

    private static string FormatBytes(long bytes) => bytes >= 1024L * 1024 * 1024
        ? $"{bytes / (1024d * 1024 * 1024):F2} GiB"
        : $"{bytes / (1024d * 1024):F1} MiB";
}

public sealed record ProcessRowViewModel(
    string DisplayName,
    string ProcessName,
    int ProcessId,
    string StartedAt,
    string ActualGpu,
    string Memory,
    string ExecutablePath)
{
    public string Identity => $"{ProcessName}  ·  PID {ProcessId}  ·  启动于 {StartedAt}";
}

public sealed record AdapterUsageDetailViewModel(
    string Name,
    string DedicatedMemory,
    string SharedMemory,
    string Engine,
    bool IsHighPerformance = false,
    string RoleLabel = "显卡");

public sealed record PreferenceTargetViewModel(
    string ExecutablePath,
    string ProcessName,
    string DisplayName,
    GpuPreferenceRule Rule)
{
    public string Label => string.Equals(ProcessName, DisplayName, StringComparison.OrdinalIgnoreCase)
        ? ProcessName
        : $"{DisplayName}（{ProcessName}）";
}
