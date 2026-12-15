using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Buddy.App.Chat;
using Buddy.Core.Vault;
using Microsoft.Extensions.Options;

namespace Buddy.App.Project;

/// <summary>
/// The side panel of the selected card: its actions and Claude's skills, the GitHub issue made from it, the edit of its
/// text (form or raw markdown, asking before throwing changes away) and its timeline from git and the journal.
/// </summary>
public partial class ProjectWindow
{
    internal void Select(CardView card)
    {
        if (_selected is { } previous && previous != card)
        {
            previous.IsSelected = false;
        }

        _selected = card;
        card.IsSelected = true;
        ClosePageDetail();
        Detail.DataContext = card;
        var opening = !Detail.IsVisible;
        Detail.IsVisible = true;
        if (opening)
        {
            // The panel takes room from the board: once it has, the chosen card is scrolled back into view.
            Avalonia.Threading.Dispatcher.UIThread.Post(() => Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(BoardColumns)
                .OfType<Border>().FirstOrDefault(b => b.DataContext == card && b.Classes.Contains("card"))?.BringIntoView(),
                Avalonia.Threading.DispatcherPriority.Background);
        }

        var actions = card.Item.Raw.Length > 0 ? Flow.StateActions(card.Column.Key).ToList() : [];
        if (card.HasId)
        {
            actions.AddRange(Flow.CardActions(card.Column.Key, _skills));
        }

        if (card.HasId && card.Column.Key is not ("fatti" or "rifiutati"))
        {
            actions.Add(new FlowAction("💬 Chiedi in chat", "", "", "Apre la chat con una domanda su questa voce"));
        }

        ClaudeActions.ItemsSource = actions;
        ClaudeActionsPanel.IsVisible = actions.Count > 0;
        _ = LoadTimelineAsync(card);
        LoadSheet(card);
        ShowQuickEdits(card);
        var linked = Linked(card);
        LinkedList.ItemsSource = linked;
        LinkedPanel.IsVisible = linked.Count > 0;

        // Tag picker: the common tags plus any already used in the vault; the item's own is highlighted.
        var used = (_board?.Columns ?? []).SelectMany(c => c.Items).SelectMany(i => i.TagList);
        DetailTags.ItemsSource = Tags.Defaults.Select(d => d.Name)
            .Concat(used.Where(u => !Tags.Defaults.Any(d => d.Name.Equals(u, StringComparison.OrdinalIgnoreCase))))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(t => new TagOption(t, Tags.Brush(t), card.Item.TagList.Contains(t, StringComparer.OrdinalIgnoreCase)))
            .ToList();
        TagRemoveButton.IsVisible = card.HasTag;
        TagPanel.IsVisible = card.Item.Raw.Length > 0;

        var manual = card.Id is { } taskId ? _manualDocs.FirstOrDefault(d => d.TaskId == taskId) : null;
        CardManualTestsButton.IsVisible = manual is not null;
        CardManualTestsButton.Content = manual is null ? null : (object)Icons.Label($"🧪 Test manuali {manual.Doc.Done}/{manual.Doc.Total}");
        _ = UpdateIssueButtonAsync(card);
    }

    // ---- Quick edits: priority, title, Fatto quando ---------------------------------------------------------

    /// <summary>The mark of a line of "Fatto quando" already done.</summary>
    private const string DoneMark = "✓ ";

    private bool QuickEditable(CardView card) => card.Item.Raw.Length > 0 && BoardEdits.Editable.Contains(card.Column.Key);

    private void ShowQuickEdits(CardView card)
    {
        CardNoteBox.IsVisible = card.Item.Raw.Length > 0 && !card.IsClosed;
        CardNoteBox.Text = "";
        var task = card.Item.Id is not null && !card.IsClosed && card.Column.Key is not "appunti";
        CardAfterButton.IsVisible = task;
        CardSubtaskButton.IsVisible = task && card.Item.Parent is null;
        // Open or closed: a task already in Fatti or Rifiutati can still be put under a parent.
        CardParentButton.IsVisible = card.Item.Id is not null && card.Column.Key is not "appunti" && card.Item.Raw.Length > 0;
        CardParentButton.Content = Buddy.App.Chat.Icons.Label(card.Item.Parent is { } parentOf ? $"↑ Parte di {parentOf}…" : "↑ Padre…");
        CardDuplicateButton.IsVisible = card.Item.Id is not null && card.Column.Key is not "appunti";
        CardTimerButton.IsVisible = task;
        CardTimerButton.Content = Buddy.App.Chat.Icons.Label(card.TimerStarted is { } started
            ? $"⏹ Ferma timer ({WorkTimer.Format(DateTime.Now - started)})"
            : "⏱ Avvia timer");
        var editable = QuickEditable(card);
        var entry = editable ? BoardEdits.ToEntry(card.Item, card.Column.Key) : null;
        var hasPriority = editable && BoardEdits.FormKind(card.Column.Key) == "todo";
        QuickPriority.IsVisible = hasPriority;
        PriorityPicks.ItemsSource = hasPriority
            ? BoardEntries.Priorities.Select(p => new TagOption(p, Avalonia.Media.Brushes.Transparent, p == entry!.Priority)).ToList()
            : [];

        var steps = Steps(entry?.DoneWhen ?? "");
        DoneWhenList.ItemsSource = steps;
        DoneWhenPanel.IsVisible = steps.Count >= 2;
        DoneWhenTitle.Text = $"FATTO QUANDO · {steps.Count(s => s.Done)}/{steps.Count}";
    }

    /// <summary>The lines of "Fatto quando", without their list marks; done when written with "✓ ".</summary>
    private static List<DoneWhenStep> Steps(string doneWhen) =>
        doneWhen.Replace("\r\n", "\n").Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select((line, i) =>
            {
                var text = line.TrimStart('-', '*', ' ');
                var done = text.StartsWith(DoneMark, StringComparison.Ordinal);
                return new DoneWhenStep(i, done ? text[DoneMark.Length..] : text, done);
            }).ToList();

    /// <summary>A change to the selected card through its form's fields, written like "✏ Modifica" does.</summary>
    private Task ChangeSelectedAsync(Func<NewEntry, NewEntry> change, string what) =>
        _selected is { } card ? ChangeCardAsync(card, change, what) : Task.CompletedTask;

    /// <summary>A change to a card through its form's fields (Annulla offered).</summary>
    private async Task ChangeCardAsync(CardView card, Func<NewEntry, NewEntry> change, string what)
    {
        if (!QuickEditable(card))
        {
            return;
        }

        var before = BoardEdits.ToEntry(card.Item, card.Column.Key);
        await ReplaceCardAsync(card, BoardEdits.Apply(card.Item, card.Column.Key, before, change(before)), $"{card.Id ?? "Voce"}: {what}");
    }

    private async void OnQuickPriorityClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { Tag: string priority })
        {
            await ChangeSelectedAsync(entry => entry with { Priority = entry.Priority == priority ? "" : priority }, "priorità " + priority);
        }
    }

    private async void OnDetailTitleDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (_selected is not { } card || !QuickEditable(card))
        {
            return;
        }

        if (await Settings.Dialogs.AskAsync(this, "Rinomina", "Nuovo titolo della voce:", card.Item.Title) is { } title && title != card.Item.Title)
        {
            await ChangeSelectedAsync(entry => entry with { Title = title }, "rinominata");
        }
    }

    private async void OnDoneWhenToggle(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control { Tag: int index })
        {
            return;
        }

        await ChangeSelectedAsync(entry =>
        {
            var lines = entry.DoneWhen.Replace("\r\n", "\n").Split('\n').Where(l => l.Trim().Length > 0).ToList();
            if (index >= lines.Count)
            {
                return entry;
            }

            // Keep the line's list mark ("- "), add or take away the ✓ after it.
            var line = lines[index];
            var indent = line.Length - line.TrimStart('-', '*', ' ').Length;
            var body = line[indent..];
            lines[index] = line[..indent] + (body.StartsWith(DoneMark, StringComparison.Ordinal) ? body[DoneMark.Length..] : DoneMark + body);
            return entry with { DoneWhen = string.Join('\n', lines) };
        }, "Fatto quando aggiornato");
    }

    /// <summary>↑/↓ with the panel open: the card above or below in the same list, without going back to the board.</summary>
    internal void SelectNeighbour(int step)
    {
        if (_selected is not { } card)
        {
            return;
        }

        var siblings = (card.Column.Key switch
        {
            "fatti" => DoneList.ItemsSource as IEnumerable<CardView>,
            "rifiutati" => RejectedList.ItemsSource as IEnumerable<CardView>,
            _ => (BoardColumns.ItemsSource as IEnumerable<ColumnView>)?.FirstOrDefault(c => c.Cards.Contains(card))?.Cards,
        })?.ToList() ?? [];
        var at = siblings.IndexOf(card);
        if (at >= 0 && at + step >= 0 && at + step < siblings.Count)
        {
            Select(siblings[at + step]);
        }
    }

    /// <summary>
    /// "Collegati" in the card's panel: its goal and the person it depends on, then the decisions, calls and
    /// commitments (of the project and the company) that name its ID; one line each, a click opens it.
    /// </summary>
    private List<AttentionRow> Linked(CardView card)
    {
        var rows = new List<AttentionRow>();
        var accent = Flow.Accent(card.Column.Key);
        var today = DateOnly.FromDateTime(DateTime.Today);
        static string Day(DateOnly day) => day.ToString("d MMM", Cultures.Italian);
        if (card.Item.Field(Goals.CardField) is { Length: > 0 } goal)
        {
            rows.Add(new AttentionRow(null, "Obiettivo: " + goal, "", "view:goals", accent));
        }

        if (card.Item.Field(People.CardField) is { Length: > 0 } who)
        {
            var person = People.Find(LoadPeople().All, who);
            rows.Add(new AttentionRow(null, "Persona: " + (person?.Name ?? who), person?.LastContactLabel(today) ?? "non è in Persone", "view:people", accent));
        }

        if (card.Item.Parent is { } parentId && _cards.FirstOrDefault(c => string.Equals(c.Id, parentId, StringComparison.OrdinalIgnoreCase)) is { } parent)
        {
            rows.Add(new AttentionRow(parent.Id, "Parte di: " + parent.Title, parent.Column.Title, "task:" + parent.Id, parent.Accent) { Preview = CardPreview(parent) });
        }

        if (card.Id is not { } id)
        {
            return rows;
        }

        // Its subtasks, open first.
        foreach (var child in _cards.Where(c => c.Item.Parent is { } p && string.Equals(p, id, StringComparison.OrdinalIgnoreCase)).OrderBy(c => c.IsClosed))
        {
            rows.Add(new AttentionRow(child.Id, (child.IsClosed ? "✓ " : "") + "Sottotask: " + child.Title, child.Column.Title,
                child.Id is { } childId ? "task:" + childId : "view:board", child.Accent) { Preview = CardPreview(child) });
        }

        try
        {
            foreach (var d in new[] { NoteTitled(Decisions.Note), SharedNoteTitled(Decisions.Note) }.OfType<VaultNote>()
                         .SelectMany(n => Decisions.Parse(n.Content, _settings.TaskIdPattern)).Where(d => d.TaskId == id))
            {
                rows.Add(new AttentionRow(null, "Decisione: " + PlainTitle(d.What, 90), d.Date is { } day ? Day(day) : "", "view:decisions", accent));
            }

            foreach (var c in CallTranscripts.WithShared(_vault, _settings)
                         .Where(c => c.Task == id || c.Content.Contains(id, StringComparison.Ordinal)).Take(5))
            {
                rows.Add(new AttentionRow(null, "Call: " + c.Title, c.Date == DateOnly.MinValue ? "" : Day(c.Date),
                    CallTranscripts.IsShared(c.RelativePath) ? "view:calls" : "note:" + c.RelativePath, accent));
            }

            foreach (var e in Said.Company(_vault, _settings)
                         .Where(e => e.Text.Contains(id, StringComparison.Ordinal) || e.Topic?.Contains(id, StringComparison.Ordinal) == true).Take(6))
            {
                var open = e.IsOpenCommitment;
                rows.Add(new AttentionRow(null, $"{(open ? "Impegno" : "Registro")}: {e.Who}: {PlainTitle(e.Text, 80)}",
                    open ? e.Due is { } due ? "entro " + Day(due) : "aperto" : e.Done ? "fatto" : Day(e.Date),
                    open ? "view:commitments" : "view:registry", accent, open && e.IsLate(today)));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A note that cannot be read: the rest of the panel still shows.
        }

        return rows;
    }

    // ---- Card → GitHub issue ----------------------------------------------------------------------------------

    /// <summary>Tests give the repository instead of reading the git remote.</summary>
    internal Func<Task<Buddy.Core.Repo.GitHubRepo?>>? GitHubRepoSource { get; set; }

    /// <summary>Tests write the issue instead of the dialog.</summary>
    internal Func<IssueFormWindow, Task<Buddy.Core.Tracker.IssueDraft?>>? ShowIssueForm { get; set; }

    /// <summary>Tests create the issue instead of gh; returns its link.</summary>
    internal Func<Buddy.Core.Tracker.IssueDraft, Task<string>>? CreateIssue { get; set; }

    private Task<Buddy.Core.Repo.GitHubRepo?>? _gitHubRepo;

    /// <summary>The project's GitHub repository (from the git remote, read once), null when it is not on GitHub.</summary>
    private Task<Buddy.Core.Repo.GitHubRepo?> GitHubRepoAsync()
    {
        if (GitHubRepoSource is { } source)
        {
            return source();
        }

        _repo ??= new Buddy.Core.Repo.GitRepo(Options.Create(_settings), TimeProvider.System);
        var repo = _repo;
        return _gitHubRepo ??= Task.Run(async () =>
            repo.IsAvailable ? Buddy.Core.Repo.GitHubLinks.FromRemote(await repo.GetRemoteUrlAsync()) : null);
    }

    /// <summary>
    /// "↗ Issue #12" when the card is tied to an issue (opens it); "✚ Crea issue GitHub" for an open card of a
    /// project on GitHub; hidden otherwise.
    /// </summary>
    private async Task UpdateIssueButtonAsync(CardView card)
    {
        CardIssueButton.IsVisible = false;
        if (card.Item.Raw.Length == 0)
        {
            return;
        }

        if (Buddy.Core.Tracker.IssueFromCard.LinkOf(card.Item) is { } link)
        {
            CardIssueButton.Content = Icons.Label($"↗ {Buddy.Core.Tracker.IssueFromCard.Label(link)}");
            ToolTip.SetTip(CardIssueButton, link);
            CardIssueButton.IsVisible = true;
            return;
        }

        if (card.Column.Key is "fatti" or "rifiutati" || await GitHubRepoAsync() is not { } repository || _selected != card)
        {
            return;
        }

        CardIssueButton.Content = Icons.Label("✚ Crea issue GitHub");
        ToolTip.SetTip(CardIssueButton, $"Crea un'issue in {repository} da questa voce e ci mette il link");
        CardIssueButton.IsVisible = true;
    }

    /// <summary>The link on a card's tile: opens the tracker card it came from (the tile is not selected).</summary>
    private void OnCardSourceClick(object? sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is Button { DataContext: CardView { SourceLink: { Length: > 0 } link } })
        {
            Shell.Open(link);
        }
    }

    private async void OnCardIssueClick(object? sender, RoutedEventArgs e)
    {
        if (_selected is not { } card)
        {
            return;
        }

        if (Buddy.Core.Tracker.IssueFromCard.LinkOf(card.Item) is { } link)
        {
            Shell.Open(link);
            return;
        }

        await CreateIssueAsync(card);
    }

    /// <summary>The issue proposed from the card, checked in the form, created with gh; the card gets [issue:: link].</summary>
    internal async Task CreateIssueAsync(CardView card)
    {
        if (await GitHubRepoAsync() is not { } repository)
        {
            await Settings.Dialogs.ShowMessageAsync(this, "Il repository di questo progetto non è su GitHub.");
            return;
        }

        var window = new IssueFormWindow(repository.ToString(), Buddy.Core.Tracker.IssueFromCard.Draft(card.Item));
        if (await (ShowIssueForm?.Invoke(window) ?? window.ShowAndWaitAsync(this)) is not { } draft)
        {
            return;
        }

        string url;
        CardIssueButton.IsEnabled = false;
        CardIssueButton.Content = Icons.Label("✚ Creo l'issue…");
        try
        {
            var repoPath = _repo?.RootPath ?? "";
            url = CreateIssue is { } create
                ? await create(draft)
                : await Task.Run(() => Buddy.Core.Tracker.IssueFromCard.CreateAsync(repoPath, draft));
        }
        catch (Buddy.Core.Tracker.TrackerException ex)
        {
            await Settings.Dialogs.ShowMessageAsync(this, $"GitHub non ha creato l'issue: {ex.Message}");
            CardIssueButton.Content = Icons.Label("✚ Crea issue GitHub");
            return;
        }
        finally
        {
            CardIssueButton.IsEnabled = true;
        }

        if (await WriteAsync(() => VaultWriter.ReplaceBlock(FullPath(card.Column.NotePath), card.Item.Raw,
                ItemFields.Set(card.Item.Raw, Buddy.Core.Tracker.IssueFromCard.Field, url))))
        {
            AfterEdit();
            ShowToast($"✚ {Buddy.Core.Tracker.IssueFromCard.Label(url)} creata");
        }
    }

    internal void CloseDetail()
    {
        if (_selected is { } selected)
        {
            selected.IsSelected = false;
        }

        _selected = null;
        StopEditingCard();
        StopEditingSheet();
        Detail.IsVisible = false;
        if (_reloadPending)
        {
            Reload(); // the vault changed while the card was being edited
        }
    }

    private void OnCardPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (e.InitialPressMouseButton == MouseButton.Left && sender is Control { DataContext: CardView ctrlCard }
            && e.KeyModifiers.HasFlag(KeyModifiers.Control) && ctrlCard.Item.Raw.Length > 0)
        {
            ToggleMark(ctrlCard);
            return;
        }

        if (e.InitialPressMouseButton == MouseButton.Left && sender is Control { DataContext: CardView card } && !_editingCard && !SheetDirty)
        {
            if (card == _selected)
            {
                CloseDetail();
            }
            else
            {
                Select(card);
            }
        }
    }

    private void OnCloseDetailClick(object? sender, RoutedEventArgs e) => _ = CloseDetailAsync();

    private async void OnCardActionClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: FlowAction { Skill: Flow.StateSkill } state } && _selected is { } selected)
        {
            await MoveCardAsync(selected, state.Command);
            return;
        }

        if (sender is not Control { DataContext: FlowAction action } || _selected is not { Id: { } id })
        {
            return;
        }

        if (action.Skill.Length == 0)
        {
            AskRequested?.Invoke($"A che punto è {id}? ");
            return;
        }

        var input = "";
        if (action.Ask is { } question)
        {
            if (await Settings.Dialogs.AskAsync(this, action.Label.TrimEnd('…'), question) is not { } answer)
            {
                return;
            }

            input = answer;
        }

        ClaudeRequested?.Invoke(action.Command.Replace("{id}", id).Replace("{input}", input).Trim());
    }

    private void OnOpenCardNoteClick(object? sender, RoutedEventArgs e)
    {
        if (_selected is { } card)
        {
            OpenInObsidian(card.Column.NotePath);
        }
    }

    internal void BeginEditSelected()
    {
        if (_selected is not { } card || card.Item.Raw.Length == 0)
        {
            return;
        }

        _editingCard = true;
        CardEditor.Text = card.Item.Raw;
        DetailEdit.IsVisible = true;
        DetailRead.IsVisible = false;
        CardEditor.Focus();
    }

    private void StopEditingCard()
    {
        _editingCard = false;
        DetailEdit.IsVisible = false;
        DetailRead.IsVisible = true;
    }

    private async void OnEditCardClick(object? sender, RoutedEventArgs e) => await EditSelectedAsync();

    /// <summary>
    /// "✏ Modifica": the same form used to add the item, filled in with it; Fatti and Rifiutati (and "📝 Modifica il
    /// testo" in the form) edit the markdown text instead.
    /// </summary>
    internal async Task EditSelectedAsync()
    {
        if (_selected is not { } card || card.Item.Raw.Length == 0 || _board is null)
        {
            return;
        }

        if (!BoardEdits.Editable.Contains(card.Column.Key))
        {
            BeginEditSelected();
            return;
        }

        var before = BoardEdits.ToEntry(card.Item, card.Column.Key);
        var knownTags = Tags.Defaults.Select(d => d.Name).Concat(_board.Columns.SelectMany(c => c.Items).SelectMany(i => i.TagList));
        var form = new EntryFormWindow(BoardEdits.FormKind(card.Column.Key), card.Id ?? "", knownTags, before,
            canWait: card.Column.Key is "todo" or "attesa" or "corso", goals: GoalNames())
        {
            LocalAi = LocalAi, People = PeopleNames(), NoteTitles = NoteTitles(), Types = CardTypes(), Deadline = card.Item.Deadline,
            ParentChoices = ParentChoices(card.Id), HasSubtasks = HasSubtasks(card.Id),
        };
        if (await (ShowEntryForm?.Invoke(form) ?? form.ShowAndWaitAsync(this)) is not { } after)
        {
            if (form.RawRequested)
            {
                BeginEditSelected();
            }

            return;
        }

        var text = BoardEdits.Apply(card.Item, card.Column.Key, before, after);
        if (form.Deadline != card.Item.Deadline)
        {
            text = ItemFields.Set(text, "scadenza", form.Deadline?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
        }

        await ReplaceCardAsync(card, text, $"{card.Id ?? "Voce"}: modificata");
    }

    private void OnCancelCardClick(object? sender, RoutedEventArgs e) => _ = CancelCardEditAsync();

    private async void OnSaveCardClick(object? sender, RoutedEventArgs e) => await SaveCardAsync();

    private async Task SaveCardAsync()
    {
        if (_selected is not { } card)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(CardEditor.Text))
        {
            await Settings.Dialogs.ShowMessageAsync(this, "Il testo è vuoto: per togliere la voce usa 🗑 Elimina.");
            return;
        }

        if (await WriteAsync(() => VaultWriter.ReplaceBlock(FullPath(card.Column.NotePath), card.Item.Raw, CardEditor.Text)))
        {
            StopEditingCard();
            AfterEdit();
            ShowToast("✏ Voce salvata");
        }
    }

    private async void OnDeleteCardClick(object? sender, RoutedEventArgs e)
    {
        if (_selected is not { } card)
        {
            return;
        }

        var name = card.Id is { } id ? $"{id} · {card.Title}" : card.Title;
        if (await Settings.Dialogs.ConfirmAsync(this, $"Tolgo «{name}» da {Path.GetFileNameWithoutExtension(card.Column.NotePath)}?", "Elimina")
            && await WriteAsync(() => VaultWriter.ReplaceBlock(FullPath(card.Column.NotePath), card.Item.Raw, "")))
        {
            CloseDetail();
            AfterEdit();
            ShowToast("🗑 Voce eliminata");
        }
    }

    /// <summary>Ctrl+Enter saves, Esc cancels.</summary>
    private async void OnCardEditorKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            e.Handled = true;
            await SaveCardAsync();
        }
        else if (e.Key == Key.Escape)
        {
            e.Handled = true;
            await CancelCardEditAsync();
        }
    }

    /// <summary>"Annulla" or Esc in the card editor: with unsaved changes, asks before throwing them away.</summary>
    private async Task CancelCardEditAsync()
    {
        if (!_editingCard)
        {
            return;
        }

        if (_selected is { } card && (CardEditor.Text ?? "") != card.Item.Raw
            && !await Settings.Dialogs.ConfirmAsync(this, "Ci sono modifiche non salvate alla voce. Le scarto?", "Scarta le modifiche"))
        {
            CardEditor.Focus();
            return;
        }

        if (_editingCard)
        {
            StopEditingCard();
            AfterEdit();
        }
    }

    // ---- Task timeline ----------------------------------------------------------------------------------------

    private Buddy.Core.Repo.GitRepo? _repo;

    /// <summary>Fills the side panel's timeline (git and the journal are read in the background).</summary>
    private async Task LoadTimelineAsync(CardView card)
    {
        TimelinePanel.IsVisible = false;
        if (!card.HasId || _board is null || card.Item.Id is not { } id)
        {
            return;
        }

        _repo ??= new Buddy.Core.Repo.GitRepo(Microsoft.Extensions.Options.Options.Create(_settings), TimeProvider.System);
        try
        {
            var board = _board;
            var built = await Task.Run(() => TaskTimeline.BuildAsync(id, board, _vault, _repo, _settings.Mentor.JournalPath, _settings.ProjectPath));
            // The columns it went through while Buddy was watching (after the first one: from there on it moved).
            var moves = CardActivity.Moves(id).Skip(1).Select(step => board.Columns.FirstOrDefault(c => c.Key == step.Column) is { } column
                ? new TimelineEvent(step.Day, column.Icon, "Spostato in " + column.Title)
                : new TimelineEvent(step.Day, step.Column == "corso" ? "▶" : "⏸", step.Column == "corso" ? "Iniziato" : "Messo in attesa"));
            var events = built.Concat(moves).Distinct().OrderBy(e => e.Date).ToList();
            if (_selected == card)
            {
                TimelineList.ItemsSource = events;
                var estimate = EstimateLine(card, events);
                EstimateText.Text = estimate ?? "";
                EstimateText.IsVisible = estimate is not null;
                TimelinePanel.IsVisible = events.Count > 0 || estimate is not null;
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // No timeline: the rest of the panel is still useful.
        }
    }

    /// <summary>Enter in "Aggiungi una nota…": a nested, dated line at the end of the card (Annulla takes it back).</summary>
    private async void OnCardNoteKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            CardNoteBox.Text = "";
            Detail.Focus();
            e.Handled = true;
            return;
        }

        if (e.Key != Key.Enter || _selected is not { } card)
        {
            return;
        }

        e.Handled = true;
        var text = (CardNoteBox.Text ?? "").Trim();
        if (text.Length == 0)
        {
            return;
        }

        if (await ReplaceCardAsync(card, CardNotes.Add(card.Item.Raw, text, DateOnly.FromDateTime(DateTime.Today)), $"{card.Id ?? "Voce"}: nota aggiunta"))
        {
            CardNoteBox.Text = "";
        }
    }
}
