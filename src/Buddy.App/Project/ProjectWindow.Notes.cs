using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Buddy.Core.Vault;

namespace Buddy.App.Project;

/// <summary>
/// 📚 Note: the note viewer and its editing (rename, delete, open in Obsidian), the draft saved while typing and the
/// question before closing the window with unsaved changes.
/// </summary>
public partial class ProjectWindow
{
    private void OnNoteSelectionChanged()
    {
        OnNoteShown((NotesList.SelectedItem as NoteView)?.Note.RelativePath);
        ShowNote(NotesList.SelectedItem as NoteView);
    }

    private void ShowNote(NoteView? note)
    {
        if (_editedNote is not null && note != _editedNote)
        {
            StopEditingNote();
        }

        UpdateNoteTitle();
        UpdateDraftBar(note);
        RenameNoteButton.IsVisible = note is not null && CanManageSelectedNote;
        EditNoteButton.IsVisible = _editedNote is null;
        DeleteNoteButton.IsVisible = note is not null && CanManageSelectedNote;
        NoteViewer.Markdown = note?.Markdown ?? "";
        NoteScroller.Offset = new Vector(0, 0);
        RefreshPageFind();

        // Notes that link here ([[Title]], [[Folder/Title|alias]]).
        var backlinks = note is null
            ? []
            : _notes.Where(n => n != note && System.Text.RegularExpressions.Regex.IsMatch(n.Note.Content,
                    $@"\[\[(?:[^\]|]*/)?{System.Text.RegularExpressions.Regex.Escape(note.Title)}(?:[#|][^\]]*)?\]\]",
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase)).ToList();
        Backlinks.ItemsSource = backlinks;
        BacklinksPanel.IsVisible = backlinks.Count > 0;
    }

    /// <summary>Shows a note in the notes view, by title (links between notes) or path.</summary>
    private bool OpenInNotesView(string titleOrPath)
    {
        var note = _notes.FirstOrDefault(n => string.Equals(n.Note.RelativePath, titleOrPath, StringComparison.OrdinalIgnoreCase))
                   ?? _notes.FirstOrDefault(n => string.Equals(n.Title, titleOrPath, StringComparison.OrdinalIgnoreCase));
        if (note is null)
        {
            return false;
        }

        Filter.Text = "";
        ShowView("notes");
        SelectNoteQuietly(note);
        NotesList.ScrollIntoView(note);
        return true;
    }

    /// <summary>
    /// A link to a note or task that is not in the project (renamed, deleted, or elsewhere in the vault): said here,
    /// instead of handing the "note:"/"task:" link to the system, which has no app for it. Always handled (true).
    /// </summary>
    private bool NoteNotFound(string titleOrId)
    {
        _ = Settings.Dialogs.ShowMessageAsync(this,
            $"«{titleOrId}» non è tra le note e i task del progetto: forse è stato rinominato o spostato. Cercalo in Obsidian o con Ctrl+K.");
        return true;
    }

    private void OnBacklinkClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: NoteView note })
        {
            BuildNotesList(NotesList.SelectedItem as NoteView, reveal: note); // its folder may be folded
            NotesList.SelectedItem = note;
            NotesList.ScrollIntoView(note);
        }
    }

    private void OnEditNoteClick(object? sender, RoutedEventArgs e)
    {
        if (NotesList.SelectedItem is NoteView note)
        {
            StartEditingNote(note);
        }
    }

    /// <summary>Opens the editor on <paramref name="note"/>, with its text or a recovered draft's (then unsaved from the start).</summary>
    private void StartEditingNote(NoteView note, string? text = null)
    {
        _editedNote = note;
        _editedNoteOriginal = note.Note.Content.Replace("\r\n", "\n");
        NoteEditor.Text = text ?? _editedNoteOriginal;
        SetNoteEditing(true);
        UpdateNoteTitle();
        NoteDraftBar.IsVisible = false;
        NoteEditor.Focus();
    }

    // ---- Unsaved changes: the dot in the title, and the draft saved while typing --------------------------------

    private readonly NoteDrafts _drafts = new(Path.Combine(SettingsStore.Folder, "note-drafts"));
    private DispatcherTimer? _draftTimer;

    private bool NoteIsDirty => _editedNote is not null && (NoteEditor.Text ?? "") != _editedNoteOriginal;

    /// <summary>"● Title" while the note being edited has changes not saved yet.</summary>
    private void UpdateNoteTitle()
    {
        var title = (_editedNote ?? NotesList.SelectedItem as NoteView)?.Title ?? "";
        NoteTitle.Text = NoteIsDirty ? "● " + title : title;
        ToolTip.SetTip(NoteTitle, NoteIsDirty ? "Modifiche non salvate (Ctrl+S per salvare)" : null);
    }

    /// <summary>While typing: the dot, and (a moment after the last key) the draft on disk.</summary>
    private void OnNoteEditorTextChanged()
    {
        UpdateNoteTitle();
        if (_draftTimer is null)
        {
            _draftTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(800) };
            _draftTimer.Tick += (_, _) =>
            {
                _draftTimer.Stop();
                if (_editedNote is { } note)
                {
                    _drafts.Save(FullPath(note.Note.RelativePath), _editedNoteOriginal, NoteEditor.Text ?? "");
                }
            };
        }

        _draftTimer.Stop();
        _draftTimer.Start();
    }

    /// <summary>Reading a note with a draft left from an edit not closed (a crash, a shutdown): offer to recover it.</summary>
    private void UpdateDraftBar(NoteView? note)
    {
        var draft = note is null || _editedNote is not null ? null : _drafts.Load(FullPath(note.Note.RelativePath));
        if (draft is not null && draft.Text == note!.Note.Content.Replace("\r\n", "\n"))
        {
            _drafts.Delete(draft.NotePath); // the note already says what the draft says
            draft = null;
        }

        NoteDraftBar.IsVisible = draft is not null;
        if (draft is null)
        {
            return;
        }

        var changed = draft.Original != note!.Note.Content.Replace("\r\n", "\n");
        NoteDraftText.Text = $"Bozza non salvata del {draft.SavedAt.ToString("d MMM 'alle' H:mm", Italian)}"
                             + (changed ? ": nel frattempo la nota è cambiata, recuperandola sostituisci la versione attuale." : ".");
    }

    private void OnRecoverDraftClick(object? sender, RoutedEventArgs e)
    {
        if (NotesList.SelectedItem is NoteView note && _drafts.Load(FullPath(note.Note.RelativePath)) is { } draft)
        {
            StartEditingNote(note, draft.Text);
        }
    }

    private async void OnDiscardDraftClick(object? sender, RoutedEventArgs e)
    {
        if (NotesList.SelectedItem is NoteView note
            && await Settings.Dialogs.ConfirmAsync(this, $"Elimino la bozza non salvata di «{note.Title}»?", "Elimina la bozza"))
        {
            _drafts.Delete(FullPath(note.Note.RelativePath));
            UpdateDraftBar(note);
        }
    }

    private async void OnSaveNoteClick(object? sender, RoutedEventArgs e)
    {
        if (_editedNote is { } note
            && await WriteAsync(() => VaultWriter.Save(FullPath(note.Note.RelativePath), note.Note.Content, NoteEditor.Text ?? "")))
        {
            StopEditingNote();
            ShowToast("💾 Nota salvata");
        }
    }

    private void OnCancelNoteClick(object? sender, RoutedEventArgs e) => _ = CancelNoteEditAsync();

    /// <summary>"Annulla" or Esc in the note editor: with unsaved changes, asks before throwing them away.</summary>
    private async Task CancelNoteEditAsync()
    {
        if (_editedNote is not { } note)
        {
            return;
        }

        if ((NoteEditor.Text ?? "") != _editedNoteOriginal
            && !await Settings.Dialogs.ConfirmAsync(this,
                $"Ci sono modifiche non salvate alla nota «{note.Title}». Le scarto?", "Scarta le modifiche"))
        {
            NoteEditor.Focus();
            return;
        }

        if (_editedNote == note)
        {
            StopEditingNote();
        }
    }

    /// <summary>What is being typed and not saved yet, in the note editor or the card editor; null when nothing is.</summary>
    private string? UnsavedEdit =>
        _editedNote is { } note && (NoteEditor.Text ?? "") != _editedNoteOriginal ? $"alla nota «{note.Title}»"
        : _editingCard && _selected is { } card && (CardEditor.Text ?? "") != card.Item.Raw ? "alla voce"
        : SheetDirty ? "alla scheda del task"
        : null;

    /// <summary>Set once the user agreed to throw the edit away, so the second Close goes through.</summary>
    private bool _discardOnClose;

    /// <summary>
    /// Closing the window (X, Alt+F4) with unsaved changes asks first. Quitting Buddy or shutting the system down does not:
    /// a dialog there would block the exit.
    /// </summary>
    private async void OnWindowClosing(object? sender, WindowClosingEventArgs e)
    {
        if (_discardOnClose || e.IsProgrammatic || e.CloseReason != WindowCloseReason.WindowClosing
            || UnsavedEdit is not { } what)
        {
            return;
        }

        e.Cancel = true;
        if (await Settings.Dialogs.ConfirmAsync(this, $"Ci sono modifiche non salvate {what}. Chiudo e le scarto?", "Chiudi e scarta"))
        {
            _discardOnClose = true;
            _draftTimer?.Stop();
            if (_editedNote is { } note)
            {
                _drafts.Delete(FullPath(note.Note.RelativePath)); // thrown away on purpose: nothing to recover
            }

            Close();
        }
    }

    /// <summary>Closes the editor (saved, or discarded on purpose): its draft goes too.</summary>
    private void StopEditingNote()
    {
        _draftTimer?.Stop();
        if (_editedNote is { } note)
        {
            _drafts.Delete(FullPath(note.Note.RelativePath));
        }

        _editedNote = null;
        SetNoteEditing(false);
        UpdateNoteTitle();
        AfterEdit();
    }

    private void SetNoteEditing(bool editing)
    {
        NoteEditorPanel.IsVisible = editing;
        NoteScroller.IsVisible = !editing;
        EditNoteButton.IsVisible = !editing;
        RenameNoteButton.IsVisible = !editing && CanManageSelectedNote;
        DeleteNoteButton.IsVisible = !editing && CanManageSelectedNote;
        if (editing)
        {
            UpdateNotePreview();
        }

        SaveNoteButton.IsVisible = editing;
        CancelNoteButton.IsVisible = editing;
        NotesList.IsEnabled = !editing;
    }

    /// <summary>Flow notes (To-Do, Scheda progetto…) are not renamed or deleted from here: the flow relies on their names.</summary>
    private bool CanManageSelectedNote => NotesList.SelectedItem is NoteView note && !NoteFiles.IsFlowNote(note.Note.RelativePath);

    private async void OnRenameNoteClick(object? sender, RoutedEventArgs e)
    {
        if (NotesList.SelectedItem is not NoteView note
            || await Settings.Dialogs.AskAsync(this, "Rinomina nota", "Nuovo titolo (i link alla nota vengono aggiornati):", note.Title) is not { } title)
        {
            return;
        }

        var renamed = note.Note.RelativePath;
        if (await WriteAsync(() => renamed = NoteFiles.Rename(_settings.ProjectPath, note.Note.RelativePath, title)))
        {
            _vault.Refresh();
            Reload();
            OpenInNotesView(renamed);
        }
    }

    private async void OnDeleteNoteClick(object? sender, RoutedEventArgs e)
    {
        if (await DeleteSelectedVaultFileAsync())
        {
            return;
        }

        if (NotesList.SelectedItem is not NoteView note
            || !await Settings.Dialogs.ConfirmAsync(this,
                $"Eliminare la nota «{note.Title}»? Finisce nel cestino del vault (.trash), da cui si può recuperare.", "Elimina"))
        {
            return;
        }

        if (await WriteAsync(() => NoteFiles.Delete(_settings.ProjectPath, note.Note.RelativePath)))
        {
            _vault.Refresh();
            Reload();
        }
    }

    private void OnOpenSelectedNoteClick(object? sender, RoutedEventArgs e)
    {
        if (OpenSelectedVaultFile())
        {
            return;
        }

        if (NotesList.SelectedItem is NoteView note)
        {
            OpenInObsidian(note.Note.RelativePath);
        }
    }

    private void OnRevealSelectedNoteClick(object? sender, RoutedEventArgs e)
    {
        if (RevealSelectedVaultFile())
        {
            return;
        }

        if (NotesList.SelectedItem is NoteView note)
        {
            Shell.Reveal(FullPath(note.Note.RelativePath));
        }
    }
}
