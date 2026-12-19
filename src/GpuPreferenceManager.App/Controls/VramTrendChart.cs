using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using GpuPreferenceManager.Core.Metrics;

namespace GpuPreferenceManager.App.Controls;

/// <summary>
/// 轻量 WPF 显存趋势折线图控件，支持迷你 Sparkline 和带基线/共享曲线/悬停读数的完整图表。
/// </summary>
public sealed class VramTrendChart : FrameworkElement
{
    public static readonly DependencyProperty SamplesProperty = DependencyProperty.Register(
        nameof(Samples),
        typeof(IReadOnlyList<VramSamplePoint>),
        typeof(VramTrendChart),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, OnSamplesChanged));

    public static readonly DependencyProperty BaselineBytesProperty = DependencyProperty.Register(
        nameof(BaselineBytes),
        typeof(long),
        typeof(VramTrendChart),
        new FrameworkPropertyMetadata(0L, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ShowSharedProperty = DependencyProperty.Register(
        nameof(ShowShared),
        typeof(bool),
        typeof(VramTrendChart),
        new FrameworkPropertyMetadata(true, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty IsSparklineProperty = DependencyProperty.Register(
        nameof(IsSparkline),
        typeof(bool),
        typeof(VramTrendChart),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty LineBrushProperty = DependencyProperty.Register(
        nameof(LineBrush),
        typeof(Brush),
        typeof(VramTrendChart),
        new FrameworkPropertyMetadata(Brushes.Goldenrod, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty SharedLineBrushProperty = DependencyProperty.Register(
        nameof(SharedLineBrush),
        typeof(Brush),
        typeof(VramTrendChart),
        new FrameworkPropertyMetadata(Brushes.CornflowerBlue, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty GridBrushProperty = DependencyProperty.Register(
        nameof(GridBrush),
        typeof(Brush),
        typeof(VramTrendChart),
        new FrameworkPropertyMetadata(Brushes.DimGray, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty LabelBrushProperty = DependencyProperty.Register(
        nameof(LabelBrush),
        typeof(Brush),
        typeof(VramTrendChart),
        new FrameworkPropertyMetadata(Brushes.Gray, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty BaselineBrushProperty = DependencyProperty.Register(
        nameof(BaselineBrush),
        typeof(Brush),
        typeof(VramTrendChart),
        new FrameworkPropertyMetadata(Brushes.DarkGray, FrameworkPropertyMetadataOptions.AffectsRender));

    private static readonly Typeface LabelTypeface = new("Consolas");
    private int _hoverIndex = -1;
    private readonly ToolTip _hoverTip = new() { Placement = System.Windows.Controls.Primitives.PlacementMode.Mouse };

    public VramTrendChart()
    {
        ClipToBounds = true;
        UseLayoutRounding = true;
        SnapsToDevicePixels = true;
        ToolTipService.SetInitialShowDelay(this, 80);
    }

    public IReadOnlyList<VramSamplePoint>? Samples
    {
        get => (IReadOnlyList<VramSamplePoint>?)GetValue(SamplesProperty);
        set => SetValue(SamplesProperty, value);
    }

    public long BaselineBytes
    {
        get => (long)GetValue(BaselineBytesProperty);
        set => SetValue(BaselineBytesProperty, value);
    }

    public bool ShowShared
    {
        get => (bool)GetValue(ShowSharedProperty);
        set => SetValue(ShowSharedProperty, value);
    }

    public bool IsSparkline
    {
        get => (bool)GetValue(IsSparklineProperty);
        set => SetValue(IsSparklineProperty, value);
    }

    public Brush LineBrush
    {
        get => (Brush)GetValue(LineBrushProperty);
        set => SetValue(LineBrushProperty, value);
    }

    public Brush SharedLineBrush
    {
        get => (Brush)GetValue(SharedLineBrushProperty);
        set => SetValue(SharedLineBrushProperty, value);
    }

    public Brush GridBrush
    {
        get => (Brush)GetValue(GridBrushProperty);
        set => SetValue(GridBrushProperty, value);
    }

    public Brush LabelBrush
    {
        get => (Brush)GetValue(LabelBrushProperty);
        set => SetValue(LabelBrushProperty, value);
    }

    public Brush BaselineBrush
    {
        get => (Brush)GetValue(BaselineBrushProperty);
        set => SetValue(BaselineBrushProperty, value);
    }

    private static void OnSamplesChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is VramTrendChart chart && chart._hoverIndex >= 0)
        {
            IReadOnlyList<VramSamplePoint>? next = e.NewValue as IReadOnlyList<VramSamplePoint>;
            if (next is null || chart._hoverIndex >= next.Count)
            {
                chart._hoverIndex = -1;
                chart._hoverTip.IsOpen = false;
            }
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (IsSparkline || Samples is not { Count: >= 2 } samples || ActualWidth <= 20)
        {
            return;
        }

        Rect plot = GetPlotRect();
        Point pos = e.GetPosition(this);
        if (!plot.Contains(pos))
        {
            ClearHover();
            return;
        }

        double tStart = samples[0].SampleTimeUtc.UtcTicks;
        double tEnd = samples[^1].SampleTimeUtc.UtcTicks;
        double tSpan = Math.Max(1, tEnd - tStart);
        double ratio = Math.Clamp((pos.X - plot.Left) / Math.Max(1, plot.Width), 0, 1);
        double targetTick = tStart + ratio * tSpan;

        int closest = 0;
        double bestDist = double.MaxValue;
        for (int i = 0; i < samples.Count; i++)
        {
            double dist = Math.Abs(samples[i].SampleTimeUtc.UtcTicks - targetTick);
            if (dist < bestDist)
            {
                bestDist = dist;
                closest = i;
            }
        }

        if (_hoverIndex != closest)
        {
            _hoverIndex = closest;
            InvalidateVisual();
        }

        VramSamplePoint point = samples[closest];
        long delta = point.DedicatedBytes - BaselineBytes;
        string sharedPart = ShowShared
            ? $"\n共享：{VramTrendTracker.FormatBytes(point.SharedBytes)}"
            : string.Empty;
        _hoverTip.Content = string.Create(
            CultureInfo.InvariantCulture,
            $"{point.SampleTimeUtc.ToLocalTime():HH:mm:ss}\n专用：{VramTrendTracker.FormatBytes(point.DedicatedBytes)}（{VramTrendTracker.FormatSignedBytes(delta)}）{sharedPart}");
        if (!_hoverTip.IsOpen)
        {
            _hoverTip.IsOpen = true;
        }
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        ClearHover();
    }

    private void ClearHover()
    {
        if (_hoverIndex >= 0 || _hoverTip.IsOpen)
        {
            _hoverIndex = -1;
            _hoverTip.IsOpen = false;
            InvalidateVisual();
        }
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        DrawingContext dc = drawingContext;
        base.OnRender(dc);
        double width = ActualWidth;
        double height = ActualHeight;
        if (width <= 4 || height <= 4)
        {
            return;
        }

        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, width, height));

        IReadOnlyList<VramSamplePoint>? samples = Samples;
        if (samples is null || samples.Count == 0)
        {
            if (!IsSparkline)
            {
                FormattedText empty = CreateText("等待采样数据…", 11, LabelBrush);
                dc.DrawText(empty, new Point((width - empty.Width) / 2, (height - empty.Height) / 2));
            }

            return;
        }

        Rect plot = GetPlotRect();
        if (plot.Width <= 4 || plot.Height <= 4)
        {
            return;
        }

        (long minBytes, long maxBytes) = ComputeBounds(samples);
        double tStart = samples[0].SampleTimeUtc.UtcTicks;
        double tEnd = samples[^1].SampleTimeUtc.UtcTicks;
        double tSpan = tEnd - tStart;

        if (!IsSparkline)
        {
            DrawGridAndLabels(dc, plot, minBytes, maxBytes, samples[0].SampleTimeUtc, samples[^1].SampleTimeUtc);
        }

        // 基线水平参考虚线
        if (samples.Count >= 2 && BaselineBytes >= minBytes && BaselineBytes <= maxBytes)
        {
            double baseY = MapY(BaselineBytes, minBytes, maxBytes, plot);
            Pen baselinePen = new(BaselineBrush, IsSparkline ? 0.8 : 1.0)
            {
                DashStyle = new DashStyle([3, 3], 0),
            };
            baselinePen.Freeze();
            dc.DrawLine(baselinePen, new Point(plot.Left, baseY), new Point(plot.Right, baseY));
        }

        // 共享显存虚线（仅非迷你图）
        if (!IsSparkline && ShowShared && samples.Count >= 2)
        {
            StreamGeometry sharedGeo = BuildLineGeometry(samples, static p => p.SharedBytes, minBytes, maxBytes, tStart, tSpan, plot);
            Pen sharedPen = new(SharedLineBrush, 1.35)
            {
                DashStyle = new DashStyle([4, 3], 0),
            };
            sharedPen.Freeze();
            dc.DrawGeometry(null, sharedPen, sharedGeo);
        }

        // 专用显存填充与主折线
        if (samples.Count == 1)
        {
            double y = MapY(samples[0].DedicatedBytes, minBytes, maxBytes, plot);
            Pen dotLine = new(LineBrush, IsSparkline ? 1.2 : 1.6);
            dotLine.Freeze();
            dc.DrawLine(dotLine, new Point(plot.Left, y), new Point(plot.Right, y));
            dc.DrawEllipse(LineBrush, null, new Point(plot.Left + plot.Width / 2, y), 2.8, 2.8);
            return;
        }

        StreamGeometry lineGeo = BuildLineGeometry(samples, static p => p.DedicatedBytes, minBytes, maxBytes, tStart, tSpan, plot);
        StreamGeometry areaGeo = BuildAreaGeometry(samples, static p => p.DedicatedBytes, minBytes, maxBytes, tStart, tSpan, plot);

        Color lineColor = LineBrush is SolidColorBrush scb ? scb.Color : Colors.Goldenrod;
        LinearGradientBrush fill = new(
            Color.FromArgb(IsSparkline ? (byte)56 : (byte)70, lineColor.R, lineColor.G, lineColor.B),
            Color.FromArgb(4, lineColor.R, lineColor.G, lineColor.B),
            new Point(0, 0),
            new Point(0, 1));
        fill.Freeze();
        dc.DrawGeometry(fill, null, areaGeo);

        Pen mainPen = new(LineBrush, IsSparkline ? 1.5 : 2.0)
        {
            LineJoin = PenLineJoin.Round,
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
        };
        mainPen.Freeze();
        dc.DrawGeometry(null, mainPen, lineGeo);

        // 末尾当前点圆标
        double lastX = plot.Right;
        double lastY = MapY(samples[^1].DedicatedBytes, minBytes, maxBytes, plot);
        dc.DrawEllipse(LineBrush, null, new Point(lastX, lastY), IsSparkline ? 2.1 : 3.2, IsSparkline ? 2.1 : 3.2);

        // 悬停十字参考线与高亮圆点
        if (!IsSparkline && _hoverIndex >= 0 && _hoverIndex < samples.Count)
        {
            VramSamplePoint hp = samples[_hoverIndex];
            double hx = MapX(hp.SampleTimeUtc.UtcTicks, tStart, tSpan, plot);
            double hy = MapY(hp.DedicatedBytes, minBytes, maxBytes, plot);
            Pen guidePen = new(GridBrush, 1.0)
            {
                DashStyle = new DashStyle([2, 2], 0),
            };
            guidePen.Freeze();
            dc.DrawLine(guidePen, new Point(hx, plot.Top), new Point(hx, plot.Bottom));
            dc.DrawEllipse(Brushes.Transparent, new Pen(LineBrush, 1.6), new Point(hx, hy), 5, 5);
            dc.DrawEllipse(LineBrush, null, new Point(hx, hy), 2.8, 2.8);
        }
    }

    private Rect GetPlotRect()
    {
        if (IsSparkline)
        {
            return new Rect(2, 3, Math.Max(0, ActualWidth - 4), Math.Max(0, ActualHeight - 6));
        }

        const double left = 6;
        const double right = 6;
        const double top = 16;
        const double bottom = 18;
        return new Rect(left, top, Math.Max(0, ActualWidth - left - right), Math.Max(0, ActualHeight - top - bottom));
    }

    private (long MinBytes, long MaxBytes) ComputeBounds(IReadOnlyList<VramSamplePoint> samples)
    {
        long minVal = BaselineBytes > 0 ? BaselineBytes : samples[0].DedicatedBytes;
        long maxVal = BaselineBytes > 0 ? BaselineBytes : samples[0].DedicatedBytes;

        for (int i = 0; i < samples.Count; i++)
        {
            long d = samples[i].DedicatedBytes;
            if (d < minVal) minVal = d;
            if (d > maxVal) maxVal = d;

            if (!IsSparkline && ShowShared)
            {
                long s = samples[i].SharedBytes;
                if (s < minVal) minVal = s;
                if (s > maxVal) maxVal = s;
            }
        }

        if (maxVal <= minVal)
        {
            long pad = Math.Max(4L * 1024 * 1024, maxVal / 10);
            return (Math.Max(0, minVal - pad), maxVal + pad);
        }

        long range = maxVal - minVal;
        long margin = Math.Max(1024 * 1024, range / 10);
        return (Math.Max(0, minVal - margin), maxVal + margin);
    }

    private void DrawGridAndLabels(
        DrawingContext dc,
        Rect plot,
        long minBytes,
        long maxBytes,
        DateTimeOffset startUtc,
        DateTimeOffset endUtc)
    {
        Pen gridPen = new(GridBrush, 0.7);
        gridPen.Freeze();

        dc.DrawLine(gridPen, new Point(plot.Left, plot.Top), new Point(plot.Right, plot.Top));
        dc.DrawLine(gridPen, new Point(plot.Left, plot.Top + plot.Height / 2), new Point(plot.Right, plot.Top + plot.Height / 2));
        dc.DrawLine(gridPen, new Point(plot.Left, plot.Bottom), new Point(plot.Right, plot.Bottom));

        FormattedText maxText = CreateText(VramTrendTracker.FormatBytes(maxBytes), 9.5, LabelBrush);
        FormattedText minText = CreateText(VramTrendTracker.FormatBytes(minBytes), 9.5, LabelBrush);
        dc.DrawText(maxText, new Point(plot.Left, 1));
        dc.DrawText(minText, new Point(plot.Left, plot.Bottom + 2));

        TimeSpan span = endUtc > startUtc ? endUtc - startUtc : TimeSpan.Zero;
        string spanLabel = $"{startUtc.ToLocalTime():HH:mm:ss}  →  {endUtc.ToLocalTime():HH:mm:ss}（{VramTrendTracker.FormatDuration(span)}）";
        FormattedText timeText = CreateText(spanLabel, 9.5, LabelBrush);
        dc.DrawText(timeText, new Point(Math.Max(plot.Left + minText.Width + 10, plot.Right - timeText.Width), plot.Bottom + 2));

        if (BaselineBytes > 0)
        {
            FormattedText baseLabel = CreateText($"基线 {VramTrendTracker.FormatBytes(BaselineBytes)}", 9.5, LabelBrush);
            dc.DrawText(baseLabel, new Point(Math.Max(plot.Left + maxText.Width + 10, plot.Right - baseLabel.Width), 1));
        }
    }

    private FormattedText CreateText(string text, double fontSize, Brush brush)
    {
        double pixelsPerDip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        return new FormattedText(
            text,
            CultureInfo.CurrentCulture,
            FlowDirection.LeftToRight,
            LabelTypeface,
            fontSize,
            brush,
            pixelsPerDip);
    }

    private static StreamGeometry BuildLineGeometry(
        IReadOnlyList<VramSamplePoint> samples,
        Func<VramSamplePoint, long> selector,
        long minBytes,
        long maxBytes,
        double tStart,
        double tSpan,
        Rect plot)
    {
        StreamGeometry geo = new();
        using StreamGeometryContext ctx = geo.Open();
        for (int i = 0; i < samples.Count; i++)
        {
            double x = MapX(samples[i].SampleTimeUtc.UtcTicks, tStart, tSpan, plot);
            double y = MapY(selector(samples[i]), minBytes, maxBytes, plot);
            if (i == 0)
            {
                ctx.BeginFigure(new Point(x, y), isFilled: false, isClosed: false);
            }
            else
            {
                ctx.LineTo(new Point(x, y), isStroked: true, isSmoothJoin: true);
            }
        }

        geo.Freeze();
        return geo;
    }

    private static StreamGeometry BuildAreaGeometry(
        IReadOnlyList<VramSamplePoint> samples,
        Func<VramSamplePoint, long> selector,
        long minBytes,
        long maxBytes,
        double tStart,
        double tSpan,
        Rect plot)
    {
        StreamGeometry geo = new();
        using StreamGeometryContext ctx = geo.Open();
        double firstX = MapX(samples[0].SampleTimeUtc.UtcTicks, tStart, tSpan, plot);
        ctx.BeginFigure(new Point(firstX, plot.Bottom), isFilled: true, isClosed: true);
        for (int i = 0; i < samples.Count; i++)
        {
            double x = MapX(samples[i].SampleTimeUtc.UtcTicks, tStart, tSpan, plot);
            double y = MapY(selector(samples[i]), minBytes, maxBytes, plot);
            ctx.LineTo(new Point(x, y), isStroked: false, isSmoothJoin: true);
        }

        double lastX = MapX(samples[^1].SampleTimeUtc.UtcTicks, tStart, tSpan, plot);
        ctx.LineTo(new Point(lastX, plot.Bottom), isStroked: false, isSmoothJoin: false);
        geo.Freeze();
        return geo;
    }

    private static double MapX(double tick, double tStart, double tSpan, Rect plot) =>
        tSpan <= 0 ? plot.Right : plot.Left + (tick - tStart) / tSpan * plot.Width;

    private static double MapY(long value, long minBytes, long maxBytes, Rect plot)
    {
        double range = Math.Max(1d, maxBytes - minBytes);
        double ratio = Math.Clamp((value - minBytes) / range, 0, 1);
        return plot.Bottom - ratio * plot.Height;
    }
}
