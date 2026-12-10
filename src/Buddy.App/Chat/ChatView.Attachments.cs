using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Interactivity;
using Buddy.Core.Chat;

namespace Buddy.App.Chat;

/// <summary>
/// The task strip and attachments: drop, 📎, images, long pastes and their action buttons.
/// </summary>
public partial class ChatView
{
    private void UpdateTaskStrip()
    {
        var task = _conversation.CurrentTask;
        TaskStrip.IsVisible = task is not null;
        TaskText.Text = task is null ? "" : $"📌 {task}";
        ToolTip.SetTip(TaskText, task?.ToString());
        TaskActionsList.ItemsSource = _conversation.TaskActions;
    }

    private void UpdateAttachment()
    {
        var attachment = _conversation.PendingAttachment;
        AttachmentPanel.IsVisible = attachment is not null;
        AttachmentText.Text = attachment?.Preview ?? "";
        AttachmentImages.ItemsSource = attachment?.Images;
        AttachmentImages.IsVisible = attachment?.Images.Count > 0;
    }

    /// <summary>Adds to what is already attached: a second screenshot does not replace the first.</summary>
    private void Attach(Buddy.Core.Chat.Attachment attachment)
    {
        _conversation.PendingAttachment = Buddy.Core.Chat.Attachment.Combine(_conversation.PendingAttachment, attachment);
        Input.Focus();
    }

    private void OnDrop(object? sender, DragEventArgs e)
    {
        // Files of the repo: "@path" references in the text for Claude (Shift while dropping attaches them instead).
        if (!e.KeyModifiers.HasFlag(KeyModifiers.Shift)
            && FileReferences.ForRepo(Buddy.App.Input.AttachmentReader.DroppedFiles(e.DataTransfer),
                [_settings.Repo.Path, _settings.Claude.WorkingDirectory]) is { } references)
        {
            var text = Input.Text ?? "";
            var insert = string.Join(' ', references) + " ";
            SetInput(text.Length == 0 || text.EndsWith(' ') ? text + insert : $"{text} {insert}");
            Input.Focus();
            return;
        }

        if (Buddy.App.Input.AttachmentReader.FromDrop(e.DataTransfer, _settings.Assistant.MaxAttachmentChars) is { } attachment)
        {
            Attach(attachment);
        }
    }

    private async void OnAttachClick(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is not { } top)
        {
            return;
        }

        var files = await top.StorageProvider.OpenFilePickerAsync(new Avalonia.Platform.Storage.FilePickerOpenOptions
        {
            Title = "Allega immagini o file",
            AllowMultiple = true,
            FileTypeFilter =
            [
                new Avalonia.Platform.Storage.FilePickerFileType("Immagini") { Patterns = ["*.png", "*.jpg", "*.jpeg", "*.gif", "*.webp"] },
                Avalonia.Platform.Storage.FilePickerFileTypes.All,
            ],
        });
        var paths = files.Select(f => f.TryGetLocalPath()).OfType<string>().ToList();
        if (paths.Count > 0)
        {
            Attach(Buddy.Core.Chat.Attachment.FromFiles(paths, _settings.Assistant.MaxAttachmentChars));
        }
    }

    /// <summary>Opens an attached image full size with the desktop's viewer (from a temporary copy).</summary>
    private void OnImageClick(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is not Buddy.Core.Chat.AttachedImage image)
        {
            return;
        }

        var extension = image.MediaType switch { "image/jpeg" => ".jpg", "image/gif" => ".gif", "image/webp" => ".webp", _ => ".png" };
        var path = Path.Combine(Path.GetTempPath(), $"buddy-{(uint)image.Base64.GetHashCode():x8}{extension}");
        if (!File.Exists(path))
        {
            File.WriteAllBytes(path, Convert.FromBase64String(image.Base64));
        }

        Shell.Open(path);
    }

    /// <summary>Above this a pasted text becomes an attachment instead of filling the input box.</summary>
    private const int LongPasteChars = 2000;

    private const int LongPasteLines = 20;

    /// <summary>
    /// Ctrl+V: an image or files on the clipboard become an attachment (with a preview); a long text (a log, a stack
    /// trace, a file) too, so the input box stays usable; short text is pasted as usual. Decided after reading the
    /// clipboard, so the key is taken over and the text pasted by hand.
    /// The input box accepts line breaks (AcceptsReturn): otherwise Avalonia keeps only the first line of a paste.
    /// </summary>
    private async Task PasteAsync()
    {
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard is null)
        {
            return;
        }

        try
        {
            if (await clipboard.TryGetFilesAsync() is { Length: > 0 } || await clipboard.TryGetBitmapAsync() is not null)
            {
                if (await Buddy.App.Input.AttachmentReader.FromClipboardAsync(clipboard, _settings.Assistant.MaxAttachmentChars) is { } attachment)
                {
                    Attach(attachment);
                    return;
                }
            }

            if (await clipboard.TryGetTextAsync() is { } text)
            {
                var lines = text.Count(c => c == '\n') + 1;
                if (text.Length > LongPasteChars || lines > LongPasteLines)
                {
                    var max = _settings.Assistant.MaxAttachmentChars;
                    Attach(Buddy.Core.Chat.Attachment.FromText(
                        text.Length > max ? text[..max] + "\n[…tagliato]" : text,
                        $"testo incollato ({lines} righe{(text.Length > max ? ", tagliato" : "")})"));
                    return;
                }
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException)
        {
            // Clipboard busy: fall back to a normal paste.
        }

        Input.Paste();
    }

    private async void OnTaskActionClick(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is string action)
        {
            await _conversation.RunTaskActionAsync(action);
        }
    }

    private async void OnAttachmentActionClick(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.Tag is string request)
        {
            // Whatever the user already typed replaces the ready-made question, keeping the chosen model.
            var typed = Input.Text?.Trim() ?? "";
            if (typed.Length > 0)
            {
                request = request[..request.IndexOf(' ')] + " " + typed;
                Input.Clear();
            }

            await _conversation.SendAsync(request);
        }
    }

    private void OnRemoveAttachmentClick(object? sender, RoutedEventArgs e) => _conversation.PendingAttachment = null;
}
