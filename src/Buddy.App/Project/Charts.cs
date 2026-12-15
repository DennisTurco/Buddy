using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace Buddy.App.Project;

/// <summary>A line or a polygon of a chart: its name in the legend, its colour and one value per point (null: no value).</summary>
public sealed record ChartSeries(string Name, Color Color, IReadOnlyList<double?> Values, bool Dashed = false);

/// <summary>A row of a <see cref="BarChart"/>; <paramref name="Note"/> is written in place of a missing value ("n.d." by default).</summary>
public sealed record BarRow(string Label, double? Value, double? Change = null, string? Note = null);

/// <summary>A stacked part of a column: its value and colour.</summary>
public sealed record ColumnPart(double Value, Color Color);

/// <summary>Shared drawing helpers: the theme's ink for text and grid, the text itself.</summary>
public abstract class ChartBase : Control
{
    protected static readonly CultureInfo Italian = CultureInfo.GetCultureInfo("it-IT");

    protected IBrush Brush(string key, IBrush fallback) =>
        this.TryFindResource(key, ActualThemeVariant, out var value) && value is IBrush brush ? brush : fallback;

    protected IBrush Ink => Brush("Ink", Brushes.Gray);

    protected IBrush Muted => Brush("Muted", Brushes.Gray);

    protected Pen GridPen => new(Brush("Divider", new SolidColorBrush(Colors.Gray, 0.2)), 1);

    protected FormattedText Text(string text, double size, IBrush brush, bool bold = false) =>
        new(text, Italian, FlowDirection.LeftToRight,
            new Typeface(FontFamily.Default, FontStyle.Normal, bold ? FontWeight.SemiBold : FontWeight.Normal), size, brush);

    protected static Pen LinePen(Color color, double thickness, bool dashed = false) =>
        new(new SolidColorBrush(color), thickness, dashed ? new DashStyle([3, 3], 0) : null, PenLineCap.Round, PenLineJoin.Round);

    protected static string Format(double value) => value.ToString(value % 1 == 0 ? "0" : "0.0", Italian);
}

/// <summary>
/// A spider chart: one axis per aspect, from 0 in the middle to <see cref="Max"/> on the edge, a ring every two points.
/// The first series is filled; the others (a previous report) are only outlined. A missing value breaks the outline.
/// </summary>
public sealed class RadarChart : ChartBase
{
    public required IReadOnlyList<string> Axes { get; init; }

    public required IReadOnlyList<ChartSeries> Series { get; init; }

    /// <summary>What is written next to an axis whose value is missing in the first series ("n.d." when null).</summary>
    public IReadOnlyList<string?>? Notes { get; init; }

    public double Max { get; init; } = 10;

    public RadarChart() => Height = 300;

    public override void Render(DrawingContext context)
    {
        var n = Axes.Count;
        if (n < 3 || Bounds.Width <= 0)
        {
            return;
        }

        var center = new Point(Bounds.Width / 2, Bounds.Height / 2);
        var radius = Math.Max(20, Math.Min(Bounds.Width / 2 - 78, Bounds.Height / 2 - 26));
        Point At(int axis, double value)
        {
            var angle = -Math.PI / 2 + 2 * Math.PI * axis / n;
            var r = radius * Math.Clamp(value / Max, 0, 1);
            return new Point(center.X + r * Math.Cos(angle), center.Y + r * Math.Sin(angle));
        }

        // Rings and spokes.
        for (var ring = 2; ring <= Max; ring += 2)
        {
            var geometry = new StreamGeometry();
            using (var g = geometry.Open())
            {
                g.BeginFigure(At(0, ring), false);
                for (var i = 1; i < n; i++)
                {
                    g.LineTo(At(i, ring));
                }

                g.EndFigure(true);
            }

            context.DrawGeometry(null, GridPen, geometry);
        }

        for (var i = 0; i < n; i++)
        {
            context.DrawLine(GridPen, center, At(i, Max));
            var missing = Series.Count > 0 && (i >= Series[0].Values.Count || Series[0].Values[i] is null);
            var label = Text(missing ? $"{Axes[i]} ({(Notes is { } notes && i < notes.Count ? notes[i] : null) ?? "n.d."})" : Axes[i], 11, Muted);
            var tip = At(i, Max + 0.9);
            var x = tip.X < center.X - 4 ? tip.X - label.Width : tip.X > center.X + 4 ? tip.X : tip.X - label.Width / 2;
            var y = tip.Y < center.Y - 4 ? tip.Y - label.Height : tip.Y > center.Y + 4 ? tip.Y : tip.Y - label.Height / 2;
            context.DrawText(label, new Point(x, y));
        }

        // The previous ones under, the current one on top.
        for (var s = Series.Count - 1; s >= 0; s--)
        {
            var series = Series[s];
            var points = Enumerable.Range(0, n).Select(i => i < series.Values.Count && series.Values[i] is { } v ? At(i, v) : (Point?)null).ToList();
            // A closed shape over the axes that have a value (a missing one is skipped, not drawn as zero).
            var pen = LinePen(series.Color, s == 0 ? 2 : 1.5, series.Dashed);
            var known = points.OfType<Point>().ToList();
            if (known.Count >= 3)
            {
                var geometry = new StreamGeometry();
                using (var g = geometry.Open())
                {
                    g.BeginFigure(known[0], s == 0);
                    foreach (var p in known.Skip(1))
                    {
                        g.LineTo(p);
                    }

                    g.EndFigure(true);
                }

                context.DrawGeometry(s == 0 ? new SolidColorBrush(series.Color, 0.22) : null, pen, geometry);
            }
            else if (known.Count == 2)
            {
                context.DrawLine(pen, known[0], known[1]);
            }

            if (s == 0)
            {
                var dot = new SolidColorBrush(series.Color);
                for (var i = 0; i < n; i++)
                {
                    if (points[i] is { } p)
                    {
                        context.DrawEllipse(dot, null, p, 3.5, 3.5);
                    }
                }
            }
        }
    }
}

/// <summary>Lines over time: one point per label on the x axis, the y axis from <see cref="Min"/> to <see cref="Max"/>.</summary>
public sealed class LineChart : ChartBase
{
    public required IReadOnlyList<string> Labels { get; init; }

    public required IReadOnlyList<ChartSeries> Series { get; init; }

    public double Min { get; init; }

    public double Max { get; init; } = 10;

    /// <summary>Distance between the grid's lines (and their labels).</summary>
    public double Step { get; init; } = 2;

    public LineChart() => Height = 190;

    public override void Render(DrawingContext context)
    {
        if (Labels.Count == 0 || Bounds.Width <= 0 || Max <= Min)
        {
            return;
        }

        const double left = 28, right = 14, top = 10, bottom = 22;
        var width = Bounds.Width - left - right;
        var height = Bounds.Height - top - bottom;
        double X(int i) => left + (Labels.Count == 1 ? width / 2 : width * i / (Labels.Count - 1));
        double Y(double v) => top + height * (1 - (Math.Clamp(v, Min, Max) - Min) / (Max - Min));

        for (var v = Min; v <= Max + 0.001; v += Step)
        {
            context.DrawLine(GridPen, new Point(left, Y(v)), new Point(left + width, Y(v)));
            var label = Text(Format(v), 10, Muted);
            context.DrawText(label, new Point(left - 6 - label.Width, Y(v) - label.Height / 2));
        }

        // At most about one label every 44 pixels, the last one always.
        var every = Math.Max(1, (int)Math.Ceiling(Labels.Count * 44 / Math.Max(1, width)));
        for (var i = 0; i < Labels.Count; i++)
        {
            if (i % every == 0 || i == Labels.Count - 1)
            {
                var label = Text(Labels[i], 10, Muted);
                context.DrawText(label, new Point(Math.Clamp(X(i) - label.Width / 2, 0, Bounds.Width - label.Width), top + height + 6));
            }
        }

        for (var s = Series.Count - 1; s >= 0; s--)
        {
            var series = Series[s];
            var pen = LinePen(series.Color, s == 0 ? 2.4 : 1.6, series.Dashed);
            var dot = new SolidColorBrush(series.Color);
            Point? previous = null;
            for (var i = 0; i < Labels.Count && i < series.Values.Count; i++)
            {
                if (series.Values[i] is not { } v)
                {
                    previous = null; // a gap, not a line through nothing
                    continue;
                }

                var point = new Point(X(i), Y(v));
                if (previous is { } p)
                {
                    context.DrawLine(pen, p, point);
                }

                context.DrawEllipse(dot, null, point, s == 0 ? 3.2 : 2.4, s == 0 ? 3.2 : 2.4);
                previous = point;
            }

            // The first series' last value, written next to its point.
            if (s == 0 && series.Values.Select((v, i) => (v, i)).LastOrDefault(x => x.v is not null) is { v: { } last } at)
            {
                var label = Text(Format(last), 10, Ink, bold: true);
                context.DrawText(label, new Point(Math.Min(X(at.i) + 5, Bounds.Width - label.Width), Y(last) - label.Height - 2));
            }
        }
    }
}

/// <summary>
/// One horizontal bar per row, from 0 to <see cref="Max"/>: the label on the left, the value and how it moved on the
/// right. A row without a value shows only its empty track and "n.d.".
/// </summary>
public sealed class BarChart : ChartBase
{
    public required IReadOnlyList<BarRow> Rows { get; init; }

    public double Max { get; init; } = 10;

    public Color Color { get; init; } = Color.Parse("#B99BF5");

    /// <summary>Written after each value (" $").</summary>
    public string Unit { get; init; } = "";

    private const double RowHeight = 24;

    protected override Size MeasureOverride(Size availableSize) =>
        new(double.IsInfinity(availableSize.Width) ? 300 : availableSize.Width, Rows.Count * RowHeight + 4);

    public override void Render(DrawingContext context)
    {
        if (Rows.Count == 0 || Bounds.Width <= 0)
        {
            return;
        }

        var labels = Rows.Select(r => Text(r.Label, 11, Muted)).ToList();
        var labelWidth = Math.Min(Bounds.Width * 0.42, labels.Max(l => l.Width) + 10);
        var notes = Rows.Select(r => r.Value is null ? Text(r.Note ?? "n.d.", 10, Muted) : null).ToList();
        var valueWidth = Math.Max(54 + Unit.Length * 6, notes.Max(n => n?.Width ?? 0) + 12);
        var track = Math.Max(20, Bounds.Width - labelWidth - valueWidth);
        var trackBrush = Brush("Divider", new SolidColorBrush(Colors.Gray, 0.2));
        var fill = new SolidColorBrush(Color);
        var up = new SolidColorBrush(Color.Parse("#5FBF77"));
        var down = new SolidColorBrush(Color.Parse("#E8857A"));
        for (var i = 0; i < Rows.Count; i++)
        {
            var (_, value, change, _) = Rows[i];
            var middle = i * RowHeight + RowHeight / 2;
            context.DrawText(labels[i], new Point(0, middle - labels[i].Height / 2));
            var bar = new Rect(labelWidth, middle - 5, track, 10);
            context.DrawRectangle(trackBrush, null, bar, 5, 5);
            if (value is { } v && v > 0)
            {
                context.DrawRectangle(fill, null, bar.WithWidth(track * Math.Clamp(v / Max, 0, 1)), 5, 5);
            }

            var number = notes[i] ?? Text(Format(value!.Value) + Unit, 11, Ink, bold: true);
            var x = labelWidth + track + 8;
            context.DrawText(number, new Point(x, middle - number.Height / 2));
            if (change is { } c && c != 0)
            {
                var arrow = Text(c > 0 ? $"↑{Format(c)}" : $"↓{Format(-c)}", 10, c > 0 ? up : down, bold: true);
                context.DrawText(arrow, new Point(x + number.Width + 4, middle - arrow.Height / 2));
            }
        }
    }
}

/// <summary>
/// Columns, each a stack of parts, with its total on top and its label under. Many columns (a month of days): only
/// every <see cref="LabelEvery"/>-th label, totals off (<see cref="ShowTotals"/>), and a dashed line at
/// <see cref="Average"/> when set. <see cref="Highlight"/> draws one column's labels in the ink (today).
/// </summary>
public sealed class ColumnChart : ChartBase
{
    public required IReadOnlyList<string> Labels { get; init; }

    public required IReadOnlyList<IReadOnlyList<ColumnPart>> Columns { get; init; }

    public int LabelEvery { get; init; } = 1;

    public bool ShowTotals { get; init; } = true;

    /// <summary>Written after the totals and the average ("$", " giorni").</summary>
    public string Unit { get; init; } = "";

    public double? Average { get; init; }

    public int? Highlight { get; init; }

    public ColumnChart() => Height = 170;

    private string Value(double value) => Unit == "$" ? value.ToString(value >= 10 ? "0" : "0.0", Italian) + " $" : Format(value) + Unit;

    public override void Render(DrawingContext context)
    {
        if (Labels.Count == 0 || Bounds.Width <= 0)
        {
            return;
        }

        const double top = 16, bottom = 22;
        var height = Bounds.Height - top - bottom;
        var max = Math.Max(Unit == "$" ? 0.01 : 1, Columns.Count == 0 ? 0 : Columns.Max(c => c.Sum(p => p.Value)));
        var slot = Bounds.Width / Labels.Count;
        var barWidth = Math.Max(2, Math.Min(34, slot * (Labels.Count > 20 ? 0.7 : 0.6)));
        context.DrawLine(GridPen, new Point(0, top + height), new Point(Bounds.Width, top + height));
        for (var i = 0; i < Labels.Count; i++)
        {
            var x = slot * i + (slot - barWidth) / 2;
            var y = top + height;
            var total = 0.0;
            foreach (var part in i < Columns.Count ? Columns[i] : [])
            {
                if (part.Value <= 0)
                {
                    continue;
                }

                var h = Math.Max(1.5, height * part.Value / max);
                context.DrawRectangle(new SolidColorBrush(part.Color), null, new Rect(x, y - h, barWidth, h), Math.Min(3, barWidth / 3), Math.Min(3, barWidth / 3));
                y -= h;
                total += part.Value;
            }

            if (ShowTotals && total > 0)
            {
                var value = Text(Value(total), 10, Ink, bold: true);
                context.DrawText(value, new Point(x + (barWidth - value.Width) / 2, y - value.Height - 1));
            }

            if (i % Math.Max(1, LabelEvery) == 0 || i == Highlight)
            {
                var label = Text(Labels[i], 10, i == Highlight ? Ink : Muted, bold: i == Highlight);
                var lx = Math.Clamp(slot * i + (slot - label.Width) / 2, 0, Math.Max(0, Bounds.Width - label.Width));
                context.DrawText(label, new Point(lx, top + height + 5));
            }
        }

        if (Average is > 0 and var average)
        {
            var ay = top + height - height * average / max;
            var pen = new Pen(Muted, 1, new DashStyle([4, 3], 0));
            context.DrawLine(pen, new Point(0, ay), new Point(Bounds.Width, ay));
            var label = Text("media " + Value(average), 10, Muted);
            context.DrawText(label, new Point(Bounds.Width - label.Width, ay - label.Height - 1));
        }
    }
}

/// <summary>A point of a <see cref="ScatterChart"/>.</summary>
public sealed record ScatterPoint(double X, double Y, Color Color);

/// <summary>
/// Points on two axes from 0, with the axis names, a few round ticks, and an optional reference line through the
/// origin (y = <see cref="ReferenceSlope"/> × x) named <see cref="ReferenceLabel"/>: above it took longer than that.
/// </summary>
public sealed class ScatterChart : ChartBase
{
    public required IReadOnlyList<ScatterPoint> Points { get; init; }

    public string XLabel { get; init; } = "";

    public string YLabel { get; init; } = "";

    public double? ReferenceSlope { get; init; }

    public string ReferenceLabel { get; init; } = "";

    public ScatterChart() => Height = 230;

    /// <summary>1, 2, 5, 10, 20, 50… just above <paramref name="value"/>.</summary>
    private static double Nice(double value)
    {
        var power = Math.Pow(10, Math.Floor(Math.Log10(Math.Max(value, 1e-9))));
        foreach (var step in new[] { 1, 2, 5, 10 })
        {
            if (step * power >= value)
            {
                return step * power;
            }
        }

        return 10 * power;
    }

    public override void Render(DrawingContext context)
    {
        if (Points.Count == 0 || Bounds.Width <= 0)
        {
            return;
        }

        const double left = 34, bottom = 30, top = 8, right = 8;
        var width = Bounds.Width - left - right;
        var height = Bounds.Height - top - bottom;
        var maxX = Nice(Points.Max(p => p.X) * 1.05);
        var maxY = Nice(Math.Max(Points.Max(p => p.Y), ReferenceSlope is { } s ? Math.Min(maxX * s, Points.Max(p => p.Y) * 1.5) : 0) * 1.05);
        Point At(double x, double y) => new(left + width * x / maxX, top + height - height * y / maxY);

        for (var i = 0; i <= 4; i++)
        {
            var gy = top + height * i / 4;
            context.DrawLine(GridPen, new Point(left, gy), new Point(left + width, gy));
            var yt = Text(Format(maxY * (4 - i) / 4), 10, Muted);
            context.DrawText(yt, new Point(left - yt.Width - 5, gy - yt.Height / 2));
            var xt = Text(Format(maxX * i / 4), 10, Muted);
            context.DrawText(xt, new Point(Math.Clamp(left + width * i / 4 - xt.Width / 2, 0, Bounds.Width - xt.Width), top + height + 4));
        }

        var xLabel = Text(XLabel, 10, Muted);
        context.DrawText(xLabel, new Point(left + width - xLabel.Width, top + height + 16));
        var yLabel = Text(YLabel, 10, Muted);
        context.DrawText(yLabel, new Point(left + 4, top));

        if (ReferenceSlope is { } slope)
        {
            var end = Math.Min(maxX, maxY / slope);
            var pen = new Pen(Muted, 1, new DashStyle([4, 3], 0));
            context.DrawLine(pen, At(0, 0), At(end, end * slope));
            var label = Text(ReferenceLabel, 10, Muted);
            var tip = At(end, end * slope);
            context.DrawText(label, new Point(Math.Min(tip.X + 4, Bounds.Width - label.Width), Math.Max(top, tip.Y - label.Height)));
        }

        foreach (var point in Points)
        {
            var at = At(point.X, point.Y);
            var color = point.Color;
            context.DrawEllipse(new SolidColorBrush(Color.FromArgb(90, color.R, color.G, color.B)), new Pen(new SolidColorBrush(color), 1.5), at, 5, 5);
        }
    }
}

/// <summary>
/// The open risks in a 3×3 grid: impact across, probability up; each cell coloured by how bad it is (green, yellow,
/// red) and stronger the more risks sit in it, with their number.
/// </summary>
public sealed class RiskMatrixChart : ChartBase
{
    /// <summary>[probability 0-2, impact 0-2] → how many risks.</summary>
    public required int[,] Cells { get; init; }

    public RiskMatrixChart() => Height = 190;

    private static readonly Color Green = Color.Parse("#7BC47F");
    private static readonly Color Yellow = Color.Parse("#E0B05C");
    private static readonly Color Red = Color.Parse("#E8857A");

    public override void Render(DrawingContext context)
    {
        if (Bounds.Width <= 0)
        {
            return;
        }

        string[] probabilities = ["bassa", "media", "alta"];
        string[] impacts = ["basso", "medio", "alto"];
        var labels = probabilities.Select(p => Text(p, 10, Muted)).ToList();
        var left = labels.Max(l => l.Width) + 8;
        const double bottom = 34, gap = 4;
        var cell = new Size((Bounds.Width - left - gap * 2) / 3, (Bounds.Height - bottom - gap * 2) / 3);
        for (var p = 0; p < 3; p++)
        {
            var y = (2 - p) * (cell.Height + gap);
            context.DrawText(labels[p], new Point(0, y + (cell.Height - labels[p].Height) / 2));
            for (var i = 0; i < 3; i++)
            {
                var x = left + i * (cell.Width + gap);
                var score = (p + 1) * (i + 1);
                var color = score >= 6 ? Red : score >= 3 ? Yellow : Green;
                var count = Cells[p, i];
                var rect = new Rect(x, y, cell.Width, cell.Height);
                context.DrawRectangle(new SolidColorBrush(color, count == 0 ? 0.14 : Math.Min(1, 0.45 + count * 0.18)), null, rect, 6, 6);
                if (count > 0)
                {
                    var number = Text(count.ToString(Italian), 15, Brushes.White, bold: true);
                    context.DrawText(number, new Point(x + (cell.Width - number.Width) / 2, y + (cell.Height - number.Height) / 2));
                }
            }
        }

        for (var i = 0; i < 3; i++)
        {
            var label = Text(impacts[i], 10, Muted);
            context.DrawText(label, new Point(left + i * (cell.Width + gap) + (cell.Width - label.Width) / 2, 3 * (cell.Height + gap) + 2));
        }

        var axis = Text("probabilità ↑ · impatto →", 10, Muted);
        context.DrawText(axis, new Point(left + (Bounds.Width - left - axis.Width) / 2, Bounds.Height - axis.Height));
    }
}

/// <summary>The panels that hold the charts on a page: a title, an optional line under it, the chart and its legend.</summary>
public static class ChartPanels
{
    /// <param name="wide">As wide as two cards (a month of days); one card's width on a narrow window.</param>
    public static Control Panel(string title, string? subtitle, Control chart, IEnumerable<(string Name, Color Color, bool Dashed)>? legend = null,
        bool wide = false)
    {
        var stack = new StackPanel { Spacing = 6 };
        stack.Children.Add(new TextBlock { Text = title, FontWeight = FontWeight.SemiBold, FontSize = TextSize.Base, TextWrapping = TextWrapping.Wrap });
        if (!string.IsNullOrWhiteSpace(subtitle))
        {
            var line = new TextBlock { Text = subtitle, FontSize = TextSize.Small, TextWrapping = TextWrapping.Wrap };
            line.Classes.Add("muted");
            stack.Children.Add(line);
        }

        stack.Children.Add(chart);
        if (legend is not null)
        {
            var keys = new WrapPanel();
            foreach (var (name, color, dashed) in legend)
            {
                var key = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Margin = new Thickness(0, 0, 12, 2) };
                key.Children.Add(new Border
                {
                    Width = 10, Height = dashed ? 2 : 10, CornerRadius = new CornerRadius(2), VerticalAlignment = VerticalAlignment.Center,
                    Background = new SolidColorBrush(color, dashed ? 0.7 : 1),
                });
                var text = new TextBlock { Text = name, FontSize = TextSize.Small };
                text.Classes.Add("muted");
                key.Children.Add(text);
                keys.Children.Add(key);
            }

            stack.Children.Add(keys);
        }

        var panel = new Border { Child = stack, Margin = new Thickness(0, 0, 12, 12) };
        panel.Classes.Add("panel");
        panel.Bind(Layoutable.WidthProperty, panel.GetResourceObservable(wide ? "PageWideWidth" : "PageCardWidth"));
        return panel;
    }

    /// <summary>A bar split in two by the ratio of <paramref name="good"/> to <paramref name="bad"/>, with the numbers.</summary>
    public static Control Ratio(int good, int bad, Color goodColor, Color badColor)
    {
        var grid = new Grid { Height = 14, ColumnDefinitions = new ColumnDefinitions($"{Math.Max(good, 0.001)}*,{Math.Max(bad, 0.001)}*"), Margin = new Thickness(0, 6, 0, 2) };
        var left = new Border { Background = new SolidColorBrush(goodColor), CornerRadius = new CornerRadius(4, bad == 0 ? 4 : 0, bad == 0 ? 4 : 0, 4) };
        var right = new Border { Background = new SolidColorBrush(badColor), CornerRadius = new CornerRadius(good == 0 ? 4 : 0, 4, 4, good == 0 ? 4 : 0) };
        Grid.SetColumn(right, 1);
        grid.Children.Add(left);
        grid.Children.Add(right);
        return grid;
    }

    /// <summary>One bar split in parts by their values (zero parts left out), rounded at the ends.</summary>
    public static Control Segments(IReadOnlyList<(double Value, Color Color)> parts)
    {
        var shown = parts.Where(p => p.Value > 0).ToList();
        var grid = new Grid { Height = 14, Margin = new Thickness(0, 6, 0, 2), ColumnDefinitions = [] };
        for (var i = 0; i < shown.Count; i++)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition(shown[i].Value, GridUnitType.Star));
            var part = new Border
            {
                Background = new SolidColorBrush(shown[i].Color),
                Margin = new Thickness(0, 0, i < shown.Count - 1 ? 2 : 0, 0),
                CornerRadius = new CornerRadius(i == 0 ? 5 : 0, i == shown.Count - 1 ? 5 : 0, i == shown.Count - 1 ? 5 : 0, i == 0 ? 5 : 0),
            };
            Grid.SetColumn(part, i);
            grid.Children.Add(part);
        }

        return grid;
    }
}
