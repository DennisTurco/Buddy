using System.Text;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Buddy.Core.Vault;

namespace Buddy.App.Project;

/// <summary>
/// 🏠 Panoramica, the home: what needs you today, one line per thing grouped by why (to review, commitments due,
/// checklists to finish, unblocked, high priority, appunti to sort); then Stato attuale, the last closed tasks, the
/// vault's health and the periodic checks. The counts stay on the board and in Andamento, not repeated here.
/// </summary>
public partial class ProjectWindow
{
    /// <summary>Below this width the Panoramica's pairs of panels go one under the other instead of side by side.</summary>
    private const double OverviewNarrow = 880;

    private void OnOverviewSizeChanged(object? sender, SizeChangedEventArgs e) =>
        StackPanels(OverviewBottom, e.NewSize.Width < OverviewNarrow);

    // ---- Da guardare oggi ---------------------------------------------------------------------------------------

    /// <summary>The commitments due by tomorrow, read again at most once a minute (the company's registries are files).</summary>
    private (DateTime At, IReadOnlyList<SaidEntry> List)? _dueCommitments;

    private IReadOnlyList<SaidEntry> DueCommitments(DateOnly today)
    {
        if (_dueCommitments is { } cached && DateTime.Now - cached.At < TimeSpan.FromMinutes(1))
        {
            return cached.List;
        }

        IReadOnlyList<SaidEntry> list;
        try
        {
            list = Said.Company(_vault, _settings)
                .Where(e => e.IsOpenCommitment && e.Due is { } due && due <= today.AddDays(1))
                .OrderBy(e => e.Due).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            list = [];
        }

        _dueCommitments = (DateTime.Now, list);
        return list;
    }

    /// <summary>The goals (the company's and the project's) at risk or past their date, read again at most once a minute.</summary>
    private (DateTime At, IReadOnlyList<GoalProgress> List)? _goalsAtRisk;

    private IReadOnlyList<GoalProgress> GoalsAtRisk(DateOnly today)
    {
        if (_goalsAtRisk is { } cached && DateTime.Now - cached.At < TimeSpan.FromMinutes(1) || _board is not { } board)
        {
            return _goalsAtRisk?.List ?? [];
        }

        IReadOnlyList<GoalProgress> list;
        try
        {
            var company = CompanyGoals.Load(_settings, board, ActiveProjectName);
            var project = Goals.Group(board, NoteTitled(Goals.Note) is { } note ? Goals.Parse(note.Content) : [])
                .Where(p => p.Goal.Name != Goals.NoGoal
                            && !company.Any(c => string.Equals(c.Goal.Name.Trim(), p.Goal.Name.Trim(), StringComparison.CurrentCultureIgnoreCase)));
            list = company.Concat(project)
                .Where(p => GoalDeadlines.Pace(p, today) is GoalPace.AtRisk or GoalPace.Late)
                .OrderBy(p => GoalDeadlines.Pace(p, today) == GoalPace.Late ? 0 : 1).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            list = [];
        }

        _goalsAtRisk = (DateTime.Now, list);
        return list;
    }

    private void RenderAttention(DateOnly today, Func<string, List<CardView>> shown, IReadOnlyList<CardView> done)
    {
        string Day(DateOnly? day) => day?.ToString("d MMM", Italian) ?? "";
        AttentionRow Task(CardView c, string meta, bool late = false) =>
            new(c.Id, c.Title, meta, c.Id is { } id ? "task:" + id : "view:board", c.Accent, late) { Preview = CardPreview(c) };

        var groups = new List<AttentionGroup>();
        void Group(string title, string accentKey, IReadOnlyList<AttentionRow> rows, string more)
        {
            if (rows.Count > 0)
            {
                groups.Add(new AttentionGroup(title, Flow.Accent(accentKey), rows.Take(AttentionGroup.Shown).ToList(), rows.Count, more));
            }
        }

        var active = new[] { "todo", "attesa", "corso", "controllare", "valutare" }.SelectMany(shown).ToList();
        Group("🎯 Oggi", "corso", active.Where(c => c.IsPlanned).Select(c => Task(c, c.Column.Key == "corso" || c.Item.InProgress ? "in corso" : c.Item.Field("stima") ?? "")).ToList(), "view:board");

        // The project's health: the coloured line, then the management groups (risks, choices, colleagues, workload).
        var openCards = new[] { "todo", "attesa", "corso", "controllare", "valutare" }.SelectMany(shown).ToList();
        _health = HealthSignals(today, openCards, shown("corso").Count + shown("todo").Count(c => c.Item.InProgress));
        RenderHealthLine(today);
        groups.AddRange(HealthGroups());

        Group("🔍 Da controllare: aspettano te", "controllare",
            shown("controllare").Select(c => Task(c, c.Item.Date is { } d ? "dal " + Day(d) : "")).ToList(), "view:board");

        var me = Me;
        Group("⏰ Impegni scaduti o in scadenza", "valutare",
            DueCommitments(today).Select(e => new AttentionRow(
                Said.IsMe(e.Who, me) ? "tu" : e.Who, e.Text,
                e.Due < today ? "scaduto il " + Day(e.Due) : e.Due == today ? "oggi" : "domani",
                "view:commitments", Flow.Accent("valutare"), e.Due < today)
            {
                Quick = "✓ Fatto", QuickKey = "said:" + e.Key, QuickTip = "Spunta l'impegno nella sua nota",
            }).ToList(), "view:commitments");

        // Tasks with a deadline ([scadenza:: …]) past or within three days.
        var open = new[] { "todo", "attesa", "corso", "controllare", "valutare" }.SelectMany(shown).ToList();
        Group("📅 Task in scadenza", "corso",
            open.Where(c => c.Item.Deadline is { } d && d.DayNumber - today.DayNumber <= 3).OrderBy(c => c.Item.Deadline)
                .Select(c => Task(c, (c.Item.Deadline < today ? "scaduto il " : "scade ") + Day(c.Item.Deadline), late: c.Item.Deadline <= today)).ToList(),
            "view:board");

        Group("🎯 Obiettivi a rischio", "corso",
            GoalsAtRisk(today).Select(g => new AttentionRow(null, g.Goal.Name,
                (GoalDeadlines.Label(g, today) ?? "") + (g.Percent is { } percent ? $" · {percent}%" : " · nessun task"),
                "view:goals", Flow.Accent("corso"), GoalDeadlines.Pace(g, today) == GoalPace.Late)).ToList(), "view:goals");

        // The browser scripts whose last run failed (❌ in the Test web note).
        Group("🌐 Test web falliti", "corso",
            (_vault.IsAvailable ? TestNotes.Scripts(_vault) : []).Where(sc => sc.Passed == false)
                .Select(sc => new AttentionRow(null, sc.Name, "❌ " + Day(sc.LastRun), "view:webtests", Flow.Accent("corso"), IsLate: true)).ToList(),
            "view:webtests");

        var reviewing = shown("controllare").Select(c => c.Id).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        Group("🧪 Test manuali da finire", "controllare",
            _allManualTests.Where(d => d.TaskId is { } id && reviewing.Contains(id) && d.Done < d.Total)
                .Select(d => new AttentionRow(d.TaskId, d.Title, $"{d.Done}/{d.Total} casi", "view:manualtests", Flow.Accent("controllare"))).ToList(),
            "view:manualtests");

        // Someone a card waits on, not heard for a few days: the nudge to write to them.
        if (_board is { } board)
        {
            var book = LoadPeople();
            Group("👥 Da risentire", "attesa",
                People.OnCards(board, book.All)
                    .Where(w => (w.Item.Waiting || w.Column.Key == "attesa") && w.Person is { } p
                                && (p.LastContact is not { } last || today.DayNumber - last.DayNumber >= People.StaleContactDays))
                    .GroupBy(w => w.Person!.Name)
                    .Select(g => new AttentionRow(null, g.First().Person!.Name + " · aspetta " + string.Join(", ", g.Select(w => w.Item.Id ?? w.Item.Title.Replace("`", ""))),
                        g.First().Person!.LastContactLabel(today), "view:people", Flow.Accent("attesa"))
                    {
                        Quick = "👤 Sentita", QuickKey = "heard:" + g.First().Person!.Name, QuickTip = "Segna che l'hai sentita oggi",
                    }).ToList(),
                "view:people");
        }

        // In progress or waiting, and not touched for days (CardActivity): pick it up again, or say why it waits.
        Group("⏳ Task fermi", "attesa",
            open.Where(c => c.StaleText is not null).Select(c => Task(c, c.StaleText!)).ToList(), "view:board");

        // Decisions taken "for now", whose review day has come (the project's and the company's).
        Group("⚖ Decisioni da rivedere", "valutare",
            new[] { NoteTitled(Decisions.Note), SharedNoteTitled(Decisions.Note) }.OfType<VaultNote>()
                .SelectMany(n => Decisions.Parse(n.Content, _settings.TaskIdPattern)).Where(d => d.IsDue(today))
                .OrderBy(d => d.Review).Select(d => new AttentionRow(null, PlainTitle(d.What, 90), "dal " + Day(d.Review!.Value), "view:decisions", Flow.Accent("valutare"))).ToList(),
            "view:decisions");

        Group("⏰ Valutazioni da rivedere", "valutare",
            shown("valutare").Where(c => c.Item.IsDue(today)).Select(c => Task(c, "dal " + Day(c.Item.Due), late: c.Item.Due < today) with
            {
                Quick = "⏰ +7 giorni", QuickKey = "review:" + (c.Id ?? c.Item.Title), QuickTip = "Rimanda la valutazione di una settimana",
            }).ToList(), "view:board");
        // [dopo:: T-004] whose blockers were all closed in the last week: free to start.
        var closedOn = done.Where(c => c.Id is not null).GroupBy(c => c.Id!, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().Item.Date, StringComparer.OrdinalIgnoreCase);
        Group("🔓 Sbloccati", "todo",
            active.Where(c => c.Item.After.Count > 0 && !c.IsBlocked
                              && c.Item.After.Any(id => closedOn.TryGetValue(id, out var d) && d is { } day && today.DayNumber - day.DayNumber <= 7))
                .Select(c => Task(c, string.Join(", ", c.Item.After) + " chiuso")).ToList(), "view:board");

        // [ripeti:: …] tasks closed and not yet written again: one click writes the next one.
        if (_board is { } current)
        {
            Group("🔁 Da ripetere", "todo",
                Recurrence.Due(current).Select(i => new AttentionRow(i.Id, i.Title.Replace("`", ""), "ogni " + i.Repeat, "view:board", Flow.Accent("todo"))
                {
                    Quick = "＋ Ricrea", QuickKey = "repeat:" + i.Raw, QuickTip = "Scrive di nuovo il task in Da fare, con un nuovo ID e la prossima scadenza",
                }).ToList(), "view:board");
        }

        Group("🔓 Non aspettano più", "attesa",
            shown("attesa").Where(c => c.Item.IsDue(today)).Select(c => Task(c, "fino al " + Day(c.Item.Due))).ToList(), "view:board");
        Group("🔥 Priorità alta", "todo",
            shown("todo").Where(c => c.Priority == 1).Select(c => Task(c, "P1")).ToList(), "view:board");
        Group("🗂 Appunti da smistare", "appunti",
            shown("appunti").Select(c => Task(c, c.Item.Date is { } d ? Day(d) : "")).ToList(), "view:board");

        AttentionList.ItemsSource = groups;
        MorningLine.Text = MorningSummary(groups);
        MorningLine.IsVisible = MorningLine.Text.Length > 0;
        PlanDayButton.Content = Buddy.App.Chat.Icons.Label(active.Any(c => c.IsPlanned) ? "☀ Ripianifica la giornata" : "☀ Pianifica la giornata");
        var inbox = shown("appunti").Count;
        SortInboxButton.IsVisible = inbox > 0 && _skills.Contains("smista");
        SortInboxButton.Content = Buddy.App.Chat.Icons.Label($"🗂 Smista {(inbox == 1 ? "l'appunto" : $"i {inbox} appunti")} con Claude");
        NothingUrgent.IsVisible = groups.Count == 0;

        RecentList.ItemsSource = done.Take(5).Select(c => Task(c, c.Item.Date is { } d ? "chiuso il " + Day(d) : "")).ToList();
        RecentPanel.IsVisible = done.Count > 0;
    }

    private void OnAttentionRowClick(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is AttentionRow row)
        {
            OpenAttentionTarget(row.Target);
        }
    }

    /// <summary>A card in a few lines, for the tooltip of a line that names it: where it is, its fields, what "done" means.</summary>
    internal static string CardPreview(CardView card)
    {
        var item = card.Item;
        var text = new StringBuilder($"{(item.Id is { } id ? id + " · " : "")}{card.Title}\n");
        var facts = new List<string> { card.Column.Title };
        facts.AddRange(new[] { item.Field("priorita"), item.Field("stima") is { } e ? "stima " + e : null, item.Worked is { } w ? "lavorate " + w : null }.OfType<string>());
        if (item.Deadline is { } deadline)
        {
            facts.Add("scade il " + deadline.ToString("d MMM", Italian));
        }

        text.AppendLine(string.Join(" · ", facts));
        if (item.After.Count > 0)
        {
            text.AppendLine("Dopo: " + string.Join(", ", item.After));
        }

        if (item.Field(People.CardField) is { } who)
        {
            text.AppendLine("Chi: " + who);
        }

        var doneWhen = BoardEdits.ToEntry(item, BoardEdits.Editable.Contains(card.Column.Key) ? card.Column.Key : "todo").DoneWhen;
        if (doneWhen.Length > 0)
        {
            var lines = doneWhen.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            text.AppendLine("Fatto quando:");
            foreach (var line in lines.Take(4))
            {
                text.AppendLine("  " + (line.StartsWith('-') ? line : "- " + line));
            }

            if (lines.Length > 4)
            {
                text.AppendLine("  …");
            }
        }

        return text.ToString().TrimEnd();
    }

    /// <summary>"Oggi: 2 scadenze, 1 impegno, Gino da risentire": the day in one line, from the groups below it.</summary>
    private static string MorningSummary(IReadOnlyList<AttentionGroup> groups)
    {
        int Count(string start) => groups.FirstOrDefault(g => g.Title.StartsWith(start, StringComparison.Ordinal))?.Total ?? 0;
        string Plural(int n, string one, string many) => $"{n} {(n == 1 ? one : many)}";
        var parts = new List<string>();
        void Add(string start, string one, string many)
        {
            if (Count(start) is var n and > 0)
            {
                parts.Add(Plural(n, one, many));
            }
        }

        Add("📅", "scadenza", "scadenze");
        Add("⏰ Impegni", "impegno", "impegni");
        Add("🔍", "task da controllare", "task da controllare");
        Add("👥", "persona da risentire", "persone da risentire");
        Add("⏳", "task fermo", "task fermi");
        Add("🔓 Sbloccati", "task sbloccato", "task sbloccati");
        return parts.Count == 0 ? "" : "Oggi: " + string.Join(", ", parts) + ".";
    }

    /// <summary>"☀ Pianifica la giornata": three tasks for today (in progress, due soonest, P1), marked 🎯 on the board.</summary>
    private async void OnPlanDayClick(object? sender, RoutedEventArgs e)
    {
        if (_board is null)
        {
            return;
        }

        var today = DateOnly.FromDateTime(DateTime.Today);
        // What was moved here last night comes first, then the suggestions, up to three.
        var kept = DayPlan.Today(_settings.ProjectPath, today)
            .Select(id => _board.Columns.Where(c => c.Key is "todo" or "corso").SelectMany(c => c.Items).FirstOrDefault(i => i.Id == id)).OfType<BoardItem>().ToList();
        var picks = kept.Concat(DayPlan.Suggest(_board, today).Where(i => !kept.Contains(i))).Take(Math.Max(DayPlan.Size, kept.Count)).ToList();
        if (picks.Count == 0)
        {
            await Settings.Dialogs.ShowMessageAsync(this, "Non ci sono task in Da fare o In corso da pianificare.");
            return;
        }

        DayPlan.Save(_settings.ProjectPath, today, picks.Select(i => i.Id!));
        ShowToast("🎯 Oggi: " + string.Join(", ", picks.Select(i => i.Id)));
        Render();
    }

    /// <summary>"🌙 Chiudi la giornata": today's work in a few lines; the planned tasks left can become tomorrow's plan.</summary>
    private async void OnCloseDayClick(object? sender, RoutedEventArgs e)
    {
        if (_board is null)
        {
            return;
        }

        var today = DateOnly.FromDateTime(DateTime.Today);
        CardActivity.Update(_board, today);
        var review = DayReview.Build(_board, today, DayPlan.Today(_settings.ProjectPath, today), CardActivity.MovedOn(today),
            WorkTimer.Sessions(today, today));
        if (review.Left.Count == 0)
        {
            await Settings.Dialogs.ShowMessageAsync(this, review.Text, "Fine giornata");
            return;
        }

        if (await Settings.Dialogs.ConfirmAsync(this, review.Text + "\n\nLi rimando a domani? Saranno i primi del piano di domattina.",
                "Rimanda a domani", "Fine giornata"))
        {
            DayPlan.Save(_settings.ProjectPath, today.AddDays(1), review.Left);
            ShowToast("🌙 Domani: " + string.Join(", ", review.Left));
            Render();
        }
    }

    /// <summary>The button on a line of "Da guardare oggi": settles it without leaving the Panoramica.</summary>
    private async void OnAttentionQuickClick(object? sender, RoutedEventArgs e)
    {
        e.Handled = true; // not the line's own click too
        if ((sender as Control)?.DataContext is not AttentionRow { QuickKey: var key })
        {
            return;
        }

        var today = DateOnly.FromDateTime(DateTime.Today);
        if (key.StartsWith("said:", StringComparison.Ordinal))
        {
            _dueCommitments = null; // read again
            await SetSaidDoneAsync(key["said:".Length..], done: true);
        }
        else if (key.StartsWith("review:", StringComparison.Ordinal)
                 && _cards.FirstOrDefault(c => c.Column.Key == "valutare" && (c.Id ?? c.Item.Title) == key["review:".Length..]) is { } card)
        {
            var day = today.AddDays(7);
            await ReplaceCardAsync(card, ItemFields.Set(card.Item.Raw, "rivedere", day.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)),
                $"{card.Id ?? "Voce"}: si rivede il {day.ToString("d MMM", Cultures.Italian)}");
        }
        else if (key.StartsWith("repeat:", StringComparison.Ordinal)
                 && _board?.Columns.FirstOrDefault(c => c.Key == "fatti")?.Items.FirstOrDefault(i => i.Raw == key["repeat:".Length..]) is { } closed)
        {
            var id = NextTaskId();
            await AddTaskAsync(Recurrence.NewTask(closed, id, today), id, $"{id}: ricreato da {closed.Id ?? closed.Title}");
        }
        else if (key.StartsWith("risk:", StringComparison.Ordinal))
        {
            await RegisterRiskFromSignalAsync(key["risk:".Length..]);
        }
        else if (key.StartsWith("heard:", StringComparison.Ordinal))
        {
            var name = key["heard:".Length..];
            var book = LoadPeople();
            if (book.FileOf(name) is { } path && await WriteAsync(() => People.MarkContacted(path, name, today)))
            {
                ShowToast($"👤 Segnato: hai sentito {name} oggi");
                _vault.Refresh();
                AfterEdit();
            }
        }
    }

    private void OnAttentionMoreClick(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.Tag is string target)
        {
            OpenAttentionTarget(target);
        }
    }

    private void OpenAttentionTarget(string target)
    {
        if (target.StartsWith("task:", StringComparison.Ordinal))
        {
            OpenTask(target["task:".Length..]);
        }
        else if (target.StartsWith("view:", StringComparison.Ordinal))
        {
            ShowView(target["view:".Length..]);
        }
        else if (target.StartsWith("note:", StringComparison.Ordinal) && !OpenInNotesView(target["note:".Length..]))
        {
            NoteNotFound(target["note:".Length..]);
        }
    }

    /// <summary>A "3*,16,2*" grid of two panels: side by side, or (narrow) the second under the first.</summary>
    private static void StackPanels(Grid grid, bool narrow)
    {
        if (grid.Children.Count < 2 || (grid.RowDefinitions.Count > 1) == narrow)
        {
            return;
        }

        grid.ColumnDefinitions = narrow ? new ColumnDefinitions("*") : new ColumnDefinitions("3*,16,2*");
        grid.RowDefinitions = narrow ? new RowDefinitions("Auto,16,Auto") : new RowDefinitions("Auto");
        var second = grid.Children[1];
        Grid.SetColumn(second, narrow ? 0 : 2);
        Grid.SetRow(second, narrow ? 2 : 0);
    }

    // ---- Vault health -----------------------------------------------------------------------------------------

    private IReadOnlySet<string>? _elsewhere;

    private void RenderHealth(DateOnly today)
    {
        if (_board is null || _graph is null)
        {
            HealthPanel.IsVisible = false;
            return;
        }

        var checklists = TestNotes.ManualTests(_vault, _settings.TaskIdPattern);
        // The rest of the Obsidian vault is read once per window: links resolved there are not broken.
        _elsewhere ??= VaultHealth.TitlesElsewhere(_settings.ProjectPath);
        var all = VaultHealth.Check(_board, _graph, checklists, today, int.MaxValue, _elsewhere, _settings.ProjectPath, _settings.Mentor.StaleFactDays);
        HealthPanel.IsVisible = true;
        HealthList.ItemsSource = all.Take(8).ToList();
        HealthOk.IsVisible = all.Count == 0;
        HealthTitle.Label = all.Count == 0 ? "🩺 Salute del vault"
            : all.Count > 8 ? $"🩺 Salute del vault · {all.Count} cose da sistemare (le prime 8)"
            : $"🩺 Salute del vault · {all.Count} cos{(all.Count == 1 ? "a" : "e")} da sistemare";
    }

    /// <summary>"Crea la nota": an empty note with the linked name, next to the project's notes, then opened.</summary>
    private async void OnCreateMissingNoteClick(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is not HealthIssue { MissingTitle: { } title })
        {
            return;
        }

        var relative = title.Replace('\\', '/').Trim('/') + ".md";
        if (await WriteAsync(() => VaultWriter.CreateNote(FullPath(relative), Path.GetFileName(title))))
        {
            AfterEdit();
            OpenInNotesView(relative);
        }
    }

    /// <summary>"Collega a «X»": the broken link in its note now points at the existing note with a near-identical name.</summary>
    private async void OnRelinkClick(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is HealthIssue { MissingTitle: { } missing, Suggestion: { } suggestion, Target: { } note }
            && await WriteAsync(() => VaultWriter.ReplaceLink(FullPath(note), missing, suggestion)))
        {
            AfterEdit();
        }
    }

    // ---- Periodic checks --------------------------------------------------------------------------------------

    private void RenderChecks(DateOnly today)
    {
        var log = _vault.Notes.FirstOrDefault(n => n.Title.Equals(ProjectChecks.NoteTitle, StringComparison.OrdinalIgnoreCase));
        var checks = ProjectChecks.Status(log?.Content, _skills, today).Select(s => new PeriodicCheckView(s)).ToList();
        ChecksList.ItemsSource = checks;
        var due = checks.Count(c => c.IsDue);
        ChecksTitle.Label = due == 0 ? "🔁 Controlli periodici" : $"🔁 Controlli periodici · {due} da fare";
    }

    /// <summary>«Lancia»: the request (with the log line Claude adds at the end) in the chat, to review and send.</summary>
    private void OnLaunchCheckClick(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is PeriodicCheckView { CanRun: true } check)
        {
            AskRequested?.Invoke(ProjectChecks.Request(check.Status.Check, DateOnly.FromDateTime(DateTime.Today)));
        }
    }

    private void OnChecksTitleClick(object? sender, RoutedEventArgs e)
    {
        if (!OpenInNotesView(ProjectChecks.NoteTitle))
        {
            _ = Settings.Dialogs.ShowMessageAsync(this,
                "La nota «Controlli» non c'è ancora: la crea Claude al primo controllo lanciato da qui, con lo storico dei lanci.");
        }
    }

    private void OnHealthIssueClick(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is HealthIssue { Target: { } target })
        {
            OpenInNotesView(target);
        }
    }
}
