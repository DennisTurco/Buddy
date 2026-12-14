using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace Buddy.App.Project;

/// <summary>
/// Suggestions under a text field while typing: the people of the Persone page (the word being typed, in a list
/// separated by commas) and, after "[[", the titles of the notes. ↑/↓ choose, Enter or Tab take it, Esc closes the
/// list only. So a name or a link is written as the vault knows it, and it connects.
/// </summary>
public static class Completion
{
    private const int MaxShown = 8;

    /// <param name="people">Names to suggest for the word being typed; null: none.</param>
    /// <param name="notes">Note titles to suggest after "[["; null: none.</param>
    public static void Attach(TextBox box, IReadOnlyList<string>? people, IReadOnlyList<string>? notes)
    {
        if (people is not { Count: > 0 } && notes is not { Count: > 0 })
        {
            return;
        }

        var list = new ListBox { MaxHeight = 220, MinWidth = 220, Classes = { "completion" } };
        var popup = new Popup
        {
            Child = new Border { Child = list, Padding = new Thickness(2), CornerRadius = new CornerRadius(6), Classes = { "completion" } },
            PlacementTarget = box,
            Placement = PlacementMode.BottomEdgeAlignedLeft,
            IsLightDismissEnabled = true,
        };
        // The popup lives next to the box (a Popup needs a place in the tree), taking no room.
        void Place()
        {
            if (popup.Parent is null && box.Parent is Panel panel)
            {
                panel.Children.Insert(panel.Children.IndexOf(box) + 1, popup);
            }
        }

        Place();
        box.AttachedToVisualTree += (_, _) => Place();

        // What is being completed: the start of the text to replace and the partial word.
        (int Start, string Typed, bool Link)? current = null;

        void Refresh()
        {
            current = Token(box.Text ?? "", box.CaretIndex, people is { Count: > 0 }, notes is { Count: > 0 });
            if (current is not { } token)
            {
                popup.IsOpen = false;
                return;
            }

            var source = token.Link ? notes! : people!;
            var matches = source
                .Where(s => s.Contains(token.Typed, StringComparison.CurrentCultureIgnoreCase) && !s.Equals(token.Typed, StringComparison.CurrentCultureIgnoreCase))
                .OrderBy(s => s.StartsWith(token.Typed, StringComparison.CurrentCultureIgnoreCase) ? 0 : 1).ThenBy(s => s.Length)
                .Take(MaxShown).ToList();
            list.ItemsSource = matches;
            list.SelectedIndex = matches.Count > 0 ? 0 : -1;
            popup.IsOpen = matches.Count > 0 && box.IsFocused;
        }

        void Take()
        {
            if (current is not { } token || list.SelectedItem is not string chosen)
            {
                return;
            }

            var text = box.Text ?? "";
            var end = token.Start + token.Typed.Length;
            var insert = token.Link ? chosen + "]]" : chosen;
            // A link already closed after the caret: do not add a second "]]".
            if (token.Link && text[end..].StartsWith("]]", StringComparison.Ordinal))
            {
                insert = chosen;
            }

            box.Text = text[..token.Start] + insert + text[end..];
            box.CaretIndex = token.Start + insert.Length + (insert == chosen && token.Link ? 2 : 0);
            popup.IsOpen = false;
        }

        box.TextChanged += (_, _) => Refresh();
        box.LostFocus += (_, _) => popup.IsOpen = false;
        list.Tapped += (_, _) =>
        {
            Take();
            box.Focus();
        };
        box.AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            if (!popup.IsOpen || list.ItemCount == 0)
            {
                return;
            }

            switch (e.Key)
            {
                case Key.Down:
                    list.SelectedIndex = (list.SelectedIndex + 1) % list.ItemCount;
                    e.Handled = true;
                    break;
                case Key.Up:
                    list.SelectedIndex = (list.SelectedIndex - 1 + list.ItemCount) % list.ItemCount;
                    e.Handled = true;
                    break;
                case Key.Enter or Key.Tab when !e.KeyModifiers.HasFlag(KeyModifiers.Control):
                    Take();
                    e.Handled = true;
                    break;
                case Key.Escape:
                    popup.IsOpen = false;
                    e.Handled = true; // closes the list, not the form
                    break;
            }
        }, RoutingStrategies.Tunnel);
    }

    /// <summary>
    /// The word to complete at <paramref name="caret"/>: after an unclosed "[[" a note title (any characters), else the
    /// person's name being typed (since the last comma or the start); null when there is nothing to suggest.
    /// </summary>
    internal static (int Start, string Typed, bool Link)? Token(string text, int caret, bool people, bool notes)
    {
        caret = Math.Clamp(caret, 0, text.Length);
        var before = text[..caret];
        var open = before.LastIndexOf("[[", StringComparison.Ordinal);
        if (notes && open >= 0 && before.IndexOf("]]", open, StringComparison.Ordinal) < 0 && !before[open..].Contains('\n'))
        {
            var typed = before[(open + 2)..];
            return typed.Contains('|') ? null : (open + 2, typed, true);
        }

        if (!people || text.Contains('\n'))
        {
            return null; // names only in one-line fields: in a text the words are not names
        }

        var start = before.LastIndexOf(',') + 1;
        while (start < before.Length && before[start] == ' ')
        {
            start++;
        }

        var word = before[start..];
        return word.Trim().Length >= 1 ? (start, word, false) : null;
    }
}
