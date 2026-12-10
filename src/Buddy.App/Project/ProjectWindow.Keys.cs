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
    /// new appunto, Ctrl+Z undo the last card moved, Ctrl+1…4 views, Ctrl+S save the note being edited, Ctrl+J open or close the chat,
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
            case Key.Z when ctrl && _undo is not null && BoardPage.IsVisible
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
            case Key.N when ctrl:
                QuickNote.Focus();
                break;
            case Key.S when ctrl && _editedNote is not null:
                OnSaveNoteClick(null, e);
                break;
            case >= Key.D1 and <= Key.D9 when ctrl:
                ShowView(Views[e.Key - Key.D1].Key);
                break;
            default:
                return;
        }

        e.Handled = true;
    }
}
