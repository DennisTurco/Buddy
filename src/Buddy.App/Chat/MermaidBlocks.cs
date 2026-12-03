using System.Net;
using System.Security.Cryptography;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using Buddy.Core.Text;

namespace Buddy.App.Chat;

/// <summary>
/// ```mermaid blocks of a rendered markdown drawn as diagrams: flowcharts and sequence diagrams are laid out here,
/// natively (the window has no browser inside), with a switch back to the code. Every mermaid block, whatever its
/// type, can also be opened in the default browser, where Mermaid itself draws it.
/// </summary>
internal static class MermaidBlocks
{
    private const double Gap = 32;
    private const double RankGap = 48;
    private const double Margin = 8;
    private const double LabelMaxWidth = 200;

    public static bool IsMermaid(string? language) =>
        string.Equals(language?.Trim(), "mermaid", StringComparison.OrdinalIgnoreCase);

    /// <summary>The block's new content: the diagram with a switch to the code, or the code alone when it cannot be drawn here.</summary>
    public static Control Build(string code, Func<Control[], Control> codeView)
    {
        Button Browser()
        {
            var browser = HeaderButton("IconExternal", "Apri nel browser", "Apri il diagramma nel browser (disegnato da Mermaid)");
            browser.Click += (_, _) => OpenInBrowser(code);
            return browser;
        }

        Control? diagram = null;
        try
        {
            diagram = Mermaid.Parse(code) switch
            {
                MermaidFlowchart chart => Flowchart(chart),
                MermaidSequence sequence => Sequence(sequence),
                _ => null,
            };
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or KeyNotFoundException or IndexOutOfRangeException)
        {
            diagram = null; // a diagram this reader gets wrong: the code is still there, and the browser draws it
        }

        if (diagram is null)
        {
            return codeView([Browser()]);
        }

        // Each view has its own buttons (a control has one parent); each is built once and kept.
        var host = new ContentControl();
        Control? diagramShown = null;
        Control? codeShown = null;
        void ShowDiagram()
        {
            var toCode = HeaderButton("IconFile", "Codice", "Mostra il codice del diagramma");
            toCode.Click += (_, _) => ShowCode();
            host.Content = diagramShown ??= DiagramView(diagram, toCode, Browser());
        }

        void ShowCode()
        {
            var toDiagram = HeaderButton("IconGraph", "Diagramma", "Mostra il diagramma");
            toDiagram.Click += (_, _) => ShowDiagram();
            host.Content = codeShown ??= codeView([toDiagram, Browser()]);
        }

        ShowDiagram();
        return host;
    }

    private static Control DiagramView(Control diagram, Button toCode, Button browser)
    {
        var header = new DockPanel { Opacity = 0.8 };
        DockPanel.SetDock(browser, Dock.Right);
        DockPanel.SetDock(toCode, Dock.Right);
        header.Children.Add(browser);
        header.Children.Add(toCode);
        header.Children.Add(new TextBlock
        {
            Text = "diagramma",
            FontSize = TextSize.Caption,
            Opacity = 0.7,
            VerticalAlignment = VerticalAlignment.Center,
        });
        header.Children[^1].Bind(TextBlock.ForegroundProperty, header.GetResourceObservable("Muted"));

        var headerFrame = new Border
        {
            Child = header,
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(0, 0, 0, 4),
            Margin = new Thickness(0, 0, 0, 6),
        };
        headerFrame.Bind(Border.BorderBrushProperty, headerFrame.GetResourceObservable("Divider"));

        var panel = new DockPanel();
        DockPanel.SetDock(headerFrame, Dock.Top);
        panel.Children.Add(headerFrame);
        panel.Children.Add(new ScrollViewer
        {
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            Content = diagram,
        });
        return panel;
    }

    private static Button HeaderButton(string icon, string text, string tip)
    {
        var button = new Button
        {
            Content = Icons.Of(icon, text, 12),
            FontSize = TextSize.Caption,
            Padding = new Thickness(6, 0),
            MinHeight = 0,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand),
            [ToolTip.TipProperty] = tip,
        };
        button.Bind(Button.ForegroundProperty, button.GetResourceObservable("Muted"));
        return button;
    }

    /// <summary>
    /// A page next to the temporary files with the diagram and Mermaid from its CDN: only the library is downloaded,
    /// the diagram itself stays on this computer.
    /// </summary>
    internal static string BrowserPage(string code) =>
        $$"""
        <!doctype html>
        <html lang="it">
        <head>
        <meta charset="utf-8">
        <meta name="viewport" content="width=device-width, initial-scale=1">
        <title>Diagramma</title>
        <style>
          body { margin: 24px; font-family: system-ui, sans-serif; background: #fffdf7; color: #241f36; }
          @media (prefers-color-scheme: dark) { body { background: #1c1a24; color: #ece8f5; } }
          pre.mermaid { display: flex; justify-content: center; }
        </style>
        </head>
        <body>
        <pre class="mermaid">
        {{WebUtility.HtmlEncode(code)}}
        </pre>
        <script type="module">
          import mermaid from 'https://cdn.jsdelivr.net/npm/mermaid@11.4.1/dist/mermaid.esm.min.mjs';
          const dark = window.matchMedia('(prefers-color-scheme: dark)').matches;
          mermaid.initialize({ startOnLoad: true, theme: dark ? 'dark' : 'default', securityLevel: 'strict' });
        </script>
        </body>
        </html>
        """;

    private static void OpenInBrowser(string code)
    {
        try
        {
            var folder = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "buddy-mermaid");
            Directory.CreateDirectory(folder);
            var name = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(code)))[..16].ToLowerInvariant();
            var file = System.IO.Path.Combine(folder, name + ".html");
            File.WriteAllText(file, BrowserPage(code), Encoding.UTF8);
            Shell.Open(file);
        }
        catch (IOException)
        {
            // nothing to open: the code is still in the note
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    // ===================================================================== drawing helpers

    private static TextBlock Text(string text, double size, double maxWidth = LabelMaxWidth, FontWeight weight = FontWeight.Normal)
    {
        var block = new TextBlock
        {
            Text = text,
            FontSize = size,
            FontWeight = weight,
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
            MaxWidth = maxWidth,
        };
        block.Bind(TextBlock.ForegroundProperty, block.GetResourceObservable("Ink"));
        block.Measure(Size.Infinity);
        return block;
    }

    private static void Place(Canvas canvas, Control control, double x, double y)
    {
        Canvas.SetLeft(control, x);
        Canvas.SetTop(control, y);
        canvas.Children.Add(control);
    }

    private static Polyline Line(IReadOnlyList<Point> points, MermaidLine kind = MermaidLine.Solid, bool dashed = false)
    {
        var line = new Polyline
        {
            Points = points.ToList(),
            StrokeThickness = kind == MermaidLine.Thick ? 2.5 : 1.3,
            StrokeLineCap = PenLineCap.Round,
            StrokeJoin = PenLineJoin.Round,
        };
        if (kind == MermaidLine.Dotted || dashed)
        {
            line.StrokeDashArray = [3, 3];
        }

        line.Bind(Shape.StrokeProperty, line.GetResourceObservable("Muted"));
        return line;
    }

    /// <summary>A filled arrowhead at <paramref name="tip"/>, pointing away from <paramref name="from"/>.</summary>
    private static Polygon ArrowHead(Point from, Point tip, double size = 8)
    {
        var dx = tip.X - from.X;
        var dy = tip.Y - from.Y;
        var length = Math.Max(Math.Sqrt(dx * dx + dy * dy), 0.001);
        var (ux, uy) = (dx / length, dy / length);
        var back = new Point(tip.X - ux * size, tip.Y - uy * size);
        var head = new Polygon
        {
            Points =
            [
                tip,
                new Point(back.X - uy * size * 0.5, back.Y + ux * size * 0.5),
                new Point(back.X + uy * size * 0.5, back.Y - ux * size * 0.5),
            ],
        };
        head.Bind(Shape.FillProperty, head.GetResourceObservable("Muted"));
        return head;
    }

    private static Border LabelChip(string text)
    {
        var chip = new Border
        {
            Child = Text(text, TextSize.Caption, 160),
            Padding = new Thickness(4, 1),
            CornerRadius = new CornerRadius(3),
        };
        chip.Bind(Border.BackgroundProperty, chip.GetResourceObservable("CodeBack"));
        chip.Measure(Size.Infinity);
        return chip;
    }

    private static void StyleBox(Shape shape)
    {
        shape.StrokeThickness = 1.3;
        shape.Bind(Shape.FillProperty, shape.GetResourceObservable("Paper"));
        shape.Bind(Shape.StrokeProperty, shape.GetResourceObservable("ClaudeAccent"));
    }

    private static void StyleBox(Border border)
    {
        border.BorderThickness = new Thickness(1.3);
        border.Bind(Border.BackgroundProperty, border.GetResourceObservable("Paper"));
        border.Bind(Border.BorderBrushProperty, border.GetResourceObservable("ClaudeAccent"));
    }

    // ===================================================================== flowchart

    private sealed class Box
    {
        public required MermaidShape Shape;
        public required TextBlock? Label;
        public double Width;
        public double Height;
        public double X; // centre
        public double Y; // centre
    }

    internal static Control Flowchart(MermaidFlowchart chart)
    {
        var layering = Mermaid.Layer(chart);
        var boxes = new Dictionary<string, Box>(StringComparer.Ordinal);
        foreach (var node in chart.Nodes)
        {
            var label = Text(node.Label, TextSize.Body);
            var (tw, th) = (label.DesiredSize.Width + 20, label.DesiredSize.Height + 14);
            (double w, double h) = node.Shape switch
            {
                MermaidShape.Diamond => (Math.Max(tw * 1.5, 60), Math.Max(th * 1.7, 44)),
                MermaidShape.Circle => (Math.Max(tw, th) + 6, Math.Max(tw, th) + 6),
                MermaidShape.Hexagon => (tw + 24, th),
                MermaidShape.Stadium => (tw + 12, th),
                _ => (tw, th),
            };
            boxes[node.Id] = new Box { Shape = node.Shape, Label = label, Width = Math.Max(w, 48), Height = h };
        }

        foreach (var id in layering.Ranks.SelectMany(r => r).Where(Mermaid.IsWaypoint))
        {
            boxes[id] = new Box { Shape = MermaidShape.Box, Label = null, Width = 8, Height = 8 };
        }

        // Labels on the links need room between the ranks.
        var horizontal = chart.Direction is "LR" or "RL";
        var labelled = chart.Edges.Where(e => e.Label is not null).Select(e => LabelChip(e.Label!)).ToList();
        var rankGap = RankGap + (labelled.Count == 0 ? 0
            : horizontal ? Math.Min(labelled.Max(l => l.DesiredSize.Width), 120) : labelled.Max(l => l.DesiredSize.Height));

        double Cross(Box b) => horizontal ? b.Height : b.Width;
        double Main(Box b) => horizontal ? b.Width : b.Height;

        // Main axis: one band per rank.
        var mainAt = 0.0;
        var mainCentre = new double[layering.Ranks.Count];
        for (var r = 0; r < layering.Ranks.Count; r++)
        {
            var extent = layering.Ranks[r].Max(id => Main(boxes[id]));
            mainCentre[r] = mainAt + extent / 2;
            mainAt += extent + rankGap;
        }

        // Cross axis: packed, then pulled towards the neighbours in the rank before (and after), keeping the order.
        var cross = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var rank in layering.Ranks)
        {
            var at = 0.0;
            foreach (var id in rank)
            {
                cross[id] = at + Cross(boxes[id]) / 2;
                at += Cross(boxes[id]) + Gap;
            }
        }

        var up = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var down = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var (from, to, through) in layering.Routes)
        {
            var chain = new List<string> { from };
            chain.AddRange(through);
            chain.Add(to);
            // Routes run from the lower rank to the higher one once the turned-around links are put back.
            var rankOf = layering.Ranks.Select((r, i) => (r, i)).SelectMany(p => p.r.Select(id => (id, p.i)))
                .ToDictionary(p => p.id, p => p.i, StringComparer.Ordinal);
            if (rankOf[chain[0]] > rankOf[chain[^1]])
            {
                chain.Reverse();
            }

            for (var i = 0; i + 1 < chain.Count; i++)
            {
                (down.TryGetValue(chain[i], out var d) ? d : down[chain[i]] = []).Add(chain[i + 1]);
                (up.TryGetValue(chain[i + 1], out var u) ? u : up[chain[i + 1]] = []).Add(chain[i]);
            }
        }

        for (var pass = 0; pass < 6; pass++)
        {
            var downward = pass % 2 == 0;
            var order = downward ? Enumerable.Range(1, Math.Max(layering.Ranks.Count - 1, 0))
                : Enumerable.Range(0, Math.Max(layering.Ranks.Count - 1, 0)).Reverse();
            foreach (var r in order)
            {
                var rank = layering.Ranks[r];
                var neighbours = downward ? up : down;
                var desired = rank.Select(id => neighbours.TryGetValue(id, out var n) && n.Count > 0 ? n.Average(x => cross[x]) : cross[id]).ToList();
                var placed = new double[rank.Count];
                for (var i = 0; i < rank.Count; i++)
                {
                    placed[i] = i == 0 ? desired[i]
                        : Math.Max(desired[i], placed[i - 1] + (Cross(boxes[rank[i - 1]]) + Cross(boxes[rank[i]])) / 2 + Gap);
                }

                var shift = Enumerable.Range(0, rank.Count).Average(i => placed[i] - desired[i]);
                for (var i = 0; i < rank.Count; i++)
                {
                    cross[rank[i]] = placed[i] - shift;
                }
            }
        }

        var minCross = boxes.Min(b => cross[b.Key] - Cross(b.Value) / 2);
        var maxCross = boxes.Max(b => cross[b.Key] + Cross(b.Value) / 2);
        var mainSize = mainAt - rankGap;
        for (var r = 0; r < layering.Ranks.Count; r++)
        {
            foreach (var id in layering.Ranks[r])
            {
                var c = cross[id] - minCross + Margin;
                var m = mainCentre[r] + Margin;
                if (chart.Direction is "BT" or "RL")
                {
                    m = mainSize + 2 * Margin - m;
                }

                (boxes[id].X, boxes[id].Y) = horizontal ? (m, c) : (c, m);
            }
        }

        var (width, height) = horizontal
            ? (mainSize + 2 * Margin, maxCross - minCross + 2 * Margin)
            : (maxCross - minCross + 2 * Margin, mainSize + 2 * Margin);
        var canvas = new Canvas { Width = width, Height = height, HorizontalAlignment = HorizontalAlignment.Left };

        // Links first, so the nodes cover their ends.
        var chips = new List<(Border Chip, Point At)>();
        var byPair = chart.Edges.Where(e => e.From != e.To).ToList();
        for (var i = 0; i < layering.Routes.Count && i < byPair.Count; i++)
        {
            var (from, to, through) = layering.Routes[i];
            var edge = byPair[i];
            var points = new List<Point> { Centre(boxes[from]) };
            points.AddRange(through.Select(id => Centre(boxes[id])));
            points.Add(Centre(boxes[to]));
            points[0] = Clip(boxes[from], points[1]);
            points[^1] = Clip(boxes[to], points[^2]);
            canvas.Children.Add(Line(points, edge.Line));
            if (edge.Arrow)
            {
                canvas.Children.Add(ArrowHead(points[^2], points[^1]));
            }

            if (edge.BothWays)
            {
                canvas.Children.Add(ArrowHead(points[1], points[0]));
            }

            if (edge.Label is not null)
            {
                chips.Add((LabelChip(edge.Label), Midpoint(points)));
            }
        }

        foreach (var node in chart.Nodes)
        {
            DrawNode(canvas, boxes[node.Id]);
        }

        foreach (var (chip, at) in chips)
        {
            Place(canvas, chip, at.X - chip.DesiredSize.Width / 2, at.Y - chip.DesiredSize.Height / 2);
        }

        return canvas;
    }

    private static Point Centre(Box b) => new(b.X, b.Y);

    /// <summary>Where the line from the box's centre towards <paramref name="towards"/> leaves the box's outline.</summary>
    private static Point Clip(Box b, Point towards)
    {
        var dx = towards.X - b.X;
        var dy = towards.Y - b.Y;
        if (Math.Abs(dx) < 0.001 && Math.Abs(dy) < 0.001)
        {
            return Centre(b);
        }

        var (hw, hh) = (b.Width / 2, b.Height / 2);
        double t = b.Shape switch
        {
            MermaidShape.Diamond => 1 / (Math.Abs(dx) / hw + Math.Abs(dy) / hh),
            MermaidShape.Circle => 1 / Math.Sqrt(dx * dx / (hw * hw) + dy * dy / (hh * hh)),
            _ => Math.Min(Math.Abs(dx) < 0.001 ? double.MaxValue : hw / Math.Abs(dx), Math.Abs(dy) < 0.001 ? double.MaxValue : hh / Math.Abs(dy)),
        };
        return new Point(b.X + dx * Math.Min(t, 1), b.Y + dy * Math.Min(t, 1));
    }

    private static Point Midpoint(IReadOnlyList<Point> points)
    {
        var lengths = new double[points.Count - 1];
        for (var i = 0; i < lengths.Length; i++)
        {
            lengths[i] = Point.Distance(points[i], points[i + 1]);
        }

        var half = lengths.Sum() / 2;
        for (var i = 0; i < lengths.Length; i++)
        {
            if (half <= lengths[i] && lengths[i] > 0)
            {
                var t = half / lengths[i];
                return new Point(points[i].X + (points[i + 1].X - points[i].X) * t, points[i].Y + (points[i + 1].Y - points[i].Y) * t);
            }

            half -= lengths[i];
        }

        return points[^1];
    }

    private static void DrawNode(Canvas canvas, Box b)
    {
        var (left, top) = (b.X - b.Width / 2, b.Y - b.Height / 2);
        Control shape;
        switch (b.Shape)
        {
            case MermaidShape.Diamond:
            {
                var p = new Polygon
                {
                    Points = [new(b.Width / 2, 0), new(b.Width, b.Height / 2), new(b.Width / 2, b.Height), new(0, b.Height / 2)],
                };
                StyleBox(p);
                shape = p;
                break;
            }
            case MermaidShape.Hexagon:
            {
                var cut = Math.Min(14, b.Width / 4);
                var p = new Polygon
                {
                    Points =
                    [
                        new(cut, 0), new(b.Width - cut, 0), new(b.Width, b.Height / 2),
                        new(b.Width - cut, b.Height), new(cut, b.Height), new(0, b.Height / 2),
                    ],
                };
                StyleBox(p);
                shape = p;
                break;
            }
            default:
            {
                var border = new Border
                {
                    Width = b.Width,
                    Height = b.Height,
                    CornerRadius = b.Shape switch
                    {
                        MermaidShape.Rounded => new CornerRadius(8),
                        MermaidShape.Stadium or MermaidShape.Circle => new CornerRadius(b.Height / 2),
                        MermaidShape.Database => new CornerRadius(10),
                        _ => new CornerRadius(3),
                    },
                };
                StyleBox(border);
                if (b.Shape == MermaidShape.Subroutine)
                {
                    border.Child = new Border { Margin = new Thickness(6, -1), BorderThickness = new Thickness(1.3, 0) };
                    ((Border)border.Child).Bind(Border.BorderBrushProperty, border.GetResourceObservable("ClaudeAccent"));
                }

                shape = border;
                break;
            }
        }

        Place(canvas, shape, left, top);
        if (b.Label is { } label)
        {
            Place(canvas, label, b.X - label.DesiredSize.Width / 2, b.Y - label.DesiredSize.Height / 2);
        }
    }

    // ===================================================================== sequence diagram

    internal static Control Sequence(MermaidSequence sequence)
    {
        var participants = sequence.Participants;
        var index = participants.Select((p, i) => (p.Id, i)).ToDictionary(p => p.Id, p => p.i, StringComparer.Ordinal);
        var heads = participants.Select(p => Text(p.Label, TextSize.Body, 160, FontWeight.Medium)).ToList();
        var headWidth = heads.Select(h => Math.Max(h.DesiredSize.Width + 24, 80)).ToList();
        var headHeight = heads.Max(h => h.DesiredSize.Height) + 14;

        // Distance between neighbouring lifelines: the boxes, then the messages and notes that sit between them.
        var gaps = new double[Math.Max(participants.Count - 1, 0)];
        for (var i = 0; i < gaps.Length; i++)
        {
            gaps[i] = (headWidth[i] + headWidth[i + 1]) / 2 + 24;
        }

        var rightRoom = headWidth[^1] / 2;
        var leftRoom = headWidth[0] / 2;
        var labels = new Dictionary<MermaidStep, TextBlock>();
        foreach (var step in sequence.Steps)
        {
            var text = step.Kind == MermaidStepKind.Message && step.Number > 0 ? $"{step.Number}. {step.Text}" : step.Text;
            if (step.Kind is MermaidStepKind.Message or MermaidStepKind.Note && text.Length > 0)
            {
                labels[step] = Text(text, step.Kind == MermaidStepKind.Note ? TextSize.Small : TextSize.Small, 220);
            }

            if (step is not { From: { } fromId, To: { } toId })
            {
                continue;
            }

            var need = (labels.TryGetValue(step, out var l) ? l.DesiredSize.Width : 0) + 24;
            var (a, b) = (index[fromId], index[toId]);
            if (a > b)
            {
                (a, b) = (b, a);
            }

            if (step.Kind == MermaidStepKind.Message && a == b || step.Kind == MermaidStepKind.Note && step.NoteSide == "right of")
            {
                if (b < gaps.Length)
                {
                    gaps[b] = Math.Max(gaps[b], need + 20);
                }
                else
                {
                    rightRoom = Math.Max(rightRoom, need + 20);
                }
            }
            else if (step.Kind == MermaidStepKind.Note && step.NoteSide == "left of")
            {
                if (a > 0)
                {
                    gaps[a - 1] = Math.Max(gaps[a - 1], need + 20);
                }
                else
                {
                    leftRoom = Math.Max(leftRoom, need + 20);
                }
            }
            else if (a != b)
            {
                var span = Enumerable.Range(a, b - a).Sum(i => gaps[i]);
                if (span < need)
                {
                    gaps[b - 1] += need - span;
                }
            }
            else if (step.Kind == MermaidStepKind.Note)
            {
                // over one participant: half the note on each side
                if (a > 0)
                {
                    gaps[a - 1] = Math.Max(gaps[a - 1], need / 2 + headWidth[a - 1] / 2 + 8);
                }
                else
                {
                    leftRoom = Math.Max(leftRoom, need / 2);
                }

                if (a < gaps.Length)
                {
                    gaps[a] = Math.Max(gaps[a], need / 2 + headWidth[a + 1] / 2 + 8);
                }
                else
                {
                    rightRoom = Math.Max(rightRoom, need / 2);
                }
            }
        }

        var x = new double[participants.Count];
        x[0] = Margin + leftRoom + 12;
        for (var i = 1; i < x.Length; i++)
        {
            x[i] = x[i - 1] + gaps[i - 1];
        }

        var width = x[^1] + rightRoom + 12 + Margin;
        var canvas = new Canvas { HorizontalAlignment = HorizontalAlignment.Left };
        var front = new List<(Control Control, double X, double Y)>();
        var y = Margin + headHeight + 16;
        var frames = new Stack<(MermaidStep Step, double Top, int Depth, List<(double Y, string Text)> Dividers)>();

        foreach (var step in sequence.Steps)
        {
            switch (step.Kind)
            {
                case MermaidStepKind.Message:
                {
                    var (a, b) = (index[step.From!], index[step.To!]);
                    var label = labels.GetValueOrDefault(step);
                    var labelHeight = label?.DesiredSize.Height ?? 0;
                    if (a == b)
                    {
                        if (label is not null)
                        {
                            label.TextAlignment = TextAlignment.Left;
                            front.Add((label, x[a] + 10, y));
                        }

                        var top = y + labelHeight + 4;
                        var loop = new List<Point> { new(x[a], top), new(x[a] + 30, top), new(x[a] + 30, top + 18), new(x[a], top + 18) };
                        canvas.Children.Add(Line(loop, dashed: step.Dashed));
                        if (step.Arrow)
                        {
                            canvas.Children.Add(ArrowHead(loop[2], loop[3]));
                        }

                        y = top + 18 + 14;
                    }
                    else
                    {
                        if (label is not null)
                        {
                            front.Add((label, (x[a] + x[b]) / 2 - label.DesiredSize.Width / 2, y));
                        }

                        var lineY = y + labelHeight + 4;
                        var direction = Math.Sign(x[b] - x[a]);
                        var points = new List<Point> { new(x[a], lineY), new(x[b] - direction * 1, lineY) };
                        canvas.Children.Add(Line(points, dashed: step.Dashed));
                        if (step.Arrow)
                        {
                            canvas.Children.Add(ArrowHead(points[0], points[1]));
                        }

                        y = lineY + 14;
                    }

                    break;
                }

                case MermaidStepKind.Note:
                {
                    var (a, b) = (index[step.From!], index[step.To!]);
                    if (a > b)
                    {
                        (a, b) = (b, a);
                    }

                    var label = labels.GetValueOrDefault(step);
                    var (lw, lh) = (label?.DesiredSize.Width ?? 0, label?.DesiredSize.Height ?? 0);
                    var noteWidth = lw + 16;
                    double left = step.NoteSide switch
                    {
                        "right of" => x[b] + 10,
                        "left of" => x[a] - 10 - noteWidth,
                        _ => a == b ? x[a] - noteWidth / 2 : x[a] - 20,
                    };
                    if (step.NoteSide == "over" && a != b)
                    {
                        noteWidth = Math.Max(noteWidth, x[b] - x[a] + 40);
                    }

                    var note = new Border
                    {
                        Width = noteWidth,
                        Height = lh + 10,
                        BorderThickness = new Thickness(1),
                        CornerRadius = new CornerRadius(3),
                        Child = label,
                        Padding = new Thickness(8, 5),
                    };
                    note.Bind(Border.BackgroundProperty, note.GetResourceObservable("UserBubble"));
                    note.Bind(Border.BorderBrushProperty, note.GetResourceObservable("Muted"));
                    front.Add((note, left, y));
                    y += lh + 10 + 12;
                    break;
                }

                case MermaidStepKind.BlockStart:
                    frames.Push((step, y, frames.Count, []));
                    y += 26;
                    break;

                case MermaidStepKind.BlockDivider:
                    if (frames.Count > 0)
                    {
                        frames.Peek().Dividers.Add((y, step.Text));
                    }

                    y += 26;
                    break;

                case MermaidStepKind.BlockEnd:
                    if (frames.Count == 0)
                    {
                        break;
                    }

                    var (start, frameTop, depth, dividers) = frames.Pop();
                    var inset = depth * 6;
                    var (frameLeft, frameRight) = (x[0] - headWidth[0] / 2 + inset - 6, x[^1] + headWidth[^1] / 2 - inset + 6);
                    DrawFrame(canvas, front, start, frameLeft, frameTop, frameRight, y + 2, dividers);
                    y += 12;
                    break;
            }
        }

        var bottom = y + 6;

        // Lifelines behind everything, then the participant boxes at the top and bottom.
        for (var i = 0; i < participants.Count; i++)
        {
            canvas.Children.Insert(0, Line([new Point(x[i], Margin + headHeight), new Point(x[i], bottom)], dashed: true));
            foreach (var top in new[] { Margin, bottom })
            {
                var box = new Border
                {
                    Width = headWidth[i],
                    Height = headHeight,
                    CornerRadius = new CornerRadius(participants[i].Actor ? headHeight / 2 : 4),
                };
                StyleBox(box);
                Place(canvas, box, x[i] - headWidth[i] / 2, top);
                var head = top == Margin ? heads[i] : Text(participants[i].Label, TextSize.Body, 160, FontWeight.Medium);
                Place(canvas, head, x[i] - head.DesiredSize.Width / 2, top + (headHeight - head.DesiredSize.Height) / 2);
            }
        }

        foreach (var (control, cx, cy) in front)
        {
            Place(canvas, control, cx, cy);
        }

        canvas.Width = width;
        canvas.Height = bottom + headHeight + Margin;
        return canvas;
    }

    private static void DrawFrame(Canvas canvas, List<(Control, double, double)> front, MermaidStep start,
        double left, double top, double right, double bottom, List<(double Y, string Text)> dividers)
    {
        var frame = new Border
        {
            Width = right - left,
            Height = bottom - top,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(3),
        };
        frame.Bind(Border.BorderBrushProperty, frame.GetResourceObservable("Muted"));
        if (start.Keyword == "rect")
        {
            frame.Bind(Border.BackgroundProperty, frame.GetResourceObservable("InlineCodeBackSoft"));
        }

        Place(canvas, frame, left, top);
        if (start.Keyword != "rect")
        {
            var tag = new Border
            {
                Padding = new Thickness(6, 1),
                CornerRadius = new CornerRadius(3, 0, 3, 0),
                Child = Text(start.Keyword!, TextSize.Caption, 120, FontWeight.SemiBold),
            };
            tag.Bind(Border.BackgroundProperty, tag.GetResourceObservable("CodeBack"));
            front.Add((tag, left, top));
            if (start.Text.Length > 0)
            {
                var title = Text($"[{start.Text}]", TextSize.Caption, 360);
                tag.Measure(Size.Infinity);
                front.Add((title, left + tag.DesiredSize.Width + 8, top + 2));
            }
        }

        foreach (var (y, text) in dividers)
        {
            canvas.Children.Add(Line([new Point(left, y + 2), new Point(right, y + 2)], dashed: true));
            if (text.Length > 0)
            {
                front.Add((Text($"[{text}]", TextSize.Caption, 360), left + 8, y + 5));
            }
        }
    }
}
