using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Buddy.Core.Chat;

namespace Buddy.App.Chat;

/// <summary>
/// Search in the chat (Ctrl+F): the hits, moving between them and the search box.
/// </summary>
public partial class ChatView
{
    // ---- Search (Ctrl+F) --------------------------------------------------------------------------------------

    private List<ChatEntry> _hits = [];
    private int _hit = -1;

    private void OpenSearch()
    {
        SearchBar.IsVisible = true;
        SearchBox.Focus();
        SearchBox.SelectAll();
        UpdateSearch();
    }

    private void CloseSearch()
    {
        SearchBar.IsVisible = false;
        foreach (var entry in _hits)
        {
            entry.IsHighlighted = false;
        }

        _hits = [];
        _hit = -1;
        Input.Focus();
    }

    /// <summary>Every message containing the text is outlined; the count shows where the current one is.</summary>
    private void UpdateSearch()
    {
        foreach (var entry in _hits)
        {
            entry.IsHighlighted = false;
        }

        var query = SearchBox.Text?.Trim() ?? "";
        _hits = query.Length == 0 ? [] : _conversation.VisibleEntries.Where(e => e.Text.Contains(query, StringComparison.CurrentCultureIgnoreCase)).ToList();
        foreach (var entry in _hits)
        {
            entry.IsHighlighted = true;
        }

        _hit = _hits.Count == 0 ? -1 : _hits.Count - 1; // the most recent first, as one usually looks back
        ShowHit();
    }

    private void MoveHit(int step)
    {
        if (_hits.Count == 0)
        {
            return;
        }

        _hit = (_hit + step + _hits.Count) % _hits.Count;
        ShowHit();
    }

    private void ShowHit()
    {
        SearchCount.Text = _hits.Count == 0 ? (string.IsNullOrWhiteSpace(SearchBox.Text) ? "" : "0") : $"{_hit + 1}/{_hits.Count}";
        if (_hit < 0)
        {
            return;
        }

        _stickToEnd = false; // stay on the hit even while an answer streams
        if (EntriesList.ContainerFromItem(_hits[_hit]) is Control container)
        {
            container.BringIntoView();
        }
    }

    private void OnSearchKeyDown(object? sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Enter when e.KeyModifiers.HasFlag(KeyModifiers.Shift):
            case Key.Up:
                MoveHit(-1);
                break;
            case Key.Enter:
            case Key.Down:
                MoveHit(1);
                break;
            case Key.Escape:
                CloseSearch();
                break;
            default:
                return;
        }

        e.Handled = true;
    }

    private void OnSearchPreviousClick(object? sender, RoutedEventArgs e) => MoveHit(-1);

    private void OnSearchNextClick(object? sender, RoutedEventArgs e) => MoveHit(1);

    private void OnSearchCloseClick(object? sender, RoutedEventArgs e) => CloseSearch();
}
