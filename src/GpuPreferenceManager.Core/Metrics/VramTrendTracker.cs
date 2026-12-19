using System.Globalization;

namespace GpuPreferenceManager.Core.Metrics;

/// <summary>
/// 单次显存占用采样点。
/// </summary>
public readonly record struct VramSamplePoint(
    DateTimeOffset SampleTimeUtc,
    long DedicatedBytes,
    long SharedBytes);

/// <summary>
/// 显存趋势与泄露判定状态。
/// </summary>
public enum VramTrendStatus
{
    WarmingUp,
    Stable,
    Recovered,
    Rising,
    SuspectedLeak,
}

/// <summary>
/// 显存趋势分析窗口。
/// </summary>
public enum VramTrendWindow
{
    FiveMinutes,
    FifteenMinutes,
    ThirtyMinutes,
    All,
}

/// <summary>
/// 显存趋势分析结果。
/// </summary>
public sealed record VramTrendAnalysis(
    VramTrendStatus Status,
    string StatusLabel,
    string Summary,
    TimeSpan ObservedDuration,
    int SampleCount,
    long BaselineDedicatedBytes,
    long CurrentDedicatedBytes,
    long MinDedicatedBytes,
    long MaxDedicatedBytes,
    long DeltaDedicatedBytes,
    double? DeltaDedicatedPercent,
    double DedicatedSlopeMiBPerMinute,
    double DedicatedRSquared,
    double RetentionRatio,
    long FirstHalfMinDedicatedBytes,
    long SecondHalfMinDedicatedBytes,
    long BaselineSharedBytes,
    long CurrentSharedBytes,
    long MinSharedBytes,
    long MaxSharedBytes,
    long DeltaSharedBytes,
    double SharedSlopeMiBPerMinute,
    double SharedRSquared,
    bool IsSharedDriven,
    double RiskScore,
    IReadOnlyList<VramSamplePoint> Samples);

/// <summary>
/// 跟踪每个对象（应用或显卡）的有界显存时间序列并识别持续上涨/疑似泄露。
/// </summary>
public sealed class VramTrendTracker
{
    private const double MiB = 1024d * 1024d;
    private const long MiBBytes = 1024L * 1024L;
    private const int DefaultMaxStoredSamples = 1800;
    private const int DefaultMaxChartPoints = 180;

    private readonly int _maxStoredSamples;
    private readonly int _maxChartPoints;
    private readonly Dictionary<string, SeriesState> _series = new(StringComparer.OrdinalIgnoreCase);

    public VramTrendTracker(int maxStoredSamples = DefaultMaxStoredSamples, int maxChartPoints = DefaultMaxChartPoints)
    {
        if (maxStoredSamples < 60)
        {
            throw new ArgumentOutOfRangeException(nameof(maxStoredSamples), "最大采样点数不能小于 60。");
        }

        if (maxChartPoints < 16)
        {
            throw new ArgumentOutOfRangeException(nameof(maxChartPoints), "图表最大点数不能小于 16。");
        }

        _maxStoredSamples = maxStoredSamples;
        _maxChartPoints = maxChartPoints;
    }

    public int TrackedCount => _series.Count;

    public void Record(string key, DateTimeOffset sampleTimeUtc, long dedicatedBytes, long sharedBytes)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        VramSamplePoint point = new(sampleTimeUtc, Math.Max(0, dedicatedBytes), Math.Max(0, sharedBytes));

        if (!_series.TryGetValue(key, out SeriesState? state))
        {
            state = new SeriesState(point);
            state.Samples.Add(point);
            _series[key] = state;
            return;
        }

        VramSamplePoint last = state.Samples[^1];
        if (sampleTimeUtc < last.SampleTimeUtc)
        {
            return;
        }

        if (sampleTimeUtc == last.SampleTimeUtc)
        {
            state.Samples[^1] = point;
            if (state.Samples.Count == 1)
            {
                state.SessionBaseline = point;
            }

            return;
        }

        state.Samples.Add(point);
        if (state.Samples.Count > _maxStoredSamples)
        {
            CompactOlderHalf(state.Samples);
        }
    }

    public IReadOnlyList<VramSamplePoint> GetRawSamples(string key, VramTrendWindow window, DateTimeOffset? referenceTimeUtc = null)
    {
        if (!_series.TryGetValue(key, out SeriesState? state) || state.Samples.Count == 0)
        {
            return [];
        }

        DateTimeOffset now = referenceTimeUtc ?? state.Samples[^1].SampleTimeUtc;
        return SliceWindow(state.Samples, window, now);
    }

    public VramTrendAnalysis Analyze(string key, VramTrendWindow window = VramTrendWindow.FifteenMinutes, DateTimeOffset? referenceTimeUtc = null)
    {
        if (!_series.TryGetValue(key, out SeriesState? state) || state.Samples.Count == 0)
        {
            return CreateEmpty();
        }

        DateTimeOffset now = referenceTimeUtc ?? state.Samples[^1].SampleTimeUtc;
        List<VramSamplePoint> windowSamples = SliceWindow(state.Samples, window, now);
        if (windowSamples.Count == 0)
        {
            windowSamples.Add(state.Samples[^1]);
        }

        VramSamplePoint baseline = window == VramTrendWindow.All
            ? state.SessionBaseline
            : windowSamples[0];
        VramSamplePoint current = windowSamples[^1];
        TimeSpan duration = current.SampleTimeUtc > baseline.SampleTimeUtc
            ? current.SampleTimeUtc - baseline.SampleTimeUtc
            : TimeSpan.Zero;

        ChannelStats dedicated = ComputeChannelStats(
            windowSamples,
            baseline.DedicatedBytes,
            current.DedicatedBytes,
            static p => p.DedicatedBytes,
            duration);
        ChannelStats shared = ComputeChannelStats(
            windowSamples,
            baseline.SharedBytes,
            current.SharedBytes,
            static p => p.SharedBytes,
            duration);

        (VramTrendStatus status, bool isSharedDriven, string summary) = Classify(
            duration,
            windowSamples.Count,
            dedicated,
            shared);

        double riskScore = ComputeRiskScore(status, isSharedDriven ? shared : dedicated, current.DedicatedBytes);
        IReadOnlyList<VramSamplePoint> chartPoints = DownsampleForChart(windowSamples, _maxChartPoints);

        return new VramTrendAnalysis(
            status,
            GetStatusLabel(status),
            summary,
            duration,
            windowSamples.Count,
            baseline.DedicatedBytes,
            current.DedicatedBytes,
            dedicated.MinBytes,
            dedicated.MaxBytes,
            dedicated.DeltaBytes,
            dedicated.DeltaPercent,
            dedicated.SlopeMiBPerMinute,
            dedicated.RSquared,
            dedicated.RetentionRatio,
            dedicated.FirstHalfMinBytes,
            dedicated.SecondHalfMinBytes,
            baseline.SharedBytes,
            current.SharedBytes,
            shared.MinBytes,
            shared.MaxBytes,
            shared.DeltaBytes,
            shared.SlopeMiBPerMinute,
            shared.RSquared,
            isSharedDriven,
            riskScore,
            chartPoints);
    }

    public void Reset(string key) => _series.Remove(key);

    public void ResetAll() => _series.Clear();

    public void Prune(ISet<string> activeKeys)
    {
        ArgumentNullException.ThrowIfNull(activeKeys);
        foreach (string key in _series.Keys.ToList())
        {
            if (!activeKeys.Contains(key))
            {
                _series.Remove(key);
            }
        }
    }

    public static string GetStatusLabel(VramTrendStatus status) => status switch
    {
        VramTrendStatus.SuspectedLeak => "疑似泄露",
        VramTrendStatus.Rising => "持续上涨",
        VramTrendStatus.Recovered => "已回落",
        VramTrendStatus.Stable => "平稳",
        _ => "观察中",
    };

    public static string GetWindowLabel(VramTrendWindow window) => window switch
    {
        VramTrendWindow.FiveMinutes => "5 分钟",
        VramTrendWindow.FifteenMinutes => "15 分钟",
        VramTrendWindow.ThirtyMinutes => "30 分钟",
        _ => "全部已记录",
    };

    public static string FormatBytes(long bytes)
    {
        long abs = Math.Abs(bytes);
        string sign = bytes < 0 ? "-" : string.Empty;
        return abs >= 1024L * 1024 * 1024
            ? string.Create(CultureInfo.InvariantCulture, $"{sign}{abs / (1024d * 1024 * 1024):F2} GiB")
            : string.Create(CultureInfo.InvariantCulture, $"{sign}{abs / MiB:F1} MiB");
    }

    public static string FormatSignedBytes(long bytes)
    {
        string prefix = bytes > 0 ? "+" : string.Empty;
        return prefix + FormatBytes(bytes);
    }

    public static string FormatDuration(TimeSpan duration)
    {
        if (duration < TimeSpan.FromMinutes(1))
        {
            return string.Create(CultureInfo.InvariantCulture, $"{Math.Max(0, (int)Math.Round(duration.TotalSeconds))} 秒");
        }

        if (duration < TimeSpan.FromHours(1))
        {
            int minutes = (int)duration.TotalMinutes;
            int seconds = duration.Seconds;
            return seconds == 0
                ? string.Create(CultureInfo.InvariantCulture, $"{minutes} 分")
                : string.Create(CultureInfo.InvariantCulture, $"{minutes} 分 {seconds} 秒");
        }

        return string.Create(CultureInfo.InvariantCulture, $"{(int)duration.TotalHours} 小时 {duration.Minutes} 分");
    }

    private static VramTrendAnalysis CreateEmpty() => new(
        VramTrendStatus.WarmingUp,
        GetStatusLabel(VramTrendStatus.WarmingUp),
        "正在收集显存样本，积累 60 秒数据后开始判断趋势。",
        TimeSpan.Zero,
        0,
        0,
        0,
        0,
        0,
        0,
        null,
        0,
        0,
        0,
        0,
        0,
        0,
        0,
        0,
        0,
        0,
        0,
        0,
        false,
        0,
        []);

    private static (VramTrendStatus Status, bool IsSharedDriven, string Summary) Classify(
        TimeSpan duration,
        int sampleCount,
        ChannelStats dedicated,
        ChannelStats shared)
    {
        if (duration < TimeSpan.FromSeconds(30) || sampleCount < 6)
        {
            return (
                VramTrendStatus.WarmingUp,
                false,
                string.Create(CultureInfo.InvariantCulture, $"已观察 {FormatDuration(duration)}（{sampleCount} 次采样），满 60 秒后开始趋势判断。"));
        }

        if (IsSuspectedLeak(duration, sampleCount, dedicated, isShared: false))
        {
            return (
                VramTrendStatus.SuspectedLeak,
                false,
                BuildLeakSummary("专用显存", duration, dedicated));
        }

        if (IsSuspectedLeak(duration, sampleCount, shared, isShared: true))
        {
            return (
                VramTrendStatus.SuspectedLeak,
                true,
                BuildLeakSummary("共享显存", duration, shared));
        }

        if (duration < TimeSpan.FromSeconds(60) || sampleCount < 8)
        {
            if (IsRecovered(dedicated))
            {
                return (VramTrendStatus.Recovered, false, BuildRecoveredSummary("专用显存", dedicated));
            }

            return (
                VramTrendStatus.WarmingUp,
                false,
                string.Create(CultureInfo.InvariantCulture, $"已观察 {FormatDuration(duration)}（{sampleCount} 次采样），满 60 秒后开始趋势判断。"));
        }

        if (IsRising(dedicated, isShared: false))
        {
            return (
                VramTrendStatus.Rising,
                false,
                BuildRisingSummary("专用显存", duration, dedicated));
        }

        if (IsRising(shared, isShared: true))
        {
            return (
                VramTrendStatus.Rising,
                true,
                BuildRisingSummary("共享显存", duration, shared));
        }

        if (IsRecovered(dedicated))
        {
            return (VramTrendStatus.Recovered, false, BuildRecoveredSummary("专用显存", dedicated));
        }

        if (IsRecovered(shared))
        {
            return (VramTrendStatus.Recovered, true, BuildRecoveredSummary("共享显存", shared));
        }

        return (
            VramTrendStatus.Stable,
            false,
            string.Create(
                CultureInfo.InvariantCulture,
                $"过去 {FormatDuration(duration)}专用显存在 {FormatBytes(dedicated.MinBytes)} 至 {FormatBytes(dedicated.MaxBytes)} 间波动，未见持续上涨。"));
    }

    private static bool IsSuspectedLeak(TimeSpan duration, int sampleCount, ChannelStats stats, bool isShared)
    {
        long minDeltaBytes = isShared ? 128L * MiBBytes : 64L * MiBBytes;
        long largeDeltaBytes = isShared ? 512L * MiBBytes : 256L * MiBBytes;
        double shortSlope = isShared ? 16.0 : 8.0;
        double longSlope = isShared ? 8.0 : 4.0;
        double runawaySlope = isShared ? 120.0 : 60.0;

        bool normalWindow = duration >= TimeSpan.FromSeconds(180)
            && sampleCount >= 16
            && stats.DeltaBytes >= minDeltaBytes
            && (stats.DeltaBytes >= largeDeltaBytes || (stats.DeltaPercent ?? 100.0) >= 25.0)
            && stats.SlopeMiBPerMinute >= (duration >= TimeSpan.FromSeconds(300) ? longSlope : shortSlope);

        bool runawayWindow = duration >= TimeSpan.FromSeconds(90)
            && sampleCount >= 12
            && stats.DeltaBytes >= largeDeltaBytes
            && stats.SlopeMiBPerMinute >= runawaySlope
            && stats.RSquared >= 0.60;

        if (!normalWindow && !runawayWindow)
        {
            return false;
        }

        long minFloorRise = Math.Max(isShared ? 16L * MiBBytes : 8L * MiBBytes, (long)(stats.DeltaBytes * 0.15));
        double minRecentSlope = Math.Max(isShared ? 2.0 : 1.0, stats.SlopeMiBPerMinute * 0.20);

        return stats.RetentionRatio >= 0.65
            && stats.RSquared >= 0.45
            && stats.SecondHalfMinBytes >= stats.FirstHalfMinBytes + minFloorRise
            && stats.SecondHalfMedianBytes >= stats.FirstHalfMedianBytes + minFloorRise
            && stats.RecentHalfSlopeMiBPerMinute >= minRecentSlope;
    }

    private static bool IsRising(ChannelStats stats, bool isShared)
    {
        long minDeltaBytes = isShared ? 32L * MiBBytes : 16L * MiBBytes;
        long minRelDeltaBytes = isShared ? 16L * MiBBytes : 8L * MiBBytes;
        double minSlope = isShared ? 4.0 : 2.0;
        double minRecentSlope = isShared ? 1.0 : 0.5;

        bool enoughGrowth = stats.DeltaBytes >= minDeltaBytes
            || (stats.DeltaBytes >= minRelDeltaBytes && (stats.DeltaPercent ?? 0) >= 20.0);

        return enoughGrowth
            && stats.SlopeMiBPerMinute >= minSlope
            && stats.RetentionRatio >= 0.55
            && stats.RSquared >= 0.30
            && stats.SecondHalfMedianBytes > stats.FirstHalfMedianBytes
            && stats.RecentHalfSlopeMiBPerMinute >= minRecentSlope;
    }

    private static bool IsRecovered(ChannelStats stats)
    {
        long peakAboveBaseline = stats.MaxBytes - stats.BaselineBytes;
        bool meaningfulSpike = peakAboveBaseline >= 32L * MiBBytes
            && (peakAboveBaseline >= 128L * MiBBytes || (stats.BaselineBytes >= MiBBytes && peakAboveBaseline * 4L >= stats.BaselineBytes));
        return meaningfulSpike && (stats.RetentionRatio <= 0.35 || stats.DeltaBytes <= 16L * MiBBytes);
    }

    private static string BuildLeakSummary(string label, TimeSpan duration, ChannelStats stats)
    {
        string percentText = stats.DeltaPercent is double pct
            ? string.Create(CultureInfo.InvariantCulture, $"（+{pct:F0}%）")
            : string.Empty;
        return string.Create(
            CultureInfo.InvariantCulture,
            $"过去 {FormatDuration(duration)}{label}净增 {FormatSignedBytes(stats.DeltaBytes)}{percentText}，增速约 +{stats.SlopeMiBPerMinute:F1} MiB/分；最低谷值从 {FormatBytes(stats.FirstHalfMinBytes)} 抬升至 {FormatBytes(stats.SecondHalfMinBytes)}，未见回落。");
    }

    private static string BuildRisingSummary(string label, TimeSpan duration, ChannelStats stats)
    {
        string percentText = stats.DeltaPercent is double pct
            ? string.Create(CultureInfo.InvariantCulture, $"（+{pct:F0}%）")
            : string.Empty;
        return string.Create(
            CultureInfo.InvariantCulture,
            $"过去 {FormatDuration(duration)}{label}净增 {FormatSignedBytes(stats.DeltaBytes)}{percentText}，速率约 +{stats.SlopeMiBPerMinute:F1} MiB/分，建议继续观察是否回落。");
    }

    private static string BuildRecoveredSummary(string label, ChannelStats stats)
    {
        long peakGain = Math.Max(1, stats.MaxBytes - stats.BaselineBytes);
        double releasedPercent = Math.Clamp((1.0 - (stats.CurrentBytes - stats.BaselineBytes) / (double)peakGain) * 100.0, 0, 100);
        return string.Create(
            CultureInfo.InvariantCulture,
            $"{label}曾升至 {FormatBytes(stats.MaxBytes)}，现已回落至 {FormatBytes(stats.CurrentBytes)}（释放约 {releasedPercent:F0}%），符合正常波动。");
    }

    private static double ComputeRiskScore(VramTrendStatus status, ChannelStats primary, long currentDedicatedBytes)
    {
        double deltaMiB = Math.Max(0, primary.DeltaBytes / MiB);
        double slope = Math.Max(0, primary.SlopeMiBPerMinute);
        return status switch
        {
            VramTrendStatus.SuspectedLeak => 4_000_000d + slope * 1_000d + deltaMiB,
            VramTrendStatus.Rising => 2_000_000d + slope * 1_000d + deltaMiB,
            VramTrendStatus.Recovered => 500_000d + Math.Max(0, (primary.MaxBytes - primary.BaselineBytes) / MiB),
            VramTrendStatus.Stable => 100_000d + deltaMiB,
            _ => currentDedicatedBytes / MiB * 0.01,
        };
    }

    private static ChannelStats ComputeChannelStats(
        List<VramSamplePoint> samples,
        long baselineBytes,
        long currentBytes,
        Func<VramSamplePoint, long> selector,
        TimeSpan duration)
    {
        long minBytes = Math.Min(baselineBytes, currentBytes);
        long maxBytes = Math.Max(baselineBytes, currentBytes);
        for (int i = 0; i < samples.Count; i++)
        {
            long value = selector(samples[i]);
            if (value < minBytes)
            {
                minBytes = value;
            }

            if (value > maxBytes)
            {
                maxBytes = value;
            }
        }

        long deltaBytes = currentBytes - baselineBytes;
        double? deltaPercent = baselineBytes >= MiBBytes
            ? deltaBytes / (double)baselineBytes * 100.0
            : null;
        long peakGain = maxBytes - baselineBytes;
        double retentionRatio = peakGain > 0
            ? Math.Clamp(deltaBytes / (double)peakGain, 0, 1)
            : 0;

        int mid = samples.Count / 2;
        long firstHalfMin = long.MaxValue;
        long secondHalfMin = long.MaxValue;
        List<long> firstHalfValues = new(Math.Max(1, mid));
        List<long> secondHalfValues = new(Math.Max(1, samples.Count - mid));

        for (int i = 0; i < samples.Count; i++)
        {
            long value = selector(samples[i]);
            if (i < mid)
            {
                firstHalfValues.Add(value);
                if (value < firstHalfMin)
                {
                    firstHalfMin = value;
                }
            }
            else
            {
                secondHalfValues.Add(value);
                if (value < secondHalfMin)
                {
                    secondHalfMin = value;
                }
            }
        }

        if (firstHalfValues.Count == 0)
        {
            firstHalfMin = baselineBytes;
            firstHalfValues.Add(baselineBytes);
        }

        if (secondHalfValues.Count == 0)
        {
            secondHalfMin = currentBytes;
            secondHalfValues.Add(currentBytes);
        }

        long firstHalfMedian = ComputeMedian(firstHalfValues);
        long secondHalfMedian = ComputeMedian(secondHalfValues);

        (double slope, double rSquared) = duration > TimeSpan.Zero && samples.Count >= 2
            ? ComputeRegression(samples, 0, samples.Count, selector)
            : (0, 0);
        (double recentHalfSlope, _) = samples.Count - mid >= 2
            ? ComputeRegression(samples, mid, samples.Count - mid, selector)
            : (slope, 0);

        return new ChannelStats(
            baselineBytes,
            currentBytes,
            minBytes,
            maxBytes,
            deltaBytes,
            deltaPercent,
            slope,
            rSquared,
            recentHalfSlope,
            retentionRatio,
            firstHalfMin,
            secondHalfMin,
            firstHalfMedian,
            secondHalfMedian);
    }

    private static (double SlopeMiBPerMinute, double RSquared) ComputeRegression(
        List<VramSamplePoint> samples,
        int startIndex,
        int count,
        Func<VramSamplePoint, long> selector)
    {
        if (count < 2)
        {
            return (0, 0);
        }

        DateTimeOffset t0 = samples[startIndex].SampleTimeUtc;
        double sumX = 0;
        double sumY = 0;
        for (int i = 0; i < count; i++)
        {
            VramSamplePoint p = samples[startIndex + i];
            sumX += (p.SampleTimeUtc - t0).TotalMinutes;
            sumY += selector(p) / MiB;
        }

        double meanX = sumX / count;
        double meanY = sumY / count;
        double sxx = 0;
        double sxy = 0;
        double syy = 0;
        for (int i = 0; i < count; i++)
        {
            VramSamplePoint p = samples[startIndex + i];
            double dx = (p.SampleTimeUtc - t0).TotalMinutes - meanX;
            double dy = selector(p) / MiB - meanY;
            sxx += dx * dx;
            sxy += dx * dy;
            syy += dy * dy;
        }

        if (sxx <= 1e-12)
        {
            return (0, 0);
        }

        double slope = sxy / sxx;
        double rSquared = syy <= 1e-12
            ? 0
            : Math.Clamp(sxy * sxy / (sxx * syy), 0, 1);
        return (slope, rSquared);
    }

    private static long ComputeMedian(List<long> values)
    {
        values.Sort();
        int mid = values.Count / 2;
        return values.Count % 2 == 1
            ? values[mid]
            : (values[mid - 1] + values[mid]) / 2;
    }

    private static List<VramSamplePoint> SliceWindow(
        List<VramSamplePoint> samples,
        VramTrendWindow window,
        DateTimeOffset nowUtc)
    {
        if (window == VramTrendWindow.All)
        {
            return samples.ToList();
        }

        TimeSpan span = window switch
        {
            VramTrendWindow.FiveMinutes => TimeSpan.FromMinutes(5),
            VramTrendWindow.FifteenMinutes => TimeSpan.FromMinutes(15),
            VramTrendWindow.ThirtyMinutes => TimeSpan.FromMinutes(30),
            _ => TimeSpan.FromMinutes(15),
        };
        DateTimeOffset cutoff = nowUtc - span;
        int startIndex = 0;
        while (startIndex < samples.Count && samples[startIndex].SampleTimeUtc < cutoff)
        {
            startIndex++;
        }

        if (startIndex >= samples.Count)
        {
            return [samples[^1]];
        }

        return samples.GetRange(startIndex, samples.Count - startIndex);
    }

    private static void CompactOlderHalf(List<VramSamplePoint> samples)
    {
        int half = samples.Count / 2;
        int pairCount = half / 2;
        List<VramSamplePoint> compacted = new(pairCount + (samples.Count - pairCount * 2));
        for (int i = 0; i < pairCount * 2; i += 2)
        {
            VramSamplePoint a = samples[i];
            VramSamplePoint b = samples[i + 1];
            long midTicks = a.SampleTimeUtc.UtcTicks + (b.SampleTimeUtc.UtcTicks - a.SampleTimeUtc.UtcTicks) / 2;
            compacted.Add(new(
                new DateTimeOffset(midTicks, TimeSpan.Zero),
                (a.DedicatedBytes + b.DedicatedBytes) / 2,
                (a.SharedBytes + b.SharedBytes) / 2));
        }

        for (int i = pairCount * 2; i < samples.Count; i++)
        {
            compacted.Add(samples[i]);
        }

        samples.Clear();
        samples.AddRange(compacted);
    }

    private static List<VramSamplePoint> DownsampleForChart(List<VramSamplePoint> samples, int maxPoints)
    {
        if (samples.Count <= maxPoints)
        {
            return samples;
        }

        // 按分桶保留每桶内专用显存的最小值与最大值点（按时间排序），避免尖峰与谷值失真。
        List<VramSamplePoint> result = new(maxPoints) { samples[0] };
        int interiorCount = samples.Count - 2;
        int bucketCount = Math.Max(1, (maxPoints - 2) / 2);
        double bucketSize = interiorCount / (double)bucketCount;

        for (int bucket = 0; bucket < bucketCount; bucket++)
        {
            int start = 1 + (int)Math.Floor(bucket * bucketSize);
            int end = bucket == bucketCount - 1
                ? samples.Count - 1
                : 1 + (int)Math.Floor((bucket + 1) * bucketSize);
            if (start >= end)
            {
                continue;
            }

            int minIdx = start;
            int maxIdx = start;
            for (int i = start + 1; i < end; i++)
            {
                if (samples[i].DedicatedBytes < samples[minIdx].DedicatedBytes)
                {
                    minIdx = i;
                }

                if (samples[i].DedicatedBytes > samples[maxIdx].DedicatedBytes)
                {
                    maxIdx = i;
                }
            }

            if (minIdx == maxIdx)
            {
                result.Add(samples[minIdx]);
            }
            else if (minIdx < maxIdx)
            {
                result.Add(samples[minIdx]);
                result.Add(samples[maxIdx]);
            }
            else
            {
                result.Add(samples[maxIdx]);
                result.Add(samples[minIdx]);
            }
        }

        result.Add(samples[^1]);
        return result;
    }

    private sealed class SeriesState(VramSamplePoint baseline)
    {
        public VramSamplePoint SessionBaseline { get; set; } = baseline;

        public List<VramSamplePoint> Samples { get; } = [];
    }

    private readonly record struct ChannelStats(
        long BaselineBytes,
        long CurrentBytes,
        long MinBytes,
        long MaxBytes,
        long DeltaBytes,
        double? DeltaPercent,
        double SlopeMiBPerMinute,
        double RSquared,
        double RecentHalfSlopeMiBPerMinute,
        double RetentionRatio,
        long FirstHalfMinBytes,
        long SecondHalfMinBytes,
        long FirstHalfMedianBytes,
        long SecondHalfMedianBytes);
}
