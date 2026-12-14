using Avalonia.Controls;
using Avalonia.Input;

namespace Buddy.App.Project;

/// <summary>
/// The window's keyboard shortcuts (Esc, Ctrl+F, Ctrl+K, Ctrl+1…9, Alt+← / Alt+→…).
/// </summary>
public partial class ProjectWindow
{
    /// <summary>
    /// Esc: leave the edit, then the side panel, then the window (in the chat: close the chat). Ctrl+F search, Ctrl+N
    /// new appunto, Ctrl+Z undo the last card moved, Ctrl+1…9 the side bar's pages, Ctrl+S save the note being edited, Ctrl+J open or close the chat, Ctrl+E edit the open card, ↑/↓ the card above or below,
    /// Ctrl+B hide or show the side bar, Ctrl+Shift+B the notes list.
    /// </summary>
    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        var ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        var alt = e.KeyModifiers == KeyModifiers.Alt;
        switch (e.Key)
        {
            // Alt+← / Alt+→: back and forward between pages, like the mouse's side buttons.
            case Key.Left when alt:
                e.Handled = GoBack();
                break;
            case Key.Right when alt:
                e.Handled = GoForward();
                break;
            case Key.K when ctrl:
                OpenPalette();
                break;
            case Key.Z when ctrl && _undo is not null && (BoardPage.IsVisible || ArchiveView.IsVisible || Detail.IsVisible)
                                 && TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is not TextBox:
                _ = UndoMoveAsync();
                e.Handled = true;
                break;
            case Key.Escape when Palette.IsVisible:
                ClosePalette();
                break;
            case Key.Escape when ChatHasFocus:
                HideChat();
                break;
            case Key.J when ctrl:
                ToggleChat();
                break;
            // Ctrl+B side bar, Ctrl+Shift+B notes list (in the note editor Ctrl+B is bold, and wins).
            case Key.B when ctrl && e.KeyModifiers.HasFlag(KeyModifiers.Shift):
                ToggleNotesList();
                break;
            case Key.B when ctrl:
                ToggleSideBar();
                break;
            case Key.Escape when PageFindBar.IsVisible:
                ClosePageFind();
                break;
            case Key.Escape when _editedNote is not null:
                _ = CancelNoteEditAsync();
                break;
            case Key.Escape when _editingCard:
                _ = CancelCardEditAsync();
                break;
            case Key.Escape when MarkBar.IsVisible:
                ClearMarks();
                break;
            case Key.Escape when PageDetail.IsVisible:
                ClosePageDetail();
                break;
            case Key.Escape when Detail.IsVisible:
                _ = CloseDetailAsync();
                break;
            case Key.Escape:
                Close();
                break;
            case Key.F when ctrl && !e.KeyModifiers.HasFlag(KeyModifiers.Shift) && PageFindAvailable:
                OpenPageFind();
                break;
            case Key.F when ctrl:
                Filter.Focus();
                Filter.SelectAll();
                break;
            case Key.I when ctrl:
                OnIdeasClick(null, e);
                break;
            case Key.Down or Key.Up when !ctrl && Detail.IsVisible && !_editingCard && FocusManager?.GetFocusedElement() is not TextBox:
                SelectNeighbour(e.Key == Key.Down ? 1 : -1);
                e.Handled = true;
                break;
            // The open card, without the mouse: 1/2/3 priority, T timer, D duplicate, M move, N a note.
            case Key.D1 or Key.D2 or Key.D3 or Key.NumPad1 or Key.NumPad2 or Key.NumPad3 or Key.T or Key.D or Key.M or Key.N
                when e.KeyModifiers == KeyModifiers.None && Detail.IsVisible && !_editingCard && _selected is { } open
                     && FocusManager?.GetFocusedElement() is not TextBox:
                switch (e.Key)
                {
                    case Key.D1 or Key.D2 or Key.D3 or Key.NumPad1 or Key.NumPad2 or Key.NumPad3 when QuickPriority.IsVisible:
                        var priority = "P" + (e.Key is Key.D1 or Key.NumPad1 ? 1 : e.Key is Key.D2 or Key.NumPad2 ? 2 : 3);
                        _ = ChangeSelectedAsync(entry => entry with { Priority = priority }, "priorità " + priority);
                        break;
                    case Key.T when CardTimerButton.IsVisible:
                        OnCardTimerClick(null, e);
                        break;
                    case Key.D when CardDuplicateButton.IsVisible:
                        OnCardDuplicateClick(null, e);
                        break;
                    case Key.M:
                        ShowMoveMenu(open);
                        break;
                    case Key.N when CardNoteBox.IsVisible:
                        CardNoteBox.Focus();
                        break;
                }

                break;
            case Key.E when ctrl && Detail.IsVisible && !_editingCard && _selected is not null:
                _ = EditSelectedAsync(); // the open card's form, without reaching for the mouse
                break;
            case Key.N when ctrl:
                QuickNote.Focus();
                break;
            case Key.F1:
                _ = ShowShortcutsAsync();
                break;
            case Key.S when ctrl && _editedNote is not null:
                OnSaveNoteClick(null, e);
                break;
            case >= Key.D1 and <= Key.D9 when ctrl:
                if (_navOrder.ElementAtOrDefault(e.Key - Key.D1) is { } page)
                {
                    ShowView(page);
                }

                break;
            default:
                return;
        }

        e.Handled = true;
    }

    /// <summary>The window's shortcuts, with ? or F1: many, and none of them visible on screen.</summary>
    internal const string ShortcutsText = """
        Ovunque
          Ctrl+K   cerca tutto (note, task, pagine, comandi)
          Ctrl+F   cerca nella pagina
          Ctrl+N   nuovo appunto (anche #tag, p1, @persona)
          Ctrl+I   nuove idee
          Ctrl+J   apri o chiudi la chat
          Ctrl+B   nascondi la barra laterale · Ctrl+Shift+B l'elenco delle note
          Ctrl+1…9 le pagine della barra laterale
          Alt+← / Alt+→   pagina precedente / successiva
          Esc      chiude quello che è aperto
          ? o F1   questo elenco

        Card aperta
          Ctrl+E   modifica
          ↑ / ↓    card sopra / sotto
          Ctrl+Z   annulla l'ultimo spostamento o modifica
          1 / 2 / 3   priorità P1 / P2 / P3
          T        avvia o ferma il timer
          D        duplica
          M        sposta in un'altra colonna
          N        scrivi una nota sulla card
          doppio clic sul titolo   rinomina (anche sulla Bacheca)
          Ctrl+clic   seleziona più card (priorità, tag o colonna a tutte)

        Note e moduli
          Ctrl+S       salva la nota
          Ctrl+Invio   salva il modulo
          [[           suggerisce le note · in un campo nome, le persone
        """;

    private Task ShowShortcutsAsync() => Settings.Dialogs.ShowMessageAsync(this, ShortcutsText, "Scorciatoie");

    /// <summary>"?" typed outside a text field: the shortcuts (the key differs by keyboard layout, the text does not).</summary>
    private void OnWindowTextInput(object? sender, TextInputEventArgs e)
    {
        if (e.Text == "?" && FocusManager?.GetFocusedElement() is not TextBox)
        {
            e.Handled = true;
            _ = ShowShortcutsAsync();
        }
    }
}
