using GpuPreferenceManager.Core.Metrics;

namespace GpuPreferenceManager.Core.Tests;

public sealed class VramTrendTrackerTests
{
    private const long MiB = 1024L * 1024L;
    private static readonly DateTimeOffset T0 = new(2026, 12, 19, 6, 0, 0, TimeSpan.Zero);

    [Fact]
    public void ShortObservationReturnsWarmingUp()
    {
        VramTrendTracker tracker = new();
        for (int s = 0; s <= 20; s += 2)
        {
            tracker.Record("app", T0.AddSeconds(s), (100 + s) * MiB, 10 * MiB);
        }

        VramTrendAnalysis analysis = tracker.Analyze("app");
        Assert.Equal(VramTrendStatus.WarmingUp, analysis.Status);
    }

    [Fact]
    public void SteadyFluctuationReturnsStable()
    {
        VramTrendTracker tracker = new();
        for (int s = 0; s <= 240; s += 4)
        {
            long wave = (s / 4 % 4) switch
            {
                0 => 100 * MiB,
                1 => 118 * MiB,
                2 => 108 * MiB,
                _ => 112 * MiB,
            };
            tracker.Record("app", T0.AddSeconds(s), wave, 20 * MiB);
        }

        VramTrendAnalysis analysis = tracker.Analyze("app");
        Assert.Equal(VramTrendStatus.Stable, analysis.Status);
    }

    [Fact]
    public void SpikeAndReleaseReturnsRecovered()
    {
        VramTrendTracker tracker = new();
        for (int s = 0; s <= 240; s += 4)
        {
            long value = s switch
            {
                < 40 => 100 * MiB,
                < 120 => 420 * MiB,
                < 180 => 220 * MiB,
                _ => 108 * MiB,
            };
            tracker.Record("app", T0.AddSeconds(s), value, 20 * MiB);
        }

        VramTrendAnalysis analysis = tracker.Analyze("app");
        Assert.Equal(VramTrendStatus.Recovered, analysis.Status);
        Assert.Contains("回落", analysis.Summary);
    }

    [Fact]
    public void OneTimeStepUpThenFlatDoesNotFlagLeak()
    {
        VramTrendTracker tracker = new();
        for (int s = 0; s <= 300; s += 5)
        {
            long value = s < 30 ? 100 * MiB : 280 * MiB + (s % 10 == 0 ? 3 * MiB : 0);
            tracker.Record("app", T0.AddSeconds(s), value, 20 * MiB);
        }

        VramTrendAnalysis analysis = tracker.Analyze("app");
        Assert.Equal(VramTrendStatus.Stable, analysis.Status);
    }

    [Fact]
    public void ContinuousDedicatedGrowthFlagsSuspectedLeak()
    {
        VramTrendTracker tracker = new();
        for (int s = 0; s <= 240; s += 4)
        {
            long value = (120 + s) * MiB; // +240 MiB over 4 min (+60 MiB/min)
            tracker.Record("app", T0.AddSeconds(s), value, 30 * MiB);
        }

        VramTrendAnalysis analysis = tracker.Analyze("app");
        Assert.Equal(VramTrendStatus.SuspectedLeak, analysis.Status);
        Assert.False(analysis.IsSharedDriven);
        Assert.True(analysis.DedicatedSlopeMiBPerMinute > 50);
        Assert.True(analysis.DedicatedRSquared > 0.99);
        Assert.True(analysis.SecondHalfMinDedicatedBytes > analysis.FirstHalfMinDedicatedBytes);
    }

    [Fact]
    public void SawtoothUpwardLeakFlagsSuspectedLeak()
    {
        VramTrendTracker tracker = new();
        for (int i = 0; i <= 60; i++)
        {
            int s = i * 5; // 300s = 5 min
            long trend = 100 * MiB + i * 3 * MiB; // +180 MiB baseline climb
            long wobble = (i % 4) switch
            {
                0 => -12 * MiB,
                1 => 25 * MiB,
                2 => 0,
                _ => 18 * MiB,
            };
            tracker.Record("app", T0.AddSeconds(s), trend + wobble, 20 * MiB);
        }

        VramTrendAnalysis analysis = tracker.Analyze("app");
        Assert.Equal(VramTrendStatus.SuspectedLeak, analysis.Status);
    }

    [Fact]
    public void ModerateGrowthFlagsRising()
    {
        VramTrendTracker tracker = new();
        for (int s = 0; s <= 180; s += 5)
        {
            long value = 100 * MiB + (long)(s / 180.0 * 36.0 * MiB); // +36 MiB in 3 min (+12 MiB/min)
            tracker.Record("app", T0.AddSeconds(s), value, 10 * MiB);
        }

        VramTrendAnalysis analysis = tracker.Analyze("app");
        Assert.Equal(VramTrendStatus.Rising, analysis.Status);
    }

    [Fact]
    public void SharedMemoryLeakFlagsSharedDrivenSuspectedLeak()
    {
        VramTrendTracker tracker = new();
        for (int s = 0; s <= 240; s += 4)
        {
            tracker.Record("app", T0.AddSeconds(s), 40 * MiB, (150 + s) * MiB);
        }

        VramTrendAnalysis analysis = tracker.Analyze("app");
        Assert.Equal(VramTrendStatus.SuspectedLeak, analysis.Status);
        Assert.True(analysis.IsSharedDriven);
        Assert.Contains("共享显存", analysis.Summary);
    }

    [Fact]
    public void CompactionKeepsBufferBoundedAndPreservesSessionBaseline()
    {
        VramTrendTracker tracker = new(maxStoredSamples: 120, maxChartPoints: 60);
        for (int s = 0; s < 500; s++)
        {
            tracker.Record("app", T0.AddSeconds(s), (50 + s) * MiB, 10 * MiB);
        }

        IReadOnlyList<VramSamplePoint> raw = tracker.GetRawSamples("app", VramTrendWindow.All);
        VramTrendAnalysis analysis = tracker.Analyze("app", VramTrendWindow.All);
        Assert.True(raw.Count <= 120);
        Assert.True(analysis.Samples.Count <= 60);
        Assert.Equal(50 * MiB, analysis.BaselineDedicatedBytes);
        Assert.Equal(549 * MiB, analysis.CurrentDedicatedBytes);
    }

    [Fact]
    public void ResetClearsPreviousHistory()
    {
        VramTrendTracker tracker = new();
        for (int s = 0; s <= 240; s += 4)
        {
            tracker.Record("app", T0.AddSeconds(s), (100 + s) * MiB, 10 * MiB);
        }

        tracker.Reset("app");
        tracker.Record("app", T0.AddSeconds(244), 344 * MiB, 10 * MiB);

        VramTrendAnalysis analysis = tracker.Analyze("app");
        Assert.Equal(VramTrendStatus.WarmingUp, analysis.Status);
        Assert.Equal(1, analysis.SampleCount);
    }
}
