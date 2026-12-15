using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Buddy.Core.Vault;

namespace Buddy.App.Project;

/// <summary>
/// The board's tools around the cards: import from the trackers, the open PRs shown on the cards, "＋" on a column,
/// the tags, the ideas, the quick note and the tiles that open a page.
/// </summary>
public partial class ProjectWindow
{
    private static readonly HttpClient JiraHttp = Buddy.Core.SharedHttp.Create(TimeSpan.FromSeconds(30));

    /// <summary>Tests give the trackers instead of reading the settings and the git remote.</summary>
    internal Func<Task<IReadOnlyList<Buddy.Core.Tracker.ITracker>>>? TrackerSource { get; set; }

    /// <summary>Tests pick the cards instead of the dialog.</summary>
    internal Func<TrackerImportWindow, Task<IReadOnlyList<Buddy.Core.Tracker.TrackerIssue>?>>? ShowTrackerImport { get; set; }

    /// <summary>"⬇ Importa": the trackers of this project; one is used at once, with several a menu asks which.</summary>
    private async void OnJiraImportClick(object? sender, RoutedEventArgs e)
    {
        _repo ??= new Buddy.Core.Repo.GitRepo(Microsoft.Extensions.Options.Options.Create(_settings), TimeProvider.System);
        var repo = _repo;
        var trackers = TrackerSource is { } source
            ? await source()
            : await Task.Run(() => Buddy.Core.Tracker.ProjectTrackers.AvailableAsync(_settings, SettingsStore.Folder, JiraHttp, repo));
        switch (trackers.Count)
        {
            case 0:
                await Settings.Dialogs.ShowMessageAsync(this,
                    "Nessun tracker collegato a questo progetto. Le card arrivano da:\n"
                    + "• Jira — indirizzo e token in Impostazioni → Assistente → Jira;\n"
                    + "• issue di GitHub — se il repository è su GitHub (serve gh collegato con «gh auth login»);\n"
                    + "• Azure Boards — token (PAT) in Impostazioni → Assistente → Azure DevOps, progetto dal repository o dalle impostazioni.");
                return;
            case 1:
                await ImportAsync(trackers[0]);
                return;
        }

        var menu = new ContextMenu { Placement = PlacementMode.BottomEdgeAlignedRight, PlacementTarget = JiraImportButton };
        foreach (var tracker in trackers)
        {
            var item = new MenuItem { Header = $"Da {tracker.Name}" };
            item.Click += async (_, _) => await ImportAsync(tracker);
            menu.Items.Add(item);
        }

        // A ContextMenu, not a MenuFlyout: the flyout does not open on X11.
        JiraImportButton.ContextMenu = menu;
        menu.Open(JiraImportButton);
    }

    /// <summary>The cards assigned to you in <paramref name="tracker"/>, the new ones to pick, the picked ones appended to To-Do.</summary>
    internal async Task ImportAsync(Buddy.Core.Tracker.ITracker tracker)
    {
        if (_board?.Columns.FirstOrDefault(c => c.Key == "todo") is not { } todo)
        {
            await Settings.Dialogs.ShowMessageAsync(this, "Nel vault non c'è la nota «To-Do»: le card importate vanno lì.");
            return;
        }

        IReadOnlyList<Buddy.Core.Tracker.TrackerIssue> all;
        JiraImportButton.IsEnabled = false;
        JiraImportButton.Content = "⬇ Importa…";
        try
        {
            all = await Task.Run(() => tracker.AssignedAsync());
        }
        catch (Exception ex) when (ex is Buddy.Core.Tracker.TrackerException or HttpRequestException or TaskCanceledException or UriFormatException
                                       or InvalidOperationException or System.Text.Json.JsonException)
        {
            await Settings.Dialogs.ShowMessageAsync(this, ex is Buddy.Core.Tracker.TrackerException ? ex.Message : $"Non riesco a leggere {tracker.Name}: {ex.Message}");
            return;
        }
        finally
        {
            JiraImportButton.IsEnabled = true;
            JiraImportButton.Content = "⬇ Importa";
        }

        var fresh = Buddy.Core.Tracker.TrackerImport.New(all, _board);
        var window = new TrackerImportWindow(tracker.Name, fresh, all.Count - fresh.Count);
        if (await (ShowTrackerImport?.Invoke(window) ?? window.ShowAndWaitAsync(this)) is not { Count: > 0 } picked)
        {
            return;
        }

        var today = DateOnly.FromDateTime(DateTime.Today);
        if (await WriteAsync(() =>
            {
                foreach (var issue in picked)
                {
                    VaultWriter.AppendItem(FullPath(todo.NotePath), BoardEntries.Sections["todo"], Buddy.Core.Tracker.TrackerImport.ToTask(issue, today));
                }
            }))
        {
            AfterEdit();
        }
    }

    /// <summary>The open PR whose branch or title names the item's task (from the last read, see LoadPullRequestsAsync).</summary>
    private Buddy.Core.Repo.PullRequestInfo? PullRequestOf(BoardItem item) =>
        item.Id is { } id && _prs?.List is { } prs ? prs.FirstOrDefault(p => string.Equals(p.TaskId, id, StringComparison.OrdinalIgnoreCase)) : null;

    private bool _loadingPullRequests;

    /// <summary>
    /// Reads the open PRs and their CI in the background (GitHub or Azure Repos, at most every 3 minutes) and shows
    /// them on the board's cards.
    /// </summary>
    private async Task LoadPullRequestsAsync(bool refresh = false)
    {
        if (_loadingPullRequests || (!refresh && _prs is { } cached && DateTime.Now - cached.At < TimeSpan.FromMinutes(3)))
        {
            return;
        }

        _loadingPullRequests = true;
        try
        {
            _repo ??= new Buddy.Core.Repo.GitRepo(Microsoft.Extensions.Options.Options.Create(_settings), TimeProvider.System);
            var repo = _repo;
            var (list, problem) = PullRequestSource is { } source
                ? await source()
                : await Task.Run(() => Buddy.Core.Tracker.ProjectTrackers.PullRequestsAsync(_settings, SettingsStore.Folder, JiraHttp, repo));
            var changed = _prs is not { } before || !before.List.SequenceEqual(list);
            _prs = (DateTime.Now, list, problem);
            if (changed && list.Count > 0 && _view == "board")
            {
                Render();
            }
        }
        finally
        {
            _loadingPullRequests = false;
        }
    }

    /// <summary>Tests give the PRs instead of asking GitHub or Azure DevOps.</summary>
    internal Func<Task<(IReadOnlyList<Buddy.Core.Repo.PullRequestInfo> List, string? Problem)>>? PullRequestSource { get; set; }

    private async void OnColumnAddClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: ColumnView column })
        {
            await AddEntryAsync(column.Column);
        }
    }

    /// <summary>Tests fill in the form instead of showing it as a dialog.</summary>
    internal Func<EntryFormWindow, Task<NewEntry?>>? ShowEntryForm { get; set; }

    /// <summary>"＋" on a column: the form, then the item written in the column's note in the flow's format.</summary>
    internal async Task AddEntryAsync(BoardColumn column)
    {
        if (_board is null || !BoardEntries.Sections.TryGetValue(column.Key, out var section))
        {
            return;
        }

        var nextId = NextTaskId();
        var knownTags = Tags.Defaults.Select(d => d.Name).Concat(_board.Columns.SelectMany(c => c.Items).SelectMany(i => i.TagList));

        var form = new EntryFormWindow(column.Key, nextId, knownTags, goals: GoalNames())
        {
            LocalAi = LocalAi, People = PeopleNames(), NoteTitles = NoteTitles(), Types = CardTypes(), ParentChoices = ParentChoices(),
        };
        if (await (ShowEntryForm?.Invoke(form) ?? form.ShowAndWaitAsync(this)) is not { } entry)
        {
            return;
        }

        var id = entry.Id.Length > 0 ? entry.Id : nextId;
        var today = DateOnly.FromDateTime(DateTime.Today);
        var text = column.Key switch
        {
            "appunti" => BoardEntries.Appunto(entry, today),
            "controllare" => BoardEntries.ToReview(entry, id),
            _ when entry.Waiting => BoardEntries.WaitingTask(entry, id),
            _ => BoardEntries.Task(entry, id, today),
        };
        if (form.Deadline is { } deadline && column.Key is not ("appunti" or "controllare"))
        {
            text = ItemFields.Set(text, "scadenza", deadline.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
        }

        if (await WriteAsync(() => AppendTask(column, section, text, column.Key == "appunti" ? null : id)))
        {
            AfterEdit();
        }
    }

    /// <summary>
    /// The tasks offered as a parent ("Task padre", "↑ Padre…"): with an ID, not subtasks themselves (one level), and
    /// not <paramref name="self"/>. The open ones first in board order, then the closed ones (a closed task can be
    /// grouped under a closed parent too), said in the title.
    /// </summary>
    private IReadOnlyList<EntryFormWindow.ParentChoice> ParentChoices(string? self = null) =>
        (_board?.Columns ?? []).Where(c => c.Key != "appunti").SelectMany(c => c.Items)
            .Where(i => i.Id is { } id && i.Parent is null && !string.Equals(id, self, StringComparison.OrdinalIgnoreCase))
            .DistinctBy(i => i.Id, StringComparer.OrdinalIgnoreCase)
            .OrderBy(i => i.Done || i.Rejected)
            .Select(i => new EntryFormWindow.ParentChoice(i.Id!, i.Title.Replace("`", "") + (i.Rejected ? " (rifiutato)" : i.Done ? " (chiuso)" : "")))
            .ToList();

    /// <summary>
    /// "↑ Padre…" in the side panel: picks (with a search) the task this one is a part of, or none; open or closed alike,
    /// so a task already in Fatti can be grouped too. Written as [parte:: ID], undoable like every edit.
    /// </summary>
    private async void OnCardParentClick(object? sender, RoutedEventArgs e)
    {
        if (_selected is not { Id: { } id } card || card.Item.Raw.Length == 0)
        {
            return;
        }

        if (HasSubtasks(id) && card.Item.Parent is null)
        {
            await Settings.Dialogs.ShowMessageAsync(this, $"{id} ha già dei sottotask: non può diventare a sua volta un sottotask.");
            return;
        }

        const string none = "-";
        var choices = new List<Settings.Dialogs.Choice>();
        if (card.Item.Parent is { } current)
        {
            choices.Add(new Settings.Dialogs.Choice("Nessuno: torna un task a sé", $"ora è parte di {current}", none));
        }

        choices.AddRange(ParentChoices(id).Select(c => new Settings.Dialogs.Choice(c.Id, c.Title, c.Id)));
        var picked = await Settings.Dialogs.PickAsync(this, "Task padre", $"Di quale task {id} è una parte? Cerca per ID o titolo.", choices);
        if (picked is null || string.Equals(picked, card.Item.Parent, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var parent = picked == none ? null : picked;
        await ReplaceCardAsync(card, ItemFields.Set(card.Item.Raw, BoardEntries.ParentField, parent),
            parent is null ? $"{id}: non è più un sottotask" : $"{id}: sottotask di {parent}");
    }

    /// <summary>Whether some task names <paramref name="id"/> as its parent ([parte:: id]).</summary>
    private bool HasSubtasks(string? id) => id is not null && (_board?.Columns ?? []).SelectMany(c => c.Items)
        .Any(i => string.Equals(i.Parent, id, StringComparison.OrdinalIgnoreCase));

    /// <summary>The next free task ID, from To-Do's counter and the IDs already used.</summary>
    private string NextTaskId()
    {
        var todo = _board?.Columns.FirstOrDefault(c => c.Key == "todo");
        var todoPath = todo is null ? null : FullPath(todo.NotePath);
        var usedIds = _board?.Columns.SelectMany(c => c.Items).Select(i => i.Id) ?? [];
        return BoardEntries.NextId(todoPath is not null && File.Exists(todoPath) ? File.ReadAllText(todoPath) : null, usedIds);
    }

    /// <summary>Writes an item in a column's note; with <paramref name="id"/>, To-Do's counter moves past it, as /smista does.</summary>
    private void AppendTask(BoardColumn column, string section, string text, string? id)
    {
        VaultWriter.AppendItem(FullPath(column.NotePath), section, text);
        if (id is not null && _board?.Columns.FirstOrDefault(c => c.Key == "todo") is { } todo && FullPath(todo.NotePath) is var todoPath && File.Exists(todoPath))
        {
            var content = File.ReadAllText(todoPath).Replace("\r\n", "\n");
            var advanced = BoardEntries.AdvanceNextId(content, id);
            if (advanced != content)
            {
                VaultWriter.Save(todoPath, content, advanced);
            }
        }
    }

    /// <summary>A new task in Da fare from <paramref name="text"/> (with <paramref name="id"/> in it), offered back with Annulla.</summary>
    private async Task<bool> AddTaskAsync(string text, string id, string message)
    {
        if (_board?.Columns.FirstOrDefault(c => c.Key == "todo") is not { } todo || !BoardEntries.Sections.TryGetValue("todo", out var section))
        {
            return false;
        }

        var path = FullPath(todo.NotePath);
        MoveUndo? undo = null;
        if (!await WriteAsync(() => undo = MoveUndo.Edit(path, message, () => AppendTask(todo, section, text, id))))
        {
            return false;
        }

        AfterEdit();
        if (undo is not null)
        {
            OfferUndo(undo);
        }

        return true;
    }

    private void OnColumnActionClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: FlowAction action })
        {
            if (action.Skill.Length == 0)
            {
                ChatCommandRequested?.Invoke(action.Command); // the buddy's own command (👁 Anteprima): not for Claude
            }
            else
            {
                ClaudeRequested?.Invoke(action.Command);
            }
        }
    }

    private void OnTagFilterClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: TagOption tag })
        {
            _tagFilter = tag.Name == "Tutti" || tag.IsSelected ? null : tag.Name;
            Render();
        }
    }

    private async void OnTagPickClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: TagOption tag })
        {
            await ToggleTagAsync(tag.Name);
        }
    }

    private async void OnTagOtherClick(object? sender, RoutedEventArgs e)
    {
        if (await Settings.Dialogs.AskAsync(this, "Tag", "Nome del tag (es. sicurezza, performance):") is { } name)
        {
            await ToggleTagAsync(name.ToLowerInvariant().Trim());
        }
    }

    private async void OnTagRemoveClick(object? sender, RoutedEventArgs e) => await SetTagAsync(null);

    /// <summary>Adds the tag to the item, or removes it when it already has it (an item can have several).</summary>
    private Task ToggleTagAsync(string tag)
    {
        var tags = _selected?.Item.TagList.ToList() ?? [];
        if (tags.RemoveAll(t => t.Equals(tag, StringComparison.OrdinalIgnoreCase)) == 0 && tag.Length > 0)
        {
            tags.Add(tag);
        }

        return SetTagAsync(tags.Count == 0 ? null : string.Join(", ", tags));
    }

    /// <summary>Writes [tag:: names] on the item's first line in its note (null removes it).</summary>
    private async Task SetTagAsync(string? tag)
    {
        if (_selected is not { } card || card.Item.Raw.Length == 0)
        {
            return;
        }

        await ReplaceCardAsync(card, ItemFields.Set(card.Item.Raw, "tag", tag), $"{card.Id ?? "Voce"}: {(tag is null ? "tag tolti" : "tag " + tag)}");
    }

    private async void OnIdeasClick(object? sender, RoutedEventArgs e)
    {
        if (IdeaSource is null || _board is null)
        {
            return;
        }

        if (_board.Columns.FirstOrDefault(c => c.Key == "appunti") is not { } inbox)
        {
            await Settings.Dialogs.ShowMessageAsync(this, "Nel vault non c'è la nota «To-do Appunti»: creala in Obsidian e riprova.");
            return;
        }

        var scheda = _vault.Notes.Where(n => n.Title.Equals("Scheda progetto", StringComparison.OrdinalIgnoreCase))
            .OrderBy(n => n.RelativePath.Length).FirstOrDefault()?.Content;
        var window = new IdeasWindow(_board, scheda, FullPath(inbox.NotePath), _settings, IdeaSource);
        window.SortRequested += () => ClaudeRequested?.Invoke("/smista");
        await window.ShowDialog(this);
        AfterEdit();
    }

    private void OnSortInboxClick(object? sender, RoutedEventArgs e) => ClaudeRequested?.Invoke("/smista");


    private async void OnQuickNoteKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || e.KeyModifiers.HasFlag(KeyModifiers.Shift))
        {
            return;
        }

        e.Handled = true;
        var text = string.Join(' ', (QuickNote.Text ?? "").Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries));
        if (text.Length == 0)
        {
            return;
        }

        if (_board?.Columns.FirstOrDefault(c => c.Key == "appunti") is not { } inbox)
        {
            await Settings.Dialogs.ShowMessageAsync(this, "Nel vault non c'è la nota «To-do Appunti»: creala in Obsidian e riprova.");
            return;
        }

        // Same format as the notes written by hand ("- 2026-10-26 · text"), with "#tag p1 @persona" as fields.
        if (await WriteAsync(() => VaultWriter.AppendItem(FullPath(inbox.NotePath), "Appunti", QuickNotes.Line(text, DateOnly.FromDateTime(DateTime.Today)))))
        {
            QuickNote.Text = "";
            QuickNoteDone.IsVisible = true;
            _quickNoteDone.Stop();
            _quickNoteDone.Start();
            AfterEdit();
        }
    }

    private void OnColumnTitleClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: ColumnView column })
        {
            OpenInObsidian(column.Column.NotePath);
        }
    }

    private void OnStatusTitleClick(object? sender, RoutedEventArgs e) => OpenInNotesView(ProjectBoard.StatusNote);
}
