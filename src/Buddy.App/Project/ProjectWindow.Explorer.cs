using System.Globalization;
using Avalonia.Controls;
using Avalonia.VisualTree;

namespace Buddy.App.Project;

/// <summary>
/// The files of the vault that are not notes, in the Note page's explorer: selected, they show what they are (an image
/// is shown); a double click, or «Apri», opens them with their own program; they can be revealed or moved to .trash.
/// </summary>
public partial class ProjectWindow
{
    private static readonly CultureInfo ItalianCulture = CultureInfo.GetCultureInfo("it-IT");

    private void SetUpExplorer()
    {
        NotesList.DoubleTapped += (_, e) =>
        {
            if (NotesList.SelectedItem is VaultFileView file && e.Source is Avalonia.Visual source
                && source.FindAncestorOfType<ListBoxItem>() is not null)
            {
                Shell.Open(FullPath(file.RelativePath));
            }
        };
    }

    /// <summary>The last file asked for: a preview still being read for an earlier click is dropped.</summary>
    private int _filePreviewTurn;

    private async void ShowVaultFile(VaultFileView file)
    {
        var turn = ++_filePreviewTurn;
        ShowNote(null);
        NoteTitle.Text = file.Name;
        EditNoteButton.IsVisible = false;
        DeleteNoteButton.IsVisible = true;
        var size = file.Size switch
        {
            < 1024 => $"{file.Size} B",
            < 1024 * 1024 => $"{file.Size / 1024.0:0} KB",
            _ => $"{file.Size / (1024.0 * 1024):0.#} MB",
        };
        var text = $"**{file.Kind}** · {size} · modificato il {file.Modified.ToString("d MMMM yyyy, HH:mm", ItalianCulture)}\n\n"
                   + $"`{file.RelativePath.Replace('\\', '/')}`\n\n"
                   + (file.IsImage ? $"![[{file.Name}]]\n\n" : "")
                   + "Doppio click sul file, o **Obsidian**, per aprirlo con il suo programma; **Cartella** per vederlo in Esplora file.";
        var header = NoteLinks.ToMarkdown(text, Path.GetDirectoryName(FullPath(file.RelativePath)), _settings.ProjectPath);
        NoteViewer.Markdown = header;
        if (file.IsImage)
        {
            return;
        }

        // Its content to read here (SQL, JSON, Word, PDF, CSV…), off the UI thread: a PDF goes through pdftotext.
        // Clicking quickly through files: only the one that stays selected is read and drawn.
        await Task.Delay(150);
        if (turn != _filePreviewTurn)
        {
            return;
        }

        var full = FullPath(file.RelativePath);
        string? preview;
        try
        {
            preview = await Task.Run(() => Buddy.Core.Chat.FilePreview.Markdown(full));
        }
        catch (Exception)
        {
            return; // just the details, as before
        }

        if (preview is { Length: > 0 } && turn == _filePreviewTurn && Equals(NotesList.SelectedItem, file))
        {
            NoteViewer.Markdown = header + "\n\n---\n\n" + preview;
        }
    }

    /// <summary>The selected file that is not a note: opened with its program (the toolbar's «Obsidian» button).</summary>
    private bool OpenSelectedVaultFile()
    {
        if (NotesList.SelectedItem is not VaultFileView file)
        {
            return false;
        }

        Shell.Open(FullPath(file.RelativePath));
        return true;
    }

    private bool RevealSelectedVaultFile()
    {
        if (NotesList.SelectedItem is not VaultFileView file)
        {
            return false;
        }

        Shell.Reveal(FullPath(file.RelativePath));
        return true;
    }

    private async Task<bool> DeleteSelectedVaultFileAsync()
    {
        if (NotesList.SelectedItem is not VaultFileView file)
        {
            return false;
        }

        if (await Settings.Dialogs.ConfirmAsync(this,
                $"Eliminare il file «{file.Name}»? Finisce nel cestino del vault (.trash), da cui si può recuperare.", "Elimina")
            && await WriteAsync(() => Buddy.Core.Vault.VaultTrash.Move(_settings.ProjectPath, FullPath(file.RelativePath))))
        {
            _vault.Refresh();
            Reload();
        }

        return true;
    }
}
