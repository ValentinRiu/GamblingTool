using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;

namespace GamblingTool.App.Controls;

/// <summary>A point of the balance curve with its tooltip text.</summary>
public sealed record ChartPoint(double Value, string Label);

/// <summary>
/// Single-series step chart of a cycle's balance: one point per balance movement, evenly spaced, with a dashed
/// reference line at the cycle deposit. Hovering shows the nearest point and its label.
/// </summary>
public sealed class BalanceChart : Control
{
    public static readonly StyledProperty<IReadOnlyList<ChartPoint>?> PointsProperty =
        AvaloniaProperty.Register<BalanceChart, IReadOnlyList<ChartPoint>?>(nameof(Points));

    public static readonly StyledProperty<double> BaselineProperty =
        AvaloniaProperty.Register<BalanceChart, double>(nameof(Baseline), 100);

    // Dark-surface steps of the reference palette: series slot 1 (blue), recessive grid, text inks.
    private static readonly IBrush LineBrush = new SolidColorBrush(Color.Parse("#338ced"));
    private static readonly IBrush SurfaceBrush = new SolidColorBrush(Color.Parse("#191919"));
    private static readonly IBrush GridBrush = new SolidColorBrush(Color.Parse("#3a3a3a"));
    private static readonly IBrush MutedText = new SolidColorBrush(Color.Parse("#a0a0a0"));
    private static readonly IBrush Text = new SolidColorBrush(Color.Parse("#f0f0f0"));
    private static readonly IBrush TooltipBrush = new SolidColorBrush(Color.Parse("#2b2b2b"));
    private static readonly Typeface Font = new("Inter");
    private const double LeftAxis = 52, TopPad = 8, BottomPad = 8, RightPad = 8;

    private int? _hover;

    static BalanceChart()
    {
        AffectsRender<BalanceChart>(PointsProperty, BaselineProperty);
    }

    public IReadOnlyList<ChartPoint>? Points
    {
        get => GetValue(PointsProperty);
        set => SetValue(PointsProperty, value);
    }

    public double Baseline
    {
        get => GetValue(BaselineProperty);
        set => SetValue(BaselineProperty, value);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var points = Points;
        if (points is null || points.Count == 0)
        {
            return;
        }

        var x = e.GetPosition(this).X;
        var index = (int)Math.Round((x - LeftAxis) / Step(points.Count));
        var clamped = Math.Clamp(index, 0, points.Count - 1);
        if (clamped != _hover)
        {
            _hover = clamped;
            InvalidateVisual();
        }
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        _hover = null;
        InvalidateVisual();
    }

    private double PlotWidth => Math.Max(1, Bounds.Width - LeftAxis - RightPad);

    private double PlotHeight => Math.Max(1, Bounds.Height - TopPad - BottomPad);

    private double Step(int count) => count <= 1 ? PlotWidth : PlotWidth / (count - 1);

    public override void Render(DrawingContext context)
    {
        // Transparent fill so the whole area receives pointer events.
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));

        var points = Points;
        if (points is null || points.Count == 0)
        {
            return;
        }

        var max = Math.Max(Baseline, points.Max(p => p.Value)) * 1.08;
        const double min = 0;
        double Y(double v) => TopPad + PlotHeight * (1 - (v - min) / (max - min));
        double X(int i) => LeftAxis + (points.Count == 1 ? 0 : i * Step(points.Count));

        // Recessive grid: zero line and dashed deposit reference, labelled on the axis.
        context.DrawLine(new Pen(GridBrush, 1), new Point(LeftAxis, Y(0)), new Point(LeftAxis + PlotWidth, Y(0)));
        context.DrawLine(new Pen(GridBrush, 1, new DashStyle([4, 4], 0)),
            new Point(LeftAxis, Y(Baseline)), new Point(LeftAxis + PlotWidth, Y(Baseline)));
        DrawAxisLabel(context, 0, Y(0));
        DrawAxisLabel(context, Baseline, Y(Baseline));
        var peak = points.Max(p => p.Value);
        if (Y(Baseline) - Y(peak) > 16)
        {
            DrawAxisLabel(context, peak, Y(peak));
        }

        // Step line: the balance holds until the next movement.
        var geometry = new StreamGeometry();
        using (var g = geometry.Open())
        {
            g.BeginFigure(new Point(X(0), Y(points[0].Value)), false);
            for (var i = 1; i < points.Count; i++)
            {
                g.LineTo(new Point(X(i), Y(points[i - 1].Value)));
                g.LineTo(new Point(X(i), Y(points[i].Value)));
            }
            if (points.Count == 1)
            {
                g.LineTo(new Point(LeftAxis + PlotWidth, Y(points[0].Value)));
            }
            g.EndFigure(false);
        }
        context.DrawGeometry(null, new Pen(LineBrush, 2, lineJoin: PenLineJoin.Round, lineCap: PenLineCap.Round),
            geometry);

        // End marker, and the hovered point with its tooltip.
        DrawMarker(context, new Point(X(points.Count - 1), Y(points[^1].Value)));
        if (_hover is { } h && h < points.Count)
        {
            var at = new Point(X(h), Y(points[h].Value));
            context.DrawLine(new Pen(GridBrush, 1), new Point(at.X, TopPad), new Point(at.X, TopPad + PlotHeight));
            DrawMarker(context, at);
            DrawTooltip(context, points[h].Label, at);
        }
    }

    private static void DrawMarker(DrawingContext context, Point at)
    {
        context.DrawEllipse(LineBrush, new Pen(SurfaceBrush, 2), at, 4.5, 4.5);
    }

    private void DrawAxisLabel(DrawingContext context, double value, double y)
    {
        var text = new FormattedText(value.ToString("#,##0", CultureInfo.GetCultureInfo("fr-FR")) + " €",
            CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Font, 11, MutedText);
        context.DrawText(text, new Point(LeftAxis - 6 - text.Width, y - text.Height / 2));
    }

    private void DrawTooltip(DrawingContext context, string label, Point at)
    {
        var text = new FormattedText(label, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Font, 12, Text);
        var width = text.Width + 16;
        var height = text.Height + 10;
        var x = Math.Clamp(at.X - width / 2, LeftAxis, Math.Max(LeftAxis, Bounds.Width - width - RightPad));
        var y = at.Y - height - 10 < 0 ? at.Y + 10 : at.Y - height - 10;
        context.DrawRectangle(TooltipBrush, new Pen(GridBrush, 1), new Rect(x, y, width, height), 4, 4);
        context.DrawText(text, new Point(x + 8, y + 5));
    }
}
