using Avalonia.Controls;
using Avalonia.Interactivity;
using Buddy.Core.Chat;

namespace Buddy.App.Chat;

/// <summary>
/// The buttons on the messages: permissions, pins, notes from answers, actions, sources, follow-ups.
/// </summary>
public partial class ChatView
{
    private void OnAllowClick(object? sender, RoutedEventArgs e) => ((sender as Control)?.DataContext as PermissionEntry)?.Allow();

    private void OnDenyClick(object? sender, RoutedEventArgs e) => ((sender as Control)?.DataContext as PermissionEntry)?.Deny();

    private void OnAnswerClick(object? sender, RoutedEventArgs e) => ((sender as Control)?.DataContext as PermissionEntry)?.Answer();

    private void OnSkipQuestionsClick(object? sender, RoutedEventArgs e) => ((sender as Control)?.DataContext as PermissionEntry)?.Skip();

    // ---- Pins and notes from answers --------------------------------------------------------------------------

    private void UpdatePinned()
    {
        var pinned = _conversation.Pinned;
        PinnedList.ItemsSource = pinned;
        PinnedList.IsVisible = pinned.Count > 0;
    }

    private void OnPinClick(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is ChatEntry entry)
        {
            _conversation.TogglePin(entry);
        }
    }

    private void OnUnpinClick(object? sender, RoutedEventArgs e) => OnPinClick(sender, e);

    /// <summary>A pinned line: back to the message in the chat.</summary>
    private void OnPinnedClick(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is ChatEntry entry && EntriesList.ContainerFromItem(entry) is Control container)
        {
            _stickToEnd = false;
            container.BringIntoView();
        }
    }

    /// <summary>"💾": asks the title and the page, then writes the answer as a note in Pagine/&lt;page&gt;/.</summary>
    private async void OnSaveAsNoteClick(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is not ChatEntry entry)
        {
            return;
        }

        var pages = Buddy.Core.Vault.CustomPages.List(_settings.ProjectPath);
        var values = await Buddy.App.Settings.Dialogs.FormAsync(TopLevel.GetTopLevel(this) as Window, "Salva come nota",
            new Buddy.App.Settings.Dialogs.Field("Titolo della nota", entry.Headline.TrimEnd('…', '.', ':'), Required: true),
            new Buddy.App.Settings.Dialogs.Field(
                $"Pagina (cartella in Pagine/; esistenti: {(pages.Count == 0 ? "nessuna" : string.Join(", ", pages))})",
                Conversation.AnswersPage));
        if (values is not null)
        {
            _conversation.SaveAsNote(entry, values[0], values[1]);
        }
    }

    /// <summary>A button under a message: the message is the nearest ancestor holding a chat entry.</summary>
    private async void OnActionClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control { DataContext: ChatAction action } control)
        {
            return;
        }

        var entry = Avalonia.LogicalTree.LogicalExtensions.GetLogicalAncestors(control)
            .OfType<Control>().Select(c => c.DataContext).OfType<ChatEntry>().FirstOrDefault();
        if (entry is not null)
        {
            ScrollToEnd(force: true);
            await _conversation.RunActionAsync(entry, action);
        }
    }

    /// <summary>
    /// A message's links of the buddy's own: "buddy:riapri/ID" (a saved conversation found by the search) reopens it.
    /// Everything else opens as before.
    /// </summary>
    /// <summary>A source chip: the note opens (a saved conversation reopens in the chat).</summary>
    private void OnSourceChipClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control { DataContext: SourceChip chip })
        {
            return;
        }

        if (chip.Link.StartsWith(Buddy.Core.Context.SearchSources.ConversationLinkPrefix, StringComparison.OrdinalIgnoreCase))
        {
            ScrollToEnd(force: true);
            _ = _conversation.SendAsync("/riapri " + chip.Link[Buddy.Core.Context.SearchSources.ConversationLinkPrefix.Length..]);
        }
        else if (!chip.Link.StartsWith("note:", StringComparison.OrdinalIgnoreCase) && !chip.Link.StartsWith("task:", StringComparison.OrdinalIgnoreCase))
        {
            Shell.Open(chip.Link);
        }
    }

    /// <summary>✕ on a source chip: that note had nothing to do with the answer.</summary>
    private async void OnSourceChipVoteClick(object? sender, RoutedEventArgs e)
    {
        // Sent as is, not as one of the answer's actions: its 👍 / 👎 and the other chips stay votable.
        if (sender is Control { DataContext: SourceChip { VoteCommand: { } command } } control)
        {
            control.IsEnabled = false;
            control.Opacity = 0.3;
            await _conversation.SendAsync(command);
        }
    }

    private void OnMessageMarkdownLoaded(object? sender, RoutedEventArgs e)
    {
        if (sender is MarkdownView view && view.LinkHandler is null)
        {
            view.LinkHandler = link =>
            {
                if (!link.StartsWith(Buddy.Core.Context.SearchSources.ConversationLinkPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }

                ScrollToEnd(force: true);
                _ = _conversation.SendAsync("/riapri " + link[Buddy.Core.Context.SearchSources.ConversationLinkPrefix.Length..]);
                return true;
            };
        }
    }

    private async void OnExplainItClick(object? sender, RoutedEventArgs e)
    {
        ScrollToEnd(force: true);
        await _conversation.ExplainItAsync();
    }

    private async void OnFollowUpClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: ChatEntry entry, Tag: string label }
            && Conversation.FollowUps.FirstOrDefault(f => f.Label == label).Request is { } request)
        {
            ScrollToEnd(force: true);
            await _conversation.FollowUpAsync(entry, request);
        }
    }

    private async void OnEscalateClick(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is ChatEntry entry)
        {
            await _conversation.EscalateAsync(entry);
        }
    }
}
