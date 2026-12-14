using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Buddy.Core.Vault;

namespace Buddy.App.Project;

/// <summary>Several cards at once: chosen with Ctrl+click, then a priority, a tag or a column for all (one Annulla).</summary>
public partial class ProjectWindow
{
    /// <summary>The marked cards' keys (<see cref="CardView.Key"/>), kept across re-renders.</summary>
    private readonly HashSet<string> _marked = new(StringComparer.Ordinal);

    internal void ToggleMark(CardView card)
    {
        card.IsMarked = !card.IsMarked;
        if (card.IsMarked)
        {
            _marked.Add(card.Key);
        }
        else
        {
            _marked.Remove(card.Key);
        }

        ShowMarkBar();
    }

    private List<CardView> MarkedCards() => _cards.Where(c => c.IsMarked).ToList();

    /// <summary>After a re-render: the cards still there stay marked, the others are forgotten.</summary>
    private void RestoreMarks()
    {
        if (_marked.Count == 0)
        {
            ShowMarkBar();
            return;
        }

        foreach (var card in _cards)
        {
            card.IsMarked = _marked.Contains(card.Key);
        }

        _marked.IntersectWith(_cards.Select(c => c.Key));
        ShowMarkBar();
    }

    internal void ClearMarks()
    {
        foreach (var card in _cards)
        {
            card.IsMarked = false;
        }

        _marked.Clear();
        ShowMarkBar();
    }

    private void ShowMarkBar()
    {
        var count = _cards.Count(c => c.IsMarked);
        MarkBar.IsVisible = count > 0;
        MarkText.Text = count == 1 ? "1 card selezionata" : $"{count} card selezionate";
    }

    /// <summary>The same change on each marked card, offered back as one undo.</summary>
    private async Task ChangeMarkedAsync(Func<CardView, string> change, string message)
    {
        var cards = MarkedCards().Where(c => c.Item.Raw.Length > 0).ToList();
        var undos = new List<MoveUndo>();
        var written = await WriteAsync(() =>
        {
            foreach (var card in cards)
            {
                var text = change(card);
                if (text != card.Item.Raw)
                {
                    var path = FullPath(card.Column.NotePath);
                    undos.Add(MoveUndo.Edit(path, message, () => VaultWriter.ReplaceBlock(path, card.Item.Raw, text)));
                }
            }
        });
        if (undos.Count > 0)
        {
            AfterEdit();
            OfferUndo(MoveUndo.Combine(message, undos)); // also what was written before a failure
        }

        _ = written;
    }

    private async void OnMarkPriorityClick(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.Tag is string priority)
        {
            var count = MarkedCards().Count;
            await ChangeMarkedAsync(c => ItemFields.Set(c.Item.Raw, "priorita", priority), $"Priorità {priority} a {count} card");
        }
    }

    private async void OnMarkTagClick(object? sender, RoutedEventArgs e)
    {
        var tag = await Settings.Dialogs.AskAsync(this, "Tag", "Il tag da aggiungere alle card selezionate (es. bug):", "");
        if (string.IsNullOrWhiteSpace(tag))
        {
            return;
        }

        tag = tag.Trim().TrimStart('#');
        var count = MarkedCards().Count;
        await ChangeMarkedAsync(c =>
        {
            var tags = c.Item.TagList.ToList();
            if (tags.Contains(tag, StringComparer.OrdinalIgnoreCase))
            {
                return c.Item.Raw;
            }

            tags.Add(tag);
            return ItemFields.Set(c.Item.Raw, "tag", string.Join(", ", tags));
        }, $"Tag {tag} a {count} card");
    }

    /// <summary>"➡ Sposta in…": the columns, each moving every marked card there (cards already in it stay).</summary>
    private void OnMarkMoveClick(object? sender, RoutedEventArgs e)
    {
        if (_board is null)
        {
            return;
        }

        var menu = new ContextMenu { Placement = PlacementMode.TopEdgeAlignedLeft, PlacementTarget = MarkMoveButton };
        foreach (var column in _board.Columns.Where(c => Flow.Board.Contains(c.Key) || c.Key is "attesa" or "fatti" or "rifiutati"))
        {
            var item = new MenuItem { Header = column.Title };
            item.Click += async (_, _) => await MoveMarkedAsync(column);
            menu.Items.Add(item);
        }

        // A ContextMenu, not a MenuFlyout: the flyout does not open on X11.
        MarkMoveButton.ContextMenu = menu;
        menu.Open(MarkMoveButton);
    }

    private async Task MoveMarkedAsync(BoardColumn target)
    {
        var cards = MarkedCards().Where(c => c.Column.Key != target.Key && c.Item.Raw.Length > 0).ToList();
        var undos = new List<MoveUndo>();
        await WriteAsync(() =>
        {
            foreach (var card in cards)
            {
                undos.Add(BoardMoves.MoveWithUndo(_settings.ProjectPath, card.Column, card.Item, target));
            }
        });
        if (undos.Count > 0)
        {
            ClearMarks();
            AfterEdit();
            OfferUndo(MoveUndo.Combine($"Spostate {undos.Count} card → {target.Title}", undos));
        }
    }

    private void OnMarkClearClick(object? sender, RoutedEventArgs e) => ClearMarks();

    /// <summary>Double click on a card's title on the board: a box in place of the text, to rename it without the panel.</summary>
    private void OnCardTitleDoubleTapped(object? sender, TappedEventArgs e)
    {
        if ((sender as Control)?.DataContext is CardView card && QuickEditable(card) && !_editingCard)
        {
            e.Handled = true;
            CloseDetail(); // the two clicks opened and closed it: the box is the only thing that changes
            card.IsRenaming = true;
        }
    }

    private void OnCardRenameShown(object? sender, Avalonia.VisualTreeAttachmentEventArgs e)
    {
        if (sender is TextBox { DataContext: CardView { IsRenaming: true } } box)
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                box.Focus();
                box.SelectAll();
            });
        }
    }

    private async void OnCardRenameKeyDown(object? sender, KeyEventArgs e)
    {
        if (sender is not TextBox { DataContext: CardView card } box)
        {
            return;
        }

        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            card.IsRenaming = false;
        }
        else if (e.Key == Key.Enter)
        {
            e.Handled = true;
            await FinishRenameAsync(card, box.Text);
        }
    }

    private async void OnCardRenameLostFocus(object? sender, RoutedEventArgs e)
    {
        if (sender is TextBox { DataContext: CardView { IsRenaming: true } card } box)
        {
            await FinishRenameAsync(card, box.Text);
        }
    }

    internal async Task FinishRenameAsync(CardView card, string? text)
    {
        card.IsRenaming = false;
        var title = string.Join(' ', (text ?? "").Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries));
        if (title.Length > 0 && title != card.Item.Title)
        {
            await ChangeCardAsync(card, entry => entry with { Title = title }, "rinominata");
        }
    }

    /// <summary>"➡ Sposta in…" for the open card (M): the columns it can go to.</summary>
    private void ShowMoveMenu(CardView card)
    {
        if (_board is null)
        {
            return;
        }

        var menu = new ContextMenu { Placement = PlacementMode.Pointer };
        foreach (var column in _board.Columns.Where(c => c.Key != card.Column.Key && CanDrop(card, c.Key)))
        {
            var item = new MenuItem { Header = column.Title };
            item.Click += async (_, _) =>
            {
                if (card.Column.Key == "appunti")
                {
                    await PromoteAppuntoAsync(card, column.Key);
                }
                else if (column.Key is "fatti" or "rifiutati")
                {
                    await CloseWithSkillAsync(card, column.Key);
                }
                else
                {
                    await MoveCardAsync(card, column.Key);
                }
            };
            menu.Items.Add(item);
        }

        // A ContextMenu, not a MenuFlyout: the flyout does not open on X11.
        menu.Open(DetailTitle);
    }
}
