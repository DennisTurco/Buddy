using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Buddy.Core.Vault;

namespace Buddy.App.Project;

/// <summary>
/// The markdown editor of notes and cards: format tool bar and shortcuts, pasted or dropped images, and the live
/// preview that scrolls along with the text.
/// </summary>
public partial class ProjectWindow
{
    private void OnFormatClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { Tag: string command })
        {
            ApplyFormat(command);
        }
    }

    private void ApplyFormat(string command)
    {
        var result = Buddy.Core.Text.MarkdownFormat.Apply(NoteEditor.Text ?? "", NoteEditor.SelectionStart, NoteEditor.SelectionEnd, command);
        NoteEditor.Text = result.Text;
        NoteEditor.SelectionStart = result.SelectionStart;
        NoteEditor.SelectionEnd = result.SelectionEnd;
        NoteEditor.Focus();
    }

    /// <summary>Ctrl+B bold, Ctrl+I italic, Ctrl+E code, Ctrl+K link: while typing they win over the window's shortcuts.</summary>
    private void OnNoteEditorKeyDown(object? sender, KeyEventArgs e)
    {
        // Tab on a selection indents its lines (instead of replacing it with a tab); Shift+Tab takes one level away.
        if (e.Key == Key.Tab && (e.KeyModifiers & ~KeyModifiers.Shift) == KeyModifiers.None)
        {
            var outdent = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
            if (outdent || NoteEditor.SelectionStart != NoteEditor.SelectionEnd)
            {
                e.Handled = true;
                var indented = Buddy.Core.Text.MarkdownFormat.Indent(NoteEditor.Text ?? "", NoteEditor.SelectionStart, NoteEditor.SelectionEnd, outdent);
                if (indented.Text != (NoteEditor.Text ?? ""))
                {
                    NoteEditor.Text = indented.Text;
                }

                NoteEditor.SelectionStart = indented.SelectionStart;
                NoteEditor.SelectionEnd = indented.SelectionEnd;
            }

            return;
        }

        if (!e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Shift))
        {
            return;
        }

        if (e.Key == Key.V && !e.KeyModifiers.HasFlag(KeyModifiers.Alt))
        {
            e.Handled = true; // decided once the clipboard is read: text is then pasted by hand
            _ = PasteImageAsync(NoteEditor);
            return;
        }

        var command = e.Key switch
        {
            Key.B => "bold",
            Key.I => "italic",
            Key.E => "code",
            Key.K => "link",
            _ => null,
        };
        if (command is not null)
        {
            e.Handled = true;
            ApplyFormat(command);
        }
    }

    /// <summary>Ctrl+V in the card editor: images as in the note editor (<see cref="PasteImageAsync"/>).</summary>
    private void OnCardEditorPasteKey(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.V && e.KeyModifiers == KeyModifiers.Control)
        {
            e.Handled = true;
            _ = PasteImageAsync(CardEditor);
        }
    }

    /// <summary>
    /// Ctrl+V in the note or card editor: an image (a screenshot) or image files on the clipboard are saved in the
    /// project's Allegati folder and embedded at the cursor as ![[…]]; anything else is a normal paste.
    /// </summary>
    private async Task PasteImageAsync(TextBox editor)
    {
        var root = ImageRoot(editor);
        try
        {
            if ((TopLevel.GetTopLevel(editor)?.Clipboard ?? Clipboard) is { } clipboard)
            {
                if (await clipboard.TryGetFilesAsync() is { Length: > 0 } files
                    && files.Select(f => Avalonia.Platform.Storage.StorageProviderExtensions.TryGetLocalPath(f)).OfType<string>().Where(NoteImages.IsImage).ToList() is { Count: > 0 } images)
                {
                    InsertImages(editor, images.Select(i => NoteImages.AddFile(root, i)));
                    return;
                }

                if (await clipboard.TryGetBitmapAsync() is { } bitmap)
                {
                    using var stream = new MemoryStream();
                    bitmap.Save(stream, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
                    InsertImages(editor, [NoteImages.SavePasted(root, stream.ToArray(), DateTime.Now)]);
                    return;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await Settings.Dialogs.ShowMessageAsync(this, $"Non riesco a salvare l'immagine: {ex.Message}");
            return;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            // Clipboard busy or unreadable: fall back to a normal paste.
        }

        editor.Paste();
    }

    private static List<string> DroppedImages(DragEventArgs e) =>
        Buddy.App.Input.AttachmentReader.DroppedFiles(e.DataTransfer).Where(NoteImages.IsImage).ToList();

    private void OnEditorDragOver(object? sender, DragEventArgs e)
    {
        if (DroppedImages(e).Count > 0)
        {
            e.DragEffects = DragDropEffects.Copy;
            e.Handled = true;
        }
    }

    /// <summary>Image files dropped on the note or card editor: copied into Allegati (when outside the project) and embedded.</summary>
    private async void OnEditorDrop(object? sender, DragEventArgs e)
    {
        var images = DroppedImages(e);
        if (images.Count == 0 || sender is not TextBox editor)
        {
            return; // text and other files: the editor's own drop
        }

        e.Handled = true;
        try
        {
            InsertImages(editor, images.Select(i => NoteImages.AddFile(ImageRoot(editor), i)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await Settings.Dialogs.ShowMessageAsync(this, $"Non riesco a copiare l'immagine: {ex.Message}");
        }
    }

    /// <summary>Where a text box's images go (its Allegati folder): the project, unless <see cref="EnableImages"/> said otherwise.</summary>
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<TextBox, string> _imageRoots = new();

    private string ImageRoot(TextBox editor) => _imageRoots.TryGetValue(editor, out var root) ? root : _settings.ProjectPath;

    /// <summary>
    /// Ctrl+V and drop of images in any text box (e.g. a field of a form): saved in <paramref name="root"/>/Allegati and
    /// embedded as ![[…]], like in the note editor.
    /// </summary>
    internal void EnableImages(TextBox box, string root)
    {
        _imageRoots.AddOrUpdate(box, root);
        box.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.V && e.KeyModifiers == KeyModifiers.Control)
            {
                e.Handled = true;
                _ = PasteImageAsync(box);
            }
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        DragDrop.SetAllowDrop(box, true);
        box.AddHandler(DragDrop.DragOverEvent, OnEditorDragOver, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        box.AddHandler(DragDrop.DropEvent, OnEditorDrop, Avalonia.Interactivity.RoutingStrategies.Tunnel);
    }

    /// <summary>
    /// Puts the embeds in place of the selection. In a note each goes on its own line; in a card (a list item) they stay
    /// on the line, with spaces around, so the item keeps its indentation and is not split.
    /// </summary>
    private static void InsertImages(TextBox editor, IEnumerable<string> embeds)
    {
        var text = editor.Text ?? "";
        var start = Math.Min(editor.SelectionStart, editor.SelectionEnd);
        var end = Math.Max(editor.SelectionStart, editor.SelectionEnd);
        var separator = editor.Name == "CardEditor" ? ' ' : '\n';
        var before = start > 0 && !char.IsWhiteSpace(text[start - 1]) ? separator.ToString() : "";
        var after = end < text.Length && !char.IsWhiteSpace(text[end]) ? separator.ToString() : "";
        var insert = before + string.Join(separator, embeds) + after;
        editor.Text = text[..start] + insert + text[end..];
        editor.SelectionStart = editor.SelectionEnd = start + insert.Length;
        editor.Focus();
    }

    private void OnNotePreviewToggled(object? sender, RoutedEventArgs e)
    {
        var show = NotePreviewToggle.IsChecked == true;
        NotePreviewPanel.IsVisible = show;
        NoteEditorGrid.ColumnDefinitions[1].Width = new GridLength(show ? 12 : 0);
        NoteEditorGrid.ColumnDefinitions[2].Width = show ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        UpdateNotePreview();
    }

    private bool _syncingScroll;

    /// <summary>
    /// The editor and its preview scroll together, at the same fraction of their length: the two texts differ in
    /// height (headings, tables, wrapped lines), so the position is proportional rather than line by line.
    /// </summary>
    private void SyncScroll(ScrollViewer from, ScrollViewer to)
    {
        if (_syncingScroll || !NotePreviewPanel.IsVisible)
        {
            return;
        }

        var fromRange = from.Extent.Height - from.Viewport.Height;
        var toRange = to.Extent.Height - to.Viewport.Height;
        if (fromRange <= 0 || toRange <= 0)
        {
            return;
        }

        var target = Math.Round(from.Offset.Y / fromRange * toRange);
        if (Math.Abs(to.Offset.Y - target) < 1)
        {
            return;
        }

        _syncingScroll = true;
        try
        {
            to.Offset = to.Offset.WithY(target);
        }
        finally
        {
            _syncingScroll = false;
        }
    }

    private void UpdateNotePreview()
    {
        if (NotePreviewToggle.IsChecked == true && NoteEditorPanel.IsVisible)
        {
            NotePreview.Markdown = NoteLinks.ToMarkdown(NoteView.StripFrontMatter(NoteEditor.Text ?? ""), _editedNote?.FullFolder, _settings.ProjectPath);
        }
    }
}
