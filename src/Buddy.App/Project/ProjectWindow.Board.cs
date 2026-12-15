using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Buddy.Core.Vault;

namespace Buddy.App.Project;

/// <summary>
/// Board extras: dragging a card to another column (written to the vault) or onto "Chiudi" / "Rifiuta" (sent to
/// Claude as /chiudi or /rifiuta), reminders on a card ("ricordamelo il…"),
/// and estimate against reality in the side panel.
/// </summary>
public partial class ProjectWindow
{
    /// <summary>The periods of the Archivio's filter: label and days back (0 = everything).</summary>
    private static readonly (string Label, int Days)[] ArchivePeriodDays =
        [("Tutto", 0), ("Ultima settimana", 7), ("Ultimo mese", 31), ("Ultimi 3 mesi", 92), ("Ultimo anno", 366)];

    /// <summary>The Archivio's period, in days back (0 = everything); not remembered between sessions.</summary>
    private int _archiveDays;

    /// <summary>The Archivio's month ("2026-12"), picked instead of a period; null: none.</summary>
    private string? _archiveMonth;

    private void OnArchiveMonthClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (sender is Avalonia.Controls.Control { DataContext: MonthChip month })
        {
            _archiveMonth = month.IsSelected ? null : month.Key;
            _archiveDays = 0;
            Render();
        }
    }

    private void OnArchivePeriodClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (sender is Avalonia.Controls.Control { Tag: string label } && ArchivePeriodDays.FirstOrDefault(x => x.Label == label) is { Label: not null } period)
        {
            _archiveDays = period.Days;
            _archiveMonth = null;
            Render();
        }
    }

    private PointerPressedEventArgs? _dragPress;
    private Point _dragStart;
    private CardView? _dragCard;
    private Border? _dropHighlight;

    private void SetUpBoardDrag()
    {
        BoardColumns.AddHandler(PointerPressedEvent, OnCardPointerPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
        BoardColumns.AddHandler(PointerMovedEvent, OnCardPointerMoved, RoutingStrategies.Tunnel, handledEventsToo: true);
        BoardColumns.AddHandler(PointerReleasedEvent, (_, _) => _dragPress = null, RoutingStrategies.Tunnel, handledEventsToo: true);

        // On the whole page: the columns and, under them while dragging, the "close" and "refuse" zones.
        BoardPage.AddHandler(DragDrop.DragOverEvent, OnColumnDragOver);
        BoardPage.AddHandler(DragDrop.DragLeaveEvent, (_, _) => HighlightDrop(null));
        BoardPage.AddHandler(DragDrop.DropEvent, OnColumnDrop);
    }

    private void OnCardPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        _dragPress = null;
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed && CardUnder(e.Source) is { } card
            && BoardMoves.Movable.Contains(card.Column.Key) && card.Item.Raw.Length > 0 && !_editingCard)
        {
            _dragPress = e;
            _dragStart = e.GetPosition(this);
            _dragCard = card;
        }
    }

    /// <summary>A press that moves a few pixels becomes a drag; a still click still opens the side panel.</summary>
    private async void OnCardPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_dragPress is not { } press || _dragCard is null)
        {
            return;
        }

        var delta = e.GetPosition(this) - _dragStart;
        if (Math.Abs(delta.X) + Math.Abs(delta.Y) < 8)
        {
            return;
        }

        _dragPress = null;
        var data = new DataTransfer();
        data.Add(DataTransferItem.CreateText("buddy-card"));
        ShowCloseZones(_dragCard);
        // The card left behind fades to an outline in the accent: where it comes from while it travels.
        var dragged = (press.Source as Visual)?.GetSelfAndVisualAncestors().OfType<Border>().FirstOrDefault(b => b.Classes.Contains("card"));
        dragged?.Classes.Add("dragging");
        try
        {
            await DragDrop.DoDragDropAsync(press, data, DragDropEffects.Move);
        }
        finally
        {
            dragged?.Classes.Remove("dragging");
            HighlightDrop(null);
            CloseZones.IsVisible = false;
            _dragCard = null;
        }
    }

    /// <summary>While dragging a task: "✅ Chiudi" and "🚫 Rifiuta" under the columns, when the card can go there.</summary>
    private void ShowCloseZones(CardView card)
    {
        var close = card.HasId && BoardMoves.ClosingSkill(card.Column.Key, "fatti") is { } c && _skills.Contains(c);
        var refuse = card.HasId && BoardMoves.ClosingSkill(card.Column.Key, "rifiutati") is { } r && _skills.Contains(r);
        CloseZoneDone.IsVisible = close;
        CloseZoneRejected.IsVisible = refuse;
        CloseZones.IsVisible = close || refuse;
    }

    /// <summary>Dropped where it already is: its own column, or Da fare for a ⏸ task (it is shown there).</summary>
    private static bool SameColumn(string from, string to) => from == to || (from, to) is ("attesa", "todo");

    private bool CanDrop(CardView card, string to) =>
        SameColumn(card.Column.Key, to) ? false
        : to is "fatti" or "rifiutati" ? card.HasId && BoardMoves.ClosingSkill(card.Column.Key, to) is { } skill && _skills.Contains(skill)
        : card.Column.Key == "appunti" && to is "todo" or "valutare" ? true // a form makes it a task
        : BoardMoves.Refusal(card.Column.Key, to) is null;

    private void OnColumnDragOver(object? sender, DragEventArgs e)
    {
        var target = DropTargetUnder(e.Source);
        var allowed = _dragCard is { } card && target is { } t && CanDrop(card, t.Key);
        e.DragEffects = allowed ? DragDropEffects.Move : DragDropEffects.None;
        HighlightDrop(allowed ? target!.Value.Border : null);
    }

    private async void OnColumnDrop(object? sender, DragEventArgs e)
    {
        HighlightDrop(null);
        CloseZones.IsVisible = false;
        if (_dragCard is not { } card || DropTargetUnder(e.Source) is not { } target || SameColumn(card.Column.Key, target.Key))
        {
            return;
        }

        if (target.Key is "fatti" or "rifiutati")
        {
            await CloseWithSkillAsync(card, target.Key);
            return;
        }

        if (card.Column.Key == "appunti" && target.Key is "todo" or "valutare")
        {
            await PromoteAppuntoAsync(card, target.Key);
            return;
        }

        if (BoardMoves.Refusal(card.Column.Key, target.Key) is { } refusal)
        {
            if (refusal.Length > 0)
            {
                await Settings.Dialogs.ShowMessageAsync(this, refusal);
            }

            return;
        }

        await MoveCardAsync(card, target.Key);
    }

    /// <summary>Moves a card to the column <paramref name="key"/> (Da fare, In attesa, In corso…), in the vault.</summary>
    internal async Task MoveCardAsync(CardView card, string key)
    {
        if (_board?.Columns.FirstOrDefault(c => c.Key == key) is not { } target)
        {
            return;
        }

        MoveUndo? undo = null;
        if (await WriteAsync(() => undo = BoardMoves.MoveWithUndo(_settings.ProjectPath, card.Column, card.Item, target)))
        {
            AfterEdit();
            if (undo is not null)
            {
                OfferUndo(undo);
            }
        }
    }

    /// <summary>
    /// Replaces a card's text in its note and offers "↶ Annulla" (also Ctrl+Z) for it, like a move: quick edits are
    /// one click, and so is taking them back.
    /// </summary>
    private async Task<bool> ReplaceCardAsync(CardView card, string text, string message)
    {
        if (text == card.Item.Raw)
        {
            return false;
        }

        MoveUndo? undo = null;
        var path = FullPath(card.Column.NotePath);
        if (!await WriteAsync(() => undo = MoveUndo.Edit(path, message, () => VaultWriter.ReplaceBlock(path, card.Item.Raw, text))))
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

    /// <summary>The last move, while its "Annulla" is offered.</summary>
    private MoveUndo? _undo;

    private Avalonia.Threading.DispatcherTimer? _undoTimer;

    private static readonly TimeSpan UndoTime = TimeSpan.FromSeconds(8);

    private void OfferUndo(MoveUndo undo)
    {
        _undo = undo;
        UndoText.Text = undo.Message;
        UndoToast.IsVisible = true;
        _undoTimer ??= new Avalonia.Threading.DispatcherTimer(UndoTime, Avalonia.Threading.DispatcherPriority.Normal, (_, _) => HideUndo());
        _undoTimer.Stop();
        _undoTimer.Start();
    }

    private Avalonia.Threading.DispatcherTimer? _toastTimer;

    private static readonly TimeSpan ToastTime = TimeSpan.FromSeconds(2.2);

    /// <summary>
    /// A short confirmation at the bottom right ("✏ Voce salvata"): a leading emoji becomes its line icon. It fades
    /// out by itself; a new one replaces it and starts the time again.
    /// </summary>
    internal void ShowToast(string label)
    {
        InfoToastLabel.Label = label;
        InfoToast.Classes.Add("shown");
        _toastTimer ??= new Avalonia.Threading.DispatcherTimer(ToastTime, Avalonia.Threading.DispatcherPriority.Normal, (_, _) =>
        {
            _toastTimer?.Stop();
            InfoToast.Classes.Remove("shown");
        });
        _toastTimer.Stop();
        _toastTimer.Start();
    }

    private void HideUndo()
    {
        _undoTimer?.Stop();
        _undo = null;
        UndoToast.IsVisible = false;
    }

    private void OnUndoMoveClick(object? sender, RoutedEventArgs e) => _ = UndoMoveAsync();

    /// <summary>Puts the last moved card back (button or Ctrl+Z); false when there is nothing to undo.</summary>
    internal async Task<bool> UndoMoveAsync()
    {
        if (_undo is not { } undo)
        {
            return false;
        }

        HideUndo();
        string? problem = null;
        if (await WriteAsync(() => problem = undo.Undo()))
        {
            if (problem is not null)
            {
                await Settings.Dialogs.ShowMessageAsync(this, problem);
            }

            AfterEdit();
        }

        return true;
    }

    /// <summary>
    /// A task dropped on "Chiudi" or "Rifiuta": not moved by hand but sent to Claude as /chiudi ID PR or
    /// /rifiuta ID motivo, so the closed task gets its PR, cost, documentation, and the refused one its reason.
    /// </summary>
    internal async Task CloseWithSkillAsync(CardView card, string key)
    {
        if (card.Id is not { } id || BoardMoves.ClosingSkill(card.Column.Key, key) is not { } skill)
        {
            return;
        }

        if (skill == "chiudi" && card.HasOpenSubtasks)
        {
            var open = _cards.Where(c => c.Item.Parent is { } p && string.Equals(p, id, StringComparison.OrdinalIgnoreCase) && !c.IsClosed)
                .Select(c => c.Id ?? c.Title);
            await Settings.Dialogs.ShowMessageAsync(this, $"{id} ha ancora sottotask aperti ({string.Join(", ", open)}): chiudi prima quelli.");
            return;
        }

        var (title, question, command) = skill == "chiudi"
            ? ("Chiudi", card.Column.Key == "controllare"
                    ? "Link o numero della PR:"
                    : $"{id} non è passato da «Da controllare». Link o numero della PR (vuoto se non ce n'è una):",
                "/chiudi {id} {input}")
            : ("Rifiuta", Flow.RejectAsk, "/rifiuta {id} {input}");
        if (await Settings.Dialogs.AskAsync(this, $"{title} {id}", question) is not { } answer)
        {
            return;
        }

        if (skill == "chiudi" && card.Column.Key != "controllare" && answer.Trim().Length == 0)
        {
            answer = "senza PR";
        }

        ClaudeRequested?.Invoke(command.Replace("{id}", id).Replace("{input}", answer.Trim()).Trim());
    }

    private void HighlightDrop(Border? border)
    {
        if (_dropHighlight == border)
        {
            return;
        }

        // A class, not local values: the look (accent border, tinted background, fade) lives in the window's styles.
        _dropHighlight?.Classes.Remove("droptarget");
        _dropHighlight = border;
        border?.Classes.Add("droptarget");
    }

    private static CardView? CardUnder(object? source) =>
        (source as Visual)?.GetSelfAndVisualAncestors().OfType<Control>().Select(c => c.DataContext).OfType<CardView>().FirstOrDefault();

    /// <summary>The column (its key) or close zone (Tag "fatti" / "rifiutati") under the pointer.</summary>
    private static (string Key, Border Border)? DropTargetUnder(object? source)
    {
        var border = (source as Visual)?.GetSelfAndVisualAncestors().OfType<Border>()
            .FirstOrDefault(b => DragDrop.GetAllowDrop(b) && (b.Tag is string || b.DataContext is ColumnView));
        return border switch
        {
            { Tag: string key } => (key, border),
            { DataContext: ColumnView view } => (view.Column.Key, border),
            _ => null,
        };
    }

    // ---- Reminders --------------------------------------------------------------------------------------------

    /// <summary>"⏰ Ricordamelo…": a [promemoria:: date] field on the item; the buddy brings it back that day.</summary>
    private async void OnRemindClick(object? sender, RoutedEventArgs e)
    {
        if (_selected is not { } card || card.Item.Raw.Length == 0)
        {
            return;
        }

        var current = card.Item.Field("promemoria") ?? DateTime.Today.AddDays(1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var answer = await Settings.Dialogs.AskAsync(this, "Promemoria",
            "Quando te la ripropongo? (AAAA-MM-GG, oppure «lunedì», «domani», «+3» giorni; vuoto per toglierlo)", current);
        DateOnly? date = answer is null ? null : Reminders.ParseDay(answer, DateOnly.FromDateTime(DateTime.Today));
        if (answer is not null && date is null)
        {
            await Settings.Dialogs.ShowMessageAsync(this, $"Non capisco la data «{answer}».");
            return;
        }

        var updated = ItemFields.Set(card.Item.Raw, "promemoria", date?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "");
        await ReplaceCardAsync(card, updated, $"{card.Id ?? "Voce"}: promemoria {(date is { } d ? "il " + d.ToString("d MMMM", Cultures.Italian) : "tolto")}");
    }

    /// <summary>
    /// An appunto dropped on Da fare or Da valutare: the task form filled from it (title, tags, details as context);
    /// confirmed, the task is written with a new ID and the appunto leaves the inbox. One Annulla takes both back.
    /// </summary>
    internal async Task PromoteAppuntoAsync(CardView card, string to)
    {
        if (_board?.Columns.FirstOrDefault(c => c.Key == to) is not { } target || !BoardEntries.Sections.TryGetValue(to, out var section))
        {
            return;
        }

        var appunto = BoardEdits.ToEntry(card.Item, "appunti");
        var prefill = new NewEntry
        {
            Title = appunto.Title, Tags = appunto.Tags, Context = appunto.Details,
            Priority = card.Item.Field("priorita") ?? "P2",
        };
        var nextId = NextTaskId();
        var knownTags = Tags.Defaults.Select(d => d.Name).Concat(_board.Columns.SelectMany(c => c.Items).SelectMany(i => i.TagList));
        var form = new EntryFormWindow(to, nextId, knownTags, goals: GoalNames(), prefill: prefill)
        {
            LocalAi = LocalAi, People = PeopleNames(), NoteTitles = NoteTitles(), Types = CardTypes(), ParentChoices = ParentChoices(),
        };
        if (await (ShowEntryForm?.Invoke(form) ?? form.ShowAndWaitAsync(this)) is not { } entry)
        {
            return;
        }

        var id = entry.Id.Length > 0 ? entry.Id : nextId;
        var today = DateOnly.FromDateTime(DateTime.Today);
        var text = entry.Waiting ? BoardEntries.WaitingTask(entry, id) : BoardEntries.Task(entry, id, today);
        if (form.Deadline is { } deadline)
        {
            text = ItemFields.Set(text, "scadenza", deadline.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        }

        if (card.Item.Field(People.CardField) is { } who)
        {
            text = ItemFields.Set(text, People.CardField, who); // "@Gino" of the quick note stays with the task
        }

        var paths = new[] { FullPath(target.NotePath), FullPath(card.Column.NotePath) };
        var undos = new List<MoveUndo>();
        if (await WriteAsync(() =>
            {
                undos.Add(MoveUndo.Edit(paths[0], "", () => AppendTask(target, section, text, id)));
                undos.Add(MoveUndo.Edit(paths[1], "", () => VaultWriter.ReplaceBlock(paths[1], card.Item.Raw, "")));
            }))
        {
            AfterEdit();
            OfferUndo(MoveUndo.Combine($"Appunto → {id} in {target.Title}", undos));
        }
    }

    /// <summary>"＋ Sottotask": a task that is a part of this one ([parte:: ID]), with its priority, tags and goal.</summary>
    private async void OnCardSubtaskClick(object? sender, RoutedEventArgs e)
    {
        if (_selected is not { Id: { } id } card)
        {
            return;
        }

        var title = await Settings.Dialogs.AskAsync(this, "Sottotask", $"Titolo del sottotask di {id}:");
        if (string.IsNullOrWhiteSpace(title))
        {
            return;
        }

        var newId = NextTaskId();
        var text = $"- [ ] {newId} · {DateTime.Today:yyyy-MM-dd} · {title.Trim()}";
        foreach (var key in new[] { "priorita", "tag", "obiettivo" })
        {
            if (card.Item.Field(key) is { } value)
            {
                text = ItemFields.Set(text, key, value);
            }
        }

        await AddTaskAsync(ItemFields.Set(text, "parte", id), newId, $"{newId}: sottotask di {id}");
    }

    /// <summary>"🔒 Dopo…": the tasks this one waits for ([dopo:: T-004, T-005]); empty removes it.</summary>
    private async void OnCardAfterClick(object? sender, RoutedEventArgs e)
    {
        if (_selected is not { } card || card.Item.Raw.Length == 0)
        {
            return;
        }

        var answer = await Settings.Dialogs.AskAsync(this, "Dopo",
            "Quali task devono essere chiusi prima di questo? (ID separati da virgola, es. T-004, T-005; vuoto per togliere)",
            string.Join(", ", card.Item.After));
        if (answer is null)
        {
            return;
        }

        var ids = answer.Split([',', ' '], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(id => id.ToUpperInvariant()).Where(id => id != card.Item.Id).Distinct().ToList();
        var unknown = ids.Where(id => !_cards.Any(c => string.Equals(c.Id, id, StringComparison.OrdinalIgnoreCase))).ToList();
        if (unknown.Count > 0)
        {
            await Settings.Dialogs.ShowMessageAsync(this, $"Non trovo {string.Join(", ", unknown)} sulla Bacheca: controlla l'ID.");
            return;
        }

        await ReplaceCardAsync(card, ItemFields.Set(card.Item.Raw, "dopo", ids.Count == 0 ? null : string.Join(", ", ids)),
            $"{card.Id}: {(ids.Count == 0 ? "non aspetta più altri task" : "dopo " + string.Join(", ", ids))}");
    }

    /// <summary>"▶ Inizia" / "⏹ Ferma": the timer of the task; stopping adds the time to [tempo:: …] (Annulla puts it back running).</summary>
    private async void OnCardTimerClick(object? sender, RoutedEventArgs e)
    {
        if (_selected is not { Id: { } id } card)
        {
            return;
        }

        if (card.TimerStarted is not { } started)
        {
            WorkTimer.Start(id, DateTime.Now);
            ShowToast($"⏱ Timer avviato su {id}");
            Render();
            return;
        }

        var elapsed = WorkTimer.Stop(id, DateTime.Now, tags: card.Item.TagList) ?? TimeSpan.Zero;
        var total = WorkTimer.Add(card.Item.Worked, elapsed);
        if (!await ReplaceCardAsync(card, ItemFields.Set(card.Item.Raw, "tempo", total), $"{id}: +{WorkTimer.Format(elapsed)} (totale {total})"))
        {
            WorkTimer.Restore(id, started); // not written: the time is not lost
            Render();
        }
    }

    /// <summary>"⧉ Duplica": the same task in Da fare with a new ID, without its state, history, time and PR.</summary>
    private async void OnCardDuplicateClick(object? sender, RoutedEventArgs e)
    {
        if (_selected is not { Id: { } id } card)
        {
            return;
        }

        var newId = NextTaskId();
        var lines = BoardMoves.SetState(card.Item.Raw, null, id).Replace("\r\n", "\n").Split('\n');
        var first = System.Text.RegularExpressions.Regex.Replace(lines[0], @"^(\s*- )\[[ xX]\]", "$1[ ]");
        first = first.Replace(id + " · ", newId + " · ");
        first = System.Text.RegularExpressions.Regex.Replace(first, $@"(?<={System.Text.RegularExpressions.Regex.Escape(newId)} · )\d{{4}}-\d{{2}}-\d{{2}}",
            DateTime.Today.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
        foreach (var field in new[] { "tempo", "promemoria", "rivedere", "fino" })
        {
            first = ItemFields.Set(first, field, null);
        }

        var details = lines.Skip(1).Where(l => !l.TrimStart().StartsWith("- PR", StringComparison.OrdinalIgnoreCase)
                                               && !l.Contains("costo:", StringComparison.OrdinalIgnoreCase)).Select(l => l.Replace("✓ ", ""));
        if (await AddTaskAsync(string.Join('\n', details.Prepend(first)), newId, $"{newId}: copia di {id}"))
        {
            OpenTask(newId);
        }
    }

    /// <summary>"👤 Chi…": a [chi:: name] field on the item, the person it depends on (see the Persone page).</summary>
    private async void OnCardPersonClick(object? sender, RoutedEventArgs e)
    {
        if (_selected is not { } card || card.Item.Raw.Length == 0)
        {
            return;
        }

        var people = LoadPeople().All;
        var known = people.Count == 0
            ? "Nella pagina Persone non c'è ancora nessuno: scrivi comunque il nome."
            : "Persone: " + string.Join(", ", people.Select(p => p.Nicknames.Count > 0 ? p.Nicknames[0] : p.Name)) + ".";
        var answer = await Settings.Dialogs.AskAsync(this, "Chi",
            $"Da chi dipende questa voce, o chi devi sentire? (nome o soprannome; vuoto per togliere)\n{known}",
            card.Item.Field(People.CardField) ?? "", SuggestPeople);
        if (answer is null)
        {
            return;
        }

        var updated = ItemFields.Set(card.Item.Raw, People.CardField, answer.Trim());
        if (await WriteAsync(() => VaultWriter.ReplaceBlock(FullPath(card.Column.NotePath), card.Item.Raw, updated)))
        {
            // Someone new: their card in Persone, to fill in later (a click on them in the Persone page).
            if (answer.Trim().Length > 0)
            {
                var book = LoadPeople();
                var source = card.Item.Id is { } id ? $"dal task {id}" : $"dalla voce «{card.Item.Title}»";
                if (book.Find(answer) is null) // known in the project's note or in the shared one: nothing to add
                {
                    await WriteAsync(() => People.EnsureExists(book.NewPersonFile, answer, source, DateOnly.FromDateTime(DateTime.Today)));
                }
            }

            AfterEdit();
        }
    }

    // ---- Estimate against reality -----------------------------------------------------------------------------

    /// <summary>"⏱ stima 4h · 🗓 3 giorni lavorativi (2–5 nov) · 💳 7,22 $": what was planned and what happened.</summary>
    private static string? EstimateLine(CardView card, IReadOnlyList<TimelineEvent> events)
    {
        var parts = new List<string>();
        if (card.Item.Field("stima") is { } estimate)
        {
            parts.Add($"⏱ stima {estimate}");
        }

        if (events.Count > 0)
        {
            var first = events.Min(e => e.Date);
            var last = card.Column.Key is "fatti" or "controllare" && card.Item.Date is { } done ? done : events.Max(e => e.Date);
            var workdays = Enumerable.Range(0, Math.Max(1, last.DayNumber - first.DayNumber + 1))
                .Select(first.AddDays).Count(d => d.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday));
            parts.Add($"🗓 {Math.Max(1, workdays)} giorn{(workdays == 1 ? "o" : "i")} lavorativ{(workdays == 1 ? "o" : "i")} "
                      + $"({first.ToString("d MMM", Italian)}{(last != first ? $" – {last.ToString("d MMM", Italian)}" : "")})");
        }

        if (card.Item.Cost is { } cost)
        {
            parts.Add($"💳 {cost.ToString("0.00", Italian)} $");
        }

        return parts.Count <= 1 && card.Item.Field("stima") is null ? null : string.Join(" · ", parts);
    }
}
