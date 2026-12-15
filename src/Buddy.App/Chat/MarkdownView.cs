using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using Markdown.Avalonia;

namespace Buddy.App.Chat;

/// <summary>
/// Selectable markdown for one chat message (Markdown.Avalonia). It grows with its content, so many of them can be
/// stacked inside the chat's single ScrollViewer; links (https://, obsidian://, file paths) open with the desktop's
/// default handler.
/// </summary>
public sealed class MarkdownView : UserControl
{
    public static readonly StyledProperty<string?> MarkdownProperty =
        AvaloniaProperty.Register<MarkdownView, string?>(nameof(Markdown));

    /// <summary>
    /// The text is still arriving (a streamed answer): it is drawn as markdown a few times a second instead of on
    /// every chunk, so headings, lists and code take their shape as they come without re-laying out each word.
    /// </summary>
    public static readonly StyledProperty<bool> IsLiveProperty =
        AvaloniaProperty.Register<MarkdownView, bool>(nameof(IsLive));

    private static readonly TimeSpan LiveInterval = TimeSpan.FromMilliseconds(250);

    private Avalonia.Threading.DispatcherTimer? _liveTimer;

    private readonly MarkdownScrollViewer _viewer = new()
    {
        // FluentTheme follows the light/dark theme variant; "Standard" (the default) assumes a light background.
        MarkdownStyleName = "FluentTheme",
        SelectionEnabled = true,
        Padding = new Thickness(0),
    };

    public MarkdownView()
    {
        if (_viewer.Engine is IMarkdownEngine engine)
        {
            engine.HyperlinkCommand = new OpenLinkCommand(this);
        }

        // Theme-aware colours for code, tables and links, after the viewer's own (light-only) style.
        _viewer.Styles.Add(new Avalonia.Markup.Xaml.Styling.StyleInclude(new Uri("avares://Buddy.App/"))
        {
            Source = new Uri("avares://Buddy.App/Chat/MarkdownTheme.axaml"),
        });
        Content = _viewer;

        // Before the viewer's own copy: see SelectedText.
        AddHandler(KeyDownEvent, OnCopyKey, Avalonia.Interactivity.RoutingStrategies.Tunnel);

        // After the viewer has moved the selection (its handlers run first), before the frame is drawn.
        AddHandler(PointerPressedEvent, (_, e) =>
        {
            _clickSelection = ClickSelection(e);
            _imagePress = e.ClickCount == 1 && e.GetCurrentPoint(null).Properties.IsLeftButtonPressed && ImageAt(e) is not null
                ? e.GetPosition(this) : null;
            SelectionOrder.Fix(_viewer);
        }, Avalonia.Interactivity.RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(PointerMovedEvent, (_, e) =>
        {
            SelectionOrder.Fix(_viewer);
            RestoreTextCursor(e.Source);
            ShowImageCursor(e);
        }, Avalonia.Interactivity.RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(PointerReleasedEvent, (_, e) =>
        {
            // A click (not a drag to select) on an image opens it at full size.
            if (_imagePress is { } pressed && (e.GetPosition(this) - pressed) is var moved && Math.Abs(moved.X) < 4 && Math.Abs(moved.Y) < 4
                && ImageAt(e) is { } image)
            {
                ImageViewerWindow.Show(image, this);
            }

            _imagePress = null;
            // After the viewer's own release, which ends its drag selection (empty, for a click).
            if (_clickSelection is { } click)
            {
                _clickSelection = null;
                click.Block.Select(click.From, click.To);
            }

            SelectionOrder.Fix(_viewer);
        }, Avalonia.Interactivity.RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(KeyUpEvent, (_, _) => SelectionOrder.Fix(_viewer), Avalonia.Interactivity.RoutingStrategies.Bubble, handledEventsToo: true);
    }

    private static readonly Cursor TextCursor = new(StandardCursorType.Ibeam);

    private static readonly System.Reflection.PropertyInfo? PointerIndex = typeof(ColorTextBlock.Avalonia.PhysicalTextPointer).GetProperty("Index");

    /// <summary>
    /// Like a text editor: a double click selects the word under the pointer, a triple click the whole paragraph
    /// (the viewer itself only selects by dragging).
    /// </summary>
    private (ColorTextBlock.Avalonia.CTextBlock Block, int From, int To)? ClickSelection(PointerPressedEventArgs e)
    {
        // The viewer takes the press on its scroll presenter: the paragraph is the innermost text block under the pointer.
        bool Under(ColorTextBlock.Avalonia.CTextBlock b)
        {
            var p = e.GetPosition(b);
            return b.IsEffectivelyVisible && p.X >= 0 && p.Y >= 0 && p.X <= b.Bounds.Width && p.Y <= b.Bounds.Height;
        }

        if (e.ClickCount < 2 || !e.GetCurrentPoint(null).Properties.IsLeftButtonPressed
            || _viewer.GetLogicalDescendants().OfType<ColorTextBlock.Avalonia.CTextBlock>().LastOrDefault(Under) is not { } block
            || block.Text is not { Length: > 0 } text)
        {
            return null;
        }

        if (e.ClickCount >= 3)
        {
            return (block, 0, text.Length);
        }

        var point = e.GetPosition(block);
        if (block.CalcuatePointerFrom(point.X, point.Y) is not { } pointer || PointerIndex?.GetValue(pointer) is not int index)
        {
            return null;
        }

        index = Math.Clamp(index, 0, text.Length - 1);
        static bool InWord(char c) => char.IsLetterOrDigit(c) || c is '_' or '\'' or '’' or '-';
        if (!InWord(text[index]) && index > 0 && InWord(text[index - 1]))
        {
            index--; // just after the word's last letter
        }

        if (!InWord(text[index]))
        {
            return null;
        }

        var start = index;
        while (start > 0 && InWord(text[start - 1]))
        {
            start--;
        }

        var end = index + 1;
        while (end < text.Length && InWord(text[end]))
        {
            end++;
        }

        return (block, start, end);
    }

    /// <summary>The word or paragraph a double or triple click selects, applied when the button is released.</summary>
    private (ColorTextBlock.Avalonia.CTextBlock Block, int From, int To)? _clickSelection;

    private Point? _imagePress;

    private ColorTextBlock.Avalonia.CTextBlock? _handBlock;

    private static readonly System.Reflection.FieldInfo? Geometries =
        typeof(ColorTextBlock.Avalonia.CTextBlock).GetField("_metries", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);

    private static readonly Cursor HandCursor = new(StandardCursorType.Hand);

    /// <summary>The image drawn under the pointer, if any (the viewer draws images inside its paragraphs).</summary>
    private Avalonia.Media.IImage? ImageAt(PointerEventArgs e) => ImageUnder(e)?.Image;

    private (ColorTextBlock.Avalonia.CTextBlock Block, Avalonia.Media.IImage Image)? ImageUnder(PointerEventArgs e)
    {
        foreach (var block in _viewer.GetLogicalDescendants().OfType<ColorTextBlock.Avalonia.CTextBlock>().Reverse())
        {
            var p = e.GetPosition(block);
            if (!block.IsEffectivelyVisible || p.X < 0 || p.Y < 0 || p.X > block.Bounds.Width || p.Y > block.Bounds.Height)
            {
                continue;
            }

            if (Geometries?.GetValue(block) is System.Collections.IEnumerable shapes)
            {
                foreach (var shape in shapes.OfType<ColorTextBlock.Avalonia.Geometries.ImageGeometry>())
                {
                    if (shape.Image is { } image && p.X >= shape.Left && p.X <= shape.Left + shape.Width && p.Y >= shape.Top && p.Y <= shape.Top + shape.Height)
                    {
                        return (block, image);
                    }
                }
            }
        }

        return null;
    }

    /// <summary>A hand over an image, to say it can be clicked; the text cursor again once off it.</summary>
    private void ShowImageCursor(PointerEventArgs e)
    {
        if (ImageUnder(e) is { } under)
        {
            if (_handBlock is not null && !ReferenceEquals(_handBlock, under.Block))
            {
                _handBlock.Cursor = TextCursor;
            }

            under.Block.Cursor = HandCursor;
            _handBlock = under.Block;
            ToolTip.SetTip(under.Block, "Clicca per vederla più grande");
        }
        else if (_handBlock is not null)
        {
            _handBlock.Cursor = TextCursor;
            ToolTip.SetTip(_handBlock, null);
            _handBlock = null;
        }
    }

    /// <summary>
    /// Leaving a link, the library sets the paragraph's cursor to the arrow (Cursor.Default), which would hide the
    /// style's text cursor until the next layout: put the text cursor back.
    /// </summary>
    private static void RestoreTextCursor(object? source)
    {
        for (var visual = source as Avalonia.Visual; visual is not null; visual = visual.GetVisualParent())
        {
            if (visual is ColorTextBlock.Avalonia.CTextBlock block)
            {
                if (ReferenceEquals(block.Cursor, Cursor.Default))
                {
                    block.Cursor = TextCursor;
                }

                return;
            }
        }
    }

    /// <summary>
    /// The selected text, rebuilt from each paragraph's selection range. The library's own GetSelectedText is wrong
    /// when a paragraph contains `inline code`: it keeps only the part between the first and the last code span.
    /// A list item keeps its number or bullet ("1. ", "- "), which the library draws in a block of its own that is
    /// never selected. Its GetSelectedText also repeats every wrapped line after the first, so it is never used.
    /// </summary>
    internal string SelectedText
    {
        get
        {
            var lines = new List<string>();
            string? marker = null;
            foreach (var block in _viewer.GetLogicalDescendants().OfType<ColorTextBlock.Avalonia.CTextBlock>())
            {
                var text = block.Text ?? "";
                if (block.Classes.Contains("ListMarker"))
                {
                    marker = text.Trim() switch
                    {
                        "•" or "◦" or "○" or "●" or "■" or "□" => "-",
                        var other => other,
                    };
                    continue;
                }

                if (block.Selection is { } s && s.To > s.From && s.To <= text.Length)
                {
                    var prefix = marker is { Length: > 0 } && s.From == 0 ? marker + " " : "";
                    lines.Add(prefix + text[s.From..s.To]);
                }

                marker = null;
            }

            return string.Join("\n", lines);
        }
    }

    private static readonly Avalonia.Input.KeyGesture[] DefaultCopy =
    [
        new(Avalonia.Input.Key.C, Avalonia.Input.KeyModifiers.Control),
        new(Avalonia.Input.Key.Insert, Avalonia.Input.KeyModifiers.Control),
        new(Avalonia.Input.Key.C, Avalonia.Input.KeyModifiers.Meta),
    ];

    /// <summary>
    /// The library copies on Ctrl+C by itself (with the repeated lines), so this must always take the key first.
    /// Application.PlatformSettings can be missing on the desktop (it is an optional feature in Avalonia 12): then
    /// the usual shortcuts are used.
    /// </summary>
    private static bool IsCopyKey(Avalonia.Input.KeyEventArgs e)
    {
        var copy = Application.Current?.PlatformSettings?.HotkeyConfiguration.Copy;
        return (copy is { Count: > 0 } ? (IEnumerable<Avalonia.Input.KeyGesture>)copy : DefaultCopy).Any(gesture => gesture.Matches(e))
               || (e.Key == Avalonia.Input.Key.C && e.KeyModifiers.HasFlag(Avalonia.Input.KeyModifiers.Control)); // the library's own test
    }

    private async void OnCopyKey(object? sender, Avalonia.Input.KeyEventArgs e)
    {
        // A code block's text (a SelectableTextBlock) or a text box inside the message copies its own selection.
        if (!IsCopyKey(e) || e.Source is SelectableTextBlock or TextBox)
        {
            return;
        }

        // Taken even with nothing selected here: the library would otherwise copy its own (wrong) text.
        e.Handled = true;
        if (SelectedText is { Length: > 0 } text && TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
        {
            await Avalonia.Input.Platform.ClipboardExtensions.SetTextAsync(clipboard, text);
        }
    }

    /// <summary>Handles a clicked link instead of the desktop (returns true when handled), e.g. links between notes.</summary>
    public Func<string, bool>? LinkHandler { get; set; }

    public string? Markdown
    {
        get => GetValue(MarkdownProperty);
        set => SetValue(MarkdownProperty, value);
    }

    public bool IsLive
    {
        get => GetValue(IsLiveProperty);
        set => SetValue(IsLiveProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == MarkdownProperty && IsLive)
        {
            // Drawn by the timer: at most one rendering per interval while the text grows.
            _liveTimer ??= new Avalonia.Threading.DispatcherTimer(LiveInterval, Avalonia.Threading.DispatcherPriority.Background,
                (_, _) => Render());
            if (!_liveTimer.IsEnabled)
            {
                _liveTimer.Start();
            }
        }
        else if (change.Property == MarkdownProperty || (change.Property == IsLiveProperty && !IsLive))
        {
            _liveTimer?.Stop();
            Render(); // the complete text, at once
        }
    }

    private void Render()
    {
        _liveTimer?.Stop();
        var markdown = Markdown ?? "";
        if (_rendered == markdown)
        {
            return;
        }

        _rendered = markdown;

        _viewer.Markdown = SplitBoldAroundCode(markdown);
        if (!_listsPending && ListLine.IsMatch(markdown))
        {
            _listsPending = true;
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                _listsPending = false;
                TidyListMarkers(_viewer);
            }, Avalonia.Threading.DispatcherPriority.Loaded);
        }

        if (!_enhancePending && (markdown.Contains("```") || markdown.Contains("~~~") || markdown.Contains("\n    ")))
        {
            // The viewer builds its controls on the next layout pass: decorate them right after.
            _enhancePending = true;
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                _enhancePending = false;
                CodeBlocks.Enhance(_viewer, _viewer.Markdown ?? "");
            }, Avalonia.Threading.DispatcherPriority.Loaded);
        }

        if (!_quotesPending && QuoteBlocks.HasQuote(markdown))
        {
            _quotesPending = true;
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                _quotesPending = false;
                QuoteBlocks.Enhance(_viewer, _rendered ?? ""); // the text as written, not the one adjusted for the parser
            }, Avalonia.Threading.DispatcherPriority.Loaded);
        }
    }

    private bool _quotesPending;
    private bool _enhancePending;
    private bool _listsPending;
    private string? _rendered;

    private static readonly System.Text.RegularExpressions.Regex BoldWithCode =
        new(@"\*\*(?=\S)([^*\r\n]*?`[^`\r\n]+`[^*\r\n]*?)\*\*");

    private static readonly System.Text.RegularExpressions.Regex CodeSpan = new(@"`[^`\r\n]+`");

    /// <summary>
    /// "**Id 54 – `Key`**" becomes "**Id 54 –** `Key`": the library cuts the text at inline code before it looks for
    /// bold, so a bold span with code inside is left as plain text with its asterisks. The code keeps its own look;
    /// the text around it stays bold. Lines inside fenced code blocks are left as they are.
    /// </summary>
    internal static string SplitBoldAroundCode(string markdown)
    {
        if (!markdown.Contains("**") || !markdown.Contains('`'))
        {
            return markdown;
        }

        var lines = markdown.Split('\n');
        var fenced = false;
        for (var i = 0; i < lines.Length; i++)
        {
            var trimmed = lines[i].TrimStart();
            if (trimmed.StartsWith("```", StringComparison.Ordinal) || trimmed.StartsWith("~~~", StringComparison.Ordinal))
            {
                fenced = !fenced;
                continue;
            }

            if (!fenced)
            {
                lines[i] = BoldWithCode.Replace(lines[i], m => SplitBold(m.Groups[1].Value));
            }
        }

        return string.Join('\n', lines);
    }

    private static string SplitBold(string inner)
    {
        var parts = new List<string>();
        var at = 0;
        foreach (System.Text.RegularExpressions.Match code in CodeSpan.Matches(inner))
        {
            AddBold(parts, inner[at..code.Index]);
            parts.Add(code.Value);
            at = code.Index + code.Length;
        }

        AddBold(parts, inner[at..]);
        return string.Join(' ', parts);
    }

    private static void AddBold(List<string> parts, string text)
    {
        if (text.Trim() is { Length: > 0 } t)
        {
            parts.Add("**" + t + "**");
        }
    }

    private static readonly System.Text.RegularExpressions.Regex ListLine =
        new(@"^\s*[-*+]\s", System.Text.RegularExpressions.RegexOptions.Multiline);

    /// <summary>
    /// The library marks every bullet item with a hollow circle: a dot reads lighter ("•", "◦" one level down). Its
    /// indent, spacing and colour come from MarkdownTheme.axaml.
    /// </summary>
    internal static void TidyListMarkers(Control viewer)
    {
        foreach (var marker in viewer.GetLogicalDescendants().OfType<ColorTextBlock.Avalonia.CTextBlock>()
                     .Where(b => b.Classes.Contains("ListMarker")))
        {
            if (marker.Content is [ColorTextBlock.Avalonia.CRun { Text: "○" or "●" or "■" or "□" }])
            {
                // A new run, not a new text on the old one: the block lays itself out again only when its content changes.
                var nested = marker.GetLogicalAncestors().OfType<Grid>().Count(g => g.Classes.Contains("List")) > 1;
                marker.Content[0] = new ColorTextBlock.Avalonia.CRun { Text = nested ? "◦" : "•" };
            }
        }
    }

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        base.OnApplyTemplate(e);

        // The viewer brings its own ScrollViewer: no bars, the chat scrolls as a whole.
        foreach (var scroller in _viewer.GetLogicalDescendants().OfType<ScrollViewer>())
        {
            scroller.VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled;
            scroller.HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled;
        }
    }

    private sealed class OpenLinkCommand(MarkdownView owner) : ICommand
    {
        public event EventHandler? CanExecuteChanged
        {
            add { }
            remove { }
        }

        public bool CanExecute(object? parameter) => parameter is string { Length: > 0 };

        public void Execute(object? parameter)
        {
            // Buddy's own links ("note:", "task:", "buddy:" such as a saved conversation) are never handed to the system:
            // it has no app for them and Windows would ask to find one in the Store. Where nothing handles them (a view
            // without a handler) they do nothing.
            if (parameter is string target && owner.LinkHandler?.Invoke(target) != true
                && !target.StartsWith("note:", StringComparison.OrdinalIgnoreCase)
                && !target.StartsWith("task:", StringComparison.OrdinalIgnoreCase)
                && !target.StartsWith("buddy:", StringComparison.OrdinalIgnoreCase))
            {
                Shell.Open(target);
            }
        }
    }
}
