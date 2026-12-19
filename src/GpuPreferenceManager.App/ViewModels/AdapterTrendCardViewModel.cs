using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using GpuPreferenceManager.Core.Adapters;
using GpuPreferenceManager.Core.Metrics;

namespace GpuPreferenceManager.App.ViewModels;

/// <summary>
/// 显卡与系统级总显存趋势卡片视图模型。
/// </summary>
public sealed partial class AdapterTrendCardViewModel : ObservableObject
{
    public AdapterTrendCardViewModel(GpuAdapterInfo adapter)
    {
        AdapterKey = $"{adapter.Id.LuidHighPart:X8}:{adapter.Id.LuidLowPart:X8}";
        Name = adapter.Name;
        RoleLabel = adapter.Role switch
        {
            GpuAdapterRole.DiscreteOrHighPerformance => "高性能独显",
            GpuAdapterRole.IntegratedOrPowerSaving => "节能核显",
            _ => "显卡",
        };
        IsHighPerformance = adapter.Role == GpuAdapterRole.DiscreteOrHighPerformance;
        CapacityBytes = adapter.DedicatedVideoMemoryBytes;
        CapacityDisplay = adapter.DedicatedVideoMemoryBytes > 0
            ? VramTrendTracker.FormatBytes(adapter.DedicatedVideoMemoryBytes)
            : "共享内存";
    }

    public string AdapterKey { get; }

    public string Name { get; }

    public string RoleLabel { get; }

    public bool IsHighPerformance { get; }

    public long CapacityBytes { get; }

    public string CapacityDisplay { get; }

    [ObservableProperty]
    private VramTrendStatus _status = VramTrendStatus.WarmingUp;

    [ObservableProperty]
    private string _statusLabel = "观察中";

    [ObservableProperty]
    private string _summary = "正在收集显卡总显存样本…";

    [ObservableProperty]
    private long _baselineDedicatedBytes;

    [ObservableProperty]
    private string _currentDisplay = "0.0 MiB";

    [ObservableProperty]
    private string _sharedCurrentDisplay = "0.0 MiB";

    [ObservableProperty]
    private string _deltaDisplay = "0.0 MiB";

    [ObservableProperty]
    private string _rateDisplay = "—";

    [ObservableProperty]
    private string _peakDisplay = "0.0 MiB";

    [ObservableProperty]
    private string _capacityUsageText = string.Empty;

    [ObservableProperty]
    private double _capacityUsagePercent;

    [ObservableProperty]
    private bool _isSuspectedLeak;

    [ObservableProperty]
    private bool _isRising;

    [ObservableProperty]
    private bool _isRecovered;

    [ObservableProperty]
    private IReadOnlyList<VramSamplePoint> _samples = [];

    public void ApplyTrend(VramTrendAnalysis analysis)
    {
        Status = analysis.Status;
        StatusLabel = analysis.StatusLabel;
        Summary = analysis.Summary;
        BaselineDedicatedBytes = analysis.BaselineDedicatedBytes;
        CurrentDisplay = VramTrendTracker.FormatBytes(analysis.CurrentDedicatedBytes);
        SharedCurrentDisplay = VramTrendTracker.FormatBytes(analysis.CurrentSharedBytes);
        DeltaDisplay = VramTrendTracker.FormatSignedBytes(analysis.DeltaDedicatedBytes);
        RateDisplay = analysis.ObservedDuration >= TimeSpan.FromSeconds(15)
            ? string.Create(CultureInfo.InvariantCulture, $"{(analysis.DedicatedSlopeMiBPerMinute >= 0 ? "+" : string.Empty)}{analysis.DedicatedSlopeMiBPerMinute:F1} MiB/分")
            : "—";
        PeakDisplay = VramTrendTracker.FormatBytes(analysis.MaxDedicatedBytes);
        IsSuspectedLeak = analysis.Status == VramTrendStatus.SuspectedLeak;
        IsRising = analysis.Status == VramTrendStatus.Rising;
        IsRecovered = analysis.Status == VramTrendStatus.Recovered;
        Samples = analysis.Samples;

        if (CapacityBytes > 0)
        {
            double percent = Math.Clamp(analysis.CurrentDedicatedBytes / (double)CapacityBytes * 100.0, 0, 100);
            CapacityUsagePercent = percent;
            CapacityUsageText = string.Create(CultureInfo.InvariantCulture, $"{percent:F1}% / {CapacityDisplay}");
        }
        else
        {
            CapacityUsagePercent = 0;
            CapacityUsageText = CapacityDisplay;
        }
    }
}
