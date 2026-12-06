using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using VocalB1.App.Services;

namespace VocalB1.App.Controls;

/// <summary>One draggable key point shown on a <see cref="SparklineView"/>.</summary>
/// <param name="Index">Index in the owner's ordered key list, echoed back while dragging.</param>
public sealed record PreviewPointHandle(int Index, double Beat, double Value);

/// <summary>Payload of <see cref="SparklineView.PointDragged"/> in chart data coordinates.</summary>
public sealed class PreviewPointDragEventArgs(int index, double beat, double value) : EventArgs
{
    public int Index { get; } = index;

    public double Beat { get; } = beat;

    public double Value { get; } = value;
}

/// <summary>
/// Small line chart for a node preview (time curve / gradient / noise). Draws a grid with value labels,
/// the interpolated line and its key points; when the points expose an editable beat range they can be
/// dragged directly inside the chart.
/// </summary>
public sealed class SparklineView : FrameworkElement
{
    public static readonly DependencyProperty ValuesProperty = DependencyProperty.Register(
        nameof(Values), typeof(IReadOnlyList<double>), typeof(SparklineView),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>Key points drawn on the curve; also the drag targets when <see cref="XEnd"/> &gt; <see cref="XStart"/>.</summary>
    public static readonly DependencyProperty PointsProperty = DependencyProperty.Register(
        nameof(Points), typeof(IReadOnlyList<PreviewPointHandle>), typeof(SparklineView),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty XStartProperty = DependencyProperty.Register(
        nameof(XStart), typeof(double), typeof(SparklineView),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty XEndProperty = DependencyProperty.Register(
        nameof(XEnd), typeof(double), typeof(SparklineView),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>Fixed value-axis lower bound; together with <see cref="YMax"/> it stops the chart from rescaling.</summary>
    public static readonly DependencyProperty YMinProperty = DependencyProperty.Register(
        nameof(YMin), typeof(double), typeof(SparklineView),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>Fixed value-axis upper bound; ignored while it is not greater than <see cref="YMin"/>.</summary>
    public static readonly DependencyProperty YMaxProperty = DependencyProperty.Register(
        nameof(YMax), typeof(double), typeof(SparklineView),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>Optional text under the chart, e.g. the beat range the preview covers.</summary>
    public static readonly DependencyProperty AxisCaptionProperty = DependencyProperty.Register(
        nameof(AxisCaption), typeof(string), typeof(SparklineView),
        new FrameworkPropertyMetadata(string.Empty, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty EmptyTextProperty = DependencyProperty.Register(
        nameof(EmptyText), typeof(string), typeof(SparklineView),
        new FrameworkPropertyMetadata("该节点没有可预览的曲线", FrameworkPropertyMetadataOptions.AffectsRender));

    private const double LeftGutter = 34;
    private const double RightGutter = 8;
    private const double TopGutter = 8;
    private const double HandleRadius = 4;

    // Plot geometry cached by the last render so mouse hit-testing matches what is on screen.
    private Rect _plot;
    private double _plotMin;
    private double _plotMax;

    // Drag state: the axis ranges are frozen for the whole gesture so the chart does not jump under the cursor.
    private int _dragIndex = -1;
    private int _dragHandleIndex = -1;
    private double _dragXStart;
    private double _dragXEnd;
    private double _dragMin;
    private double _dragMax;
    private readonly List<Point> _handlePoints = [];

    public SparklineView()
    {
        Cursor = Cursors.Arrow;
    }

    public event EventHandler<PreviewPointDragEventArgs>? PointDragged;

    public IReadOnlyList<double>? Values
    {
        get => (IReadOnlyList<double>?)GetValue(ValuesProperty);
        set => SetValue(ValuesProperty, value);
    }

    public IReadOnlyList<PreviewPointHandle>? Points
    {
        get => (IReadOnlyList<PreviewPointHandle>?)GetValue(PointsProperty);
        set => SetValue(PointsProperty, value);
    }

    public double XStart
    {
        get => (double)GetValue(XStartProperty);
        set => SetValue(XStartProperty, value);
    }

    public double XEnd
    {
        get => (double)GetValue(XEndProperty);
        set => SetValue(XEndProperty, value);
    }

    public double YMin
    {
        get => (double)GetValue(YMinProperty);
        set => SetValue(YMinProperty, value);
    }

    public double YMax
    {
        get => (double)GetValue(YMaxProperty);
        set => SetValue(YMaxProperty, value);
    }

    public string AxisCaption
    {
        get => (string)GetValue(AxisCaptionProperty);
        set => SetValue(AxisCaptionProperty, value);
    }

    public string EmptyText
    {
        get => (string)GetValue(EmptyTextProperty);
        set => SetValue(EmptyTextProperty, value);
    }

    protected override void OnRender(DrawingContext dc)
    {
        var width = ActualWidth;
        var height = ActualHeight;
        _handlePoints.Clear();
        _plot = Rect.Empty;
        if (width < 8 || height < 8)
            return;

        var data = Resource("DataBrush", Color.FromRgb(0x5A, 0xA9, 0xFF));
        var dim = Resource("DimBrush", Color.FromRgb(0x9A, 0x9A, 0x9A));
        var grid = Resource("BorderBrush", Color.FromRgb(0x3A, 0x3A, 0x3A));
        var panel = Resource("PanelAltBrush", Color.FromRgb(0x2A, 0x2A, 0x2A));

        dc.DrawRoundedRectangle(panel, null, new Rect(0, 0, width, height), 4, 4);

        var values = Values;
        if (values is null || values.Count < 2)
        {
            DrawText(dc, LanguageService.Translate(EmptyText), width / 2, height / 2, dim, 10, true);
            DrawAxisCaption(dc, dim, width, height);
            return;
        }

        var plotWidth = width - LeftGutter - RightGutter;
        var bottom = string.IsNullOrEmpty(AxisCaption) ? 8 : 18;
        var plotHeight = height - TopGutter - bottom;
        if (plotWidth < 8 || plotHeight < 8)
            return;

        var min = double.MaxValue;
        var max = double.MinValue;
        var fixedMin = YMin;
        var fixedMax = YMax;
        var fixedRange = fixedMax - fixedMin > 1e-9;
        if (fixedRange)
        {
            // The value window is supplied by the owner and must not rescale while editing.
            min = fixedMin;
            max = fixedMax;
        }
        else
        {
            foreach (var value in values)
            {
                if (!double.IsFinite(value))
                    continue;
                min = Math.Min(min, value);
                max = Math.Max(max, value);
            }
        }

        var points = Points;
        if (!fixedRange && points is not null)
        {
            foreach (var point in points)
            {
                if (!double.IsFinite(point.Value))
                    continue;
                min = Math.Min(min, point.Value);
                max = Math.Max(max, point.Value);
            }
        }

        if (!double.IsFinite(min) || !double.IsFinite(max))
            return;

        if (max - min < 1e-9)
        {
            max = min + 0.5;
            min -= 0.5;
        }
        else if (!fixedRange)
        {
            // Breathing room so the curve never sticks to the top or bottom edge.
            var padY = (max - min) * 0.12;
            max += padY;
            min -= padY;
        }

        _plot = new Rect(LeftGutter, TopGutter, plotWidth, plotHeight);
        _plotMin = min;
        _plotMax = max;

        double MapY(double value) => TopGutter + (1 - (value - min) / (max - min)) * plotHeight;
        double MapX(int index) => LeftGutter + plotWidth * index / (values.Count - 1);

        for (var i = 0; i <= 4; i++)
        {
            var y = TopGutter + plotHeight * i / 4;
            dc.DrawLine(new Pen(grid, 0.5), new Point(LeftGutter, y), new Point(LeftGutter + plotWidth, y));
        }
        for (var i = 0; i <= 2; i++)
        {
            var x = LeftGutter + plotWidth * i / 2;
            dc.DrawLine(new Pen(grid, 0.5), new Point(x, TopGutter), new Point(x, TopGutter + plotHeight));
        }

        DrawText(dc, FormatValue(max), LeftGutter - 4, TopGutter, dim, 9, false, true);
        DrawText(dc, FormatValue((max + min) / 2), LeftGutter - 4, TopGutter + plotHeight / 2, dim, 9, false, true);
        DrawText(dc, FormatValue(min), LeftGutter - 4, TopGutter + plotHeight, dim, 9, false, true);

        // Line only: a filled area read like a surface instead of a curve.
        var outline = new StreamGeometry();
        using (var ctx = outline.Open())
        {
            ctx.BeginFigure(new Point(MapX(0), MapY(values[0])), false, false);
            for (var i = 1; i < values.Count; i++)
                ctx.LineTo(new Point(MapX(i), MapY(values[i])), true, false);
        }
        outline.Freeze();
        var pen = new Pen(data, 1.6);
        pen.Freeze();
        dc.DrawGeometry(null, pen, outline);

        if (points is not null)
        {
            var dot = new SolidColorBrush(data.Color);
            dot.Freeze();
            var dotPen = new Pen(Resource("PanelAltBrush", Color.FromRgb(0x2A, 0x2A, 0x2A)), 1.2);
            dotPen.Freeze();

            var xStart = XStart;
            var xEnd = XEnd;
            var domain = xEnd - xStart;
            if (domain <= 1e-9)
            {
                // No beat domain supplied: fall back to the sample grid for the dots.
                foreach (var point in points)
                {
                    var index = (int)Math.Round(Math.Clamp(point.Beat, 0, 1) * (values.Count - 1));
                    index = Math.Clamp(index, 0, values.Count - 1);
                    var center = new Point(MapX(index), MapY(point.Value));
                    _handlePoints.Add(center);
                    dc.DrawEllipse(dot, dotPen, center, HandleRadius, HandleRadius);
                }
            }
            else
            {
                foreach (var point in points)
                {
                    var x = LeftGutter + (point.Beat - xStart) / domain * plotWidth;
                    var center = new Point(x, MapY(point.Value));
                    _handlePoints.Add(center);
                    dc.DrawEllipse(dot, dotPen, center, HandleRadius, HandleRadius);
                }
            }
        }

        DrawAxisCaption(dc, dim, width, height);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (Points is not { Count: > 0 } || _plot.IsEmpty || XEnd - XStart <= 1e-9)
            return;

        var position = e.GetPosition(this);
        var hit = HitTest(position);
        if (hit < 0)
            return;

        _dragIndex = hit;
        _dragHandleIndex = Points![hit].Index;
        _dragXStart = XStart;
        _dragXEnd = XEnd;
        _dragMin = _plotMin;
        _dragMax = _plotMax;
        CaptureMouse();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_dragIndex < 0)
        {
            Cursor = Points is { Count: > 0 } && !_plot.IsEmpty && HitTest(e.GetPosition(this)) >= 0
                ? Cursors.Hand
                : Cursors.Arrow;
            return;
        }

        var position = e.GetPosition(this);
        var beat = _dragXStart + Math.Clamp((position.X - LeftGutter) / _plot.Width, 0, 1)
            * (_dragXEnd - _dragXStart);
        var value = _dragMin + (1 - Math.Clamp((position.Y - _plot.Top) / _plot.Height, 0, 1))
            * (_dragMax - _dragMin);

        var handle = FindHandle(_dragHandleIndex);
        if (handle is null)
            return;
        PointDragged?.Invoke(this, new PreviewPointDragEventArgs(handle.Index, beat, value));
        e.Handled = true;
    }

    private PreviewPointHandle? FindHandle(int index)
    {
        if (Points is not { } points)
            return null;
        foreach (var point in points)
        {
            if (point.Index == index)
                return point;
        }
        return null;
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (_dragIndex < 0)
            return;

        _dragIndex = -1;
        ReleaseMouseCapture();
        InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        _dragIndex = -1;
    }

    /// <summary>Index into <see cref="Points"/> under the cursor, or -1.</summary>
    private int HitTest(Point position)
    {
        const double tolerance = 10;
        for (var i = 0; i < _handlePoints.Count; i++)
        {
            var delta = _handlePoints[i] - position;
            if (Math.Abs(delta.X) <= tolerance && Math.Abs(delta.Y) <= tolerance)
                return i;
        }
        return -1;
    }

    private void DrawAxisCaption(DrawingContext dc, SolidColorBrush dim, double width, double height)
    {
        var caption = AxisCaption;
        if (string.IsNullOrWhiteSpace(caption))
            return;

        DrawText(dc, LanguageService.Translate(caption), width / 2, height - 9, dim, 9.5, true);
    }

    private static string FormatValue(double value) =>
        Math.Abs(value) >= 100
            ? value.ToString("0", CultureInfo.InvariantCulture)
            : value.ToString("0.##", CultureInfo.InvariantCulture);

    private SolidColorBrush Resource(string key, Color fallback)
    {
        var brush = TryFindResource(key) as SolidColorBrush;
        var result = new SolidColorBrush(brush?.Color ?? fallback);
        result.Freeze();
        return result;
    }

    private void DrawText(DrawingContext dc, string text, double centerX, double centerY,
        SolidColorBrush brush, double size, bool centered, bool rightAligned = false)
    {
        var formatted = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface("Segoe UI"), size, brush, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        var x = centered ? centerX - formatted.Width / 2 : rightAligned ? centerX - formatted.Width : centerX;
        dc.DrawText(formatted, new Point(x, centerY - formatted.Height / 2));
    }
}
