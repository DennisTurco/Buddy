using System.ComponentModel;
using System.Globalization;
using System.Text.RegularExpressions;
using Avalonia.Media;
using Buddy.Core.Vault;

namespace Buddy.App.Project;

/// <summary>A board column as shown: title, count, accent colour, its buttons and the cards that pass the filter.</summary>
/// <param name="limit">Most cards before the column warns (see the settings); 0 = none.</param>
public sealed class ColumnView(BoardColumn column, IReadOnlyList<CardView> cards, IReadOnlyList<FlowAction> actions, int limit = 0)
{
    /// <summary>More cards than the limit set for the column: its head says so and its edge turns amber.</summary>
    public bool IsOverLimit => limit > 0 && Column.Items.Count > limit;

    public BoardColumn Column { get; } = column;

    public string Header => $"{Column.Icon}  {Column.Title}";

    public IReadOnlyList<CardView> Cards { get; } = cards;

    public string Count => Cards.Count == Column.Items.Count ? $"{Cards.Count}" : $"{Cards.Count}/{Column.Items.Count}";

    public bool IsEmpty => Cards.Count == 0;

    public string EmptyText => Column.Items.Count == 0 ? EmptyFor(Column.Key) : "Nessuna voce con questo filtro";

    public IBrush Accent { get; } = Flow.Accent(column.Key);

    public string NoteTip => $"{Column.NotePath} — click per aprirla in Obsidian";

    public IReadOnlyList<FlowAction> Actions { get; } = actions;

    /// <summary>The column takes items written by hand ("＋": appunti, Da fare, In attesa, Da controllare).</summary>
    public bool CanAdd => Buddy.Core.Vault.BoardEntries.Sections.ContainsKey(Column.Key);

    public string AddTip => Column.Key == "appunti" ? "Nuovo appunto: titolo, dettagli e tag" : $"Nuova voce in «{Column.Title}», con tutti i campi";

    public bool HasActions => Actions.Count > 0 && Column.Items.Count > 0;

    /// <summary>
    /// "14 da rivedere" in the column's head: the review dates that have passed, said once for the column instead of a
    /// red badge on every card.
    /// </summary>
    public string OverdueText =>
        IsOverLimit ? Column.Key switch
        {
            "corso" => $"{Column.Items.Count} insieme: chiudine uno prima di iniziarne altri",
            "controllare" => $"{Column.Items.Count} da rivedere, il massimo è {limit}: rivedine qualcuno prima di aggiungerne",
            _ => $"{Column.Items.Count} card, il massimo è {limit}: smistane o rifiutane qualcuna",
        }
        : Cards.Count(c => c.IsOverdue) is > 0 and var n ? $"{n} da rivedere" : "";

    public bool HasOverdue => OverdueText.Length > 0;

    private static string EmptyFor(string key) => key switch
    {
        "appunti" => "Inbox vuota ✨",
        "todo" => "Niente da fare: tutto in pari 🎉",
        "corso" => "Niente in corso: trascina qui un task o usa ▶ Inizia",
        "controllare" => "Niente da rivedere",
        _ => "Vuota",
    };
}

/// <summary>One item: a compact card on the board, the full view in the side panel.</summary>
public sealed class CardView : INotifyPropertyChanged
{
    private static readonly CultureInfo Culture = CultureInfo.GetCultureInfo("it-IT");
    private bool _isSelected;

    /// <param name="pullRequest">The open PR of the card's task, if known: its CI (and review) becomes a chip.</param>
    /// <param name="manualTests">Cases ticked and total in the task's manual tests document, if it has one.</param>
    /// <param name="unchangedSince">Since when the task has not changed (see <see cref="Buddy.Core.Vault.CardActivity"/>).</param>
    /// <param name="board">What the card needs from the rest of the board: its blockers' state, its timer, today's plan.</param>
    public CardView(BoardItem item, BoardColumn column, DateOnly today, Buddy.Core.Repo.PullRequestInfo? pullRequest = null,
        (int Done, int Total)? manualTests = null, DateOnly? unchangedSince = null, CardContext? board = null)
    {
        Item = item;
        Column = column;
        Accent = Flow.Accent(column.Key);
        PullRequest = pullRequest;
        _today = today;
        IsOverdue = item.Due is not null && item.IsDue(today) && !item.Done && !item.Rejected;
        var chips = BuildChips(item, today, column.Key);
        if (pullRequest is { } pr)
        {
            // The review in a chip of its own: each chip starts with its icon (see Icons.Split), none in the middle.
            if (pr.Review == "CHANGES_REQUESTED")
            {
                chips.Insert(0, new Chip("✏ modifiche richieste", ChipKind.Hot));
            }
            else if (pr.Review == "APPROVED")
            {
                chips.Insert(0, new Chip("👍 approvata", ChipKind.Good));
            }

            chips.Insert(0, new Chip(
                (pr.Checks switch { "success" => "✅ CI", "failure" => "❌ CI", "pending" => "⏳ CI", _ => "PR" }) + $" #{pr.Number}",
                pr.Checks switch { "success" => ChipKind.Good, "failure" => ChipKind.Hot, "pending" => ChipKind.Warm, _ => ChipKind.Plain }));
        }

        // Manual tests of an open task: how far along, without opening it (green when all ticked).
        if (manualTests is { Total: > 0 } manual && !item.Done && !item.Rejected)
        {
            chips.Insert(0, new Chip($"🧪 {manual.Done}/{manual.Total}",
                manual.Done == manual.Total ? ChipKind.Good : manual.Done > 0 ? ChipKind.Warm : ChipKind.Plain));
        }

        // In progress or waiting and not touched for days: said on the card (see CardActivity).
        if (column.Key is "corso" or "attesa" && Buddy.Core.Vault.CardActivity.Label(unchangedSince, today) is { } stale)
        {
            StaleText = stale;
            chips.Insert(0, new Chip("⏳ " + stale, ChipKind.Warm));
        }

        if (board is not null && !item.Done && !item.Rejected)
        {
            // [dopo:: T-004]: blocked while T-004 is open, then said to be free.
            var open = item.After.Where(id => board.Open.Contains(id)).ToList();
            Blockers = open;
            if (open.Count > 0)
            {
                chips.Insert(0, new Chip("🔒 dopo " + string.Join(", ", open), ChipKind.Hot));
            }
            else if (item.After.Count > 0)
            {
                chips.Insert(0, new Chip("🔓 " + string.Join(", ", item.After) + " chiuso", ChipKind.Good));
            }

            if (item.Id is { } planned && board.Planned.Contains(planned))
            {
                IsPlanned = true;
                chips.Insert(0, new Chip("🎯 oggi", ChipKind.Good));
            }

            if (item.Id is { } timed && board.Timers.TryGetValue(timed, out var started))
            {
                TimerStarted = started;
                chips.Insert(0, new Chip("⏱ in corso da " + Buddy.Core.Vault.WorkTimer.Format(DateTime.Now - started), ChipKind.Warm));
            }
        }

        // Parent and subtasks, said on open and closed cards alike: the archive keeps the grouping visible.
        if (board is not null && item.Id is { } parent && board.Children?.TryGetValue(parent, out var children) == true)
        {
            Subtasks = children;
            chips.Insert(0, new Chip($"☑ {children.Done}/{children.Total} sottotask", children.Done == children.Total ? ChipKind.Good : ChipKind.Plain));
        }

        if (item.Parent is { } of)
        {
            chips.Add(new Chip("↑ parte di " + of, ChipKind.Plain));
        }

        var hasWorked = false;
        if (item.Worked is { } worked && TimerStarted is null)
        {
            // Time worked against the estimate: a chip of its own, so the estimate leaves the quiet line.
            hasWorked = true;
            var estimate = item.Field("stima", "estimate");
            chips.Add(new Chip(Buddy.Core.Vault.WorkTimer.Label(worked, estimate),
                Buddy.Core.Vault.WorkTimer.Over(worked, estimate) ? ChipKind.Warm : ChipKind.Plain));
        }

        Meta = MetaOf(item, hasWorked);
        Chips = chips;
        WaitingBanner = item.IsDue(today) ? "🔓 Non aspetta più" : "⏸ In attesa";
        Priority = item.Field("priorita", "priority") is { } p && Regex.Match(p, @"\d") is { Success: true } m ? int.Parse(m.Value, CultureInfo.InvariantCulture) : 9;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public BoardItem Item { get; }

    public BoardColumn Column { get; }

    public IBrush Accent { get; }

    public string? Id => Item.Id;

    public bool HasId => Item.Id is not null;

    /// <summary>The tracker card it was imported from (or the issue made from it): GitHub, Jira, Azure Boards.</summary>
    public string? SourceLink => _sourceLink ??= Buddy.Core.Tracker.IssueFromCard.LinkOf(Item) ?? "";

    private string? _sourceLink;

    public bool HasSourceLink => SourceLink is { Length: > 0 };

    /// <summary>"Jira", "GitHub", "Azure": the label of the tile's link button.</summary>
    public string SourceName => HasSourceLink ? Buddy.Core.Tracker.IssueFromCard.Source(SourceLink!) : "";

    /// <summary>"Apri Jira ABC-12 · https://…": the button's tooltip.</summary>
    public string SourceTip => HasSourceLink ? $"Apri {Buddy.Core.Tracker.IssueFromCard.Label(SourceLink!)} · {SourceLink}" : "";

    /// <summary>The item's tags ([tag:: bug] or [tag:: bug, ui]), shown as coloured labels next to the id.</summary>
    public IReadOnlyList<TagOption> TagChips => Item.TagList.Select(t => new TagOption(t, Tags.Brush(t), false)).ToList();

    public bool HasTag => Item.TagList.Count > 0;

    public string Title => Item.Title.Replace("`", "");

    /// <summary>A ⏸ task, shown in Da fare with a band and its own colour.</summary>
    public bool IsWaiting => Column.Key == "attesa";

    /// <summary>"⏸ In attesa", or "🔓 Non aspetta più" once its "fino" day has come (the date itself is a chip).</summary>
    public string WaitingBanner { get; }

    public bool IsClosed => Item.Done || Item.Rejected;

    private readonly DateOnly _today;

    /// <summary>Its date (review, deadline) has passed: counted in the column's head (see <see cref="ColumnView.OverdueText"/>).</summary>
    public bool IsOverdue { get; }

    /// <summary>"15 ott": the year only when it is not this one (the full date is in <see cref="DateTip"/>).</summary>
    public string DateText => Item.Date is { } date
        ? date.ToString(date.Year == _today.Year ? "d MMM" : "d MMM yyyy", Culture)
        : "";

    /// <summary>"scritta mercoledì 15 ottobre 2026 · 6 settimane fa": the date's tooltip.</summary>
    public string? DateTip => Item.Date is { } date ? $"scritta {date.ToString("dddd d MMMM yyyy", Culture)} · {Ago(date, _today)}" : null;

    internal static string Ago(DateOnly date, DateOnly today) => (today.DayNumber - date.DayNumber) switch
    {
        <= 0 => "oggi",
        1 => "ieri",
        < 14 and var d => $"{d} giorni fa",
        < 60 and var d => $"{d / 7} settimane fa",
        var d => $"{d / 30} mesi fa",
    };

    public string? Note => Item.Note;

    public bool HasNote => !string.IsNullOrWhiteSpace(Item.Note);

    public IReadOnlyList<Chip> Chips { get; }

    /// <summary>The open tasks it waits for ([dopo::]); empty when free.</summary>
    public IReadOnlyList<string> Blockers { get; } = [];

    public bool IsBlocked => Blockers.Count > 0;

    /// <summary>Its subtasks ([parte:: this ID]): closed and total; null when it has none.</summary>
    public (int Done, int Total)? Subtasks { get; }

    public bool HasOpenSubtasks => Subtasks is { } s && s.Done < s.Total;

    /// <summary>Among today's three (🎯 Pianifica la giornata).</summary>
    public bool IsPlanned { get; }

    /// <summary>When its timer started, while it runs.</summary>
    public DateTime? TimerStarted { get; }

    /// <summary>"ferma da 6 giorni" for a task in progress or waiting that has not changed; null otherwise.</summary>
    public string? StaleText { get; }

    /// <summary>The open pull request of the card's task (GitHub or Azure Repos), when there is one.</summary>
    public Buddy.Core.Repo.PullRequestInfo? PullRequest { get; }

    public bool HasChips => Chips.Count > 0;

    /// <summary>"P2 · 6h · Startup": priority (but P1, a chip), estimate and type, in the muted ink next to the ID.</summary>
    public string Meta { get; }

    /// <summary>The quiet line after the ID: " · P2 · 6h", or the meta alone for an item without an ID.</summary>
    public string HeadMeta => Meta.Length == 0 ? "" : HasId ? "  ·  " + Meta : Meta;

    private static bool IsTopPriority(string? priority) => priority is not null && priority.Contains('1');

    /// <param name="timed">The time worked is shown as a chip with the estimate in it: the estimate is not repeated.</param>
    private static string MetaOf(BoardItem item, bool timed)
    {
        var parts = new List<string>();
        if (item.Field("priorita", "priority") is { Length: > 0 } priority && !IsTopPriority(priority))
        {
            parts.Add(priority.Trim());
        }

        if (!timed && item.Field("stima", "estimate") is { Length: > 0 } estimate)
        {
            parts.Add(estimate.Trim());
        }

        if (item.Field("tipo", "type") is { Length: > 0 } type)
        {
            parts.Add(type.Trim());
        }

        return string.Join("  ·  ", parts);
    }

    /// <summary>1 for P1 … 9 when there is no priority: the board sorts "Da fare" by it.</summary>
    public int Priority { get; }

    public string ColumnLabel => $"{Column.Icon} {Column.Title}";

    /// <summary>The nested lines as written in the note (lists, and lines that go on the text above), not one bullet per line.</summary>
    public string DetailsMarkdown => NoteLinks.ToMarkdown(Buddy.Core.Vault.ProjectBoard.NestedText(Item.Raw) is { Length: > 0 } nested
        ? nested
        : string.Join('\n', Item.Details.Select(d => "- " + d)), Folder, Root);

    public bool HasDetails => Item.Details.Count > 0;

    public string NoteMarkdown => NoteLinks.ToMarkdown(Item.Note ?? "", Folder, Root);

    /// <summary>The project folder: images embedded in the card (![[…]]) are found under it.</summary>
    public string? Root { get; init; }

    private string? Folder => Root is null ? null : Path.GetDirectoryName(Path.Combine(Root, Column.NotePath));

    private bool _isRenaming;

    /// <summary>Its title is being edited on the board (double click), in a box in place of the text.</summary>
    public bool IsRenaming
    {
        get => _isRenaming;
        set
        {
            if (_isRenaming != value)
            {
                _isRenaming = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsRenaming)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsNotRenaming)));
            }
        }
    }

    public bool IsNotRenaming => !_isRenaming;

    private bool _isMarked;

    /// <summary>Chosen with Ctrl+click, to change several cards at once (the board's selection bar).</summary>
    public bool IsMarked
    {
        get => _isMarked;
        set
        {
            if (_isMarked != value)
            {
                _isMarked = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsMarked)));
            }
        }
    }

    /// <summary>The card's identity across a re-render (its ID, or its text without one).</summary>
    public string Key => Item.Id ?? Column.Key + "\n" + Item.Raw;

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected != value)
            {
                _isSelected = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected)));
            }
        }
    }

    /// <summary>Same item after a reload (the board is rebuilt): same note and same text, or same id.</summary>
    public bool SameAs(CardView other) =>
        Column.Key == other.Column.Key && (Item.Raw == other.Item.Raw || (Id is not null && Id == other.Id));

    private static List<Chip> BuildChips(BoardItem item, DateOnly today, string columnKey)
    {
        var chips = new List<Chip>();
        // Only P1 stands out as a chip; P2 and P3, the usual case, go on the card's quiet line (see Meta).
        if (IsTopPriority(item.Field("priorita", "priority")) && item.Field("priorita", "priority") is { } priority)
        {
            chips.Add(new Chip(priority, ChipKind.Hot));
        }

        if (item.Due is { } due)
        {
            // A passed review date of an idea (Da valutare) is counted once in the column's head: the card stays
            // quiet. Red stays for real deadlines.
            var late = item.IsDue(today) && !item.Done && !item.Rejected;
            var kind = !late || columnKey == "valutare" ? ChipKind.Plain : ChipKind.Hot;
            chips.Add(new Chip($"{(late ? "⏰" : "📅")} {item.DueLabel} {due.ToString("d MMM", Culture)}", kind));
        }

        if (item.Deadline is { } deadline && !item.Done && !item.Rejected)
        {
            var days = deadline.DayNumber - today.DayNumber;
            chips.Add(new Chip($"{(days < 0 ? "⏰ scaduto il" : "📅 scade")} {deadline.ToString("d MMM", Culture)}",
                days <= 0 ? ChipKind.Hot : days <= 3 ? ChipKind.Warm : ChipKind.Plain));
        }

        if (item.Field(Buddy.Core.Vault.Reminders.Field) is { } remind && DateOnly.TryParse(remind, CultureInfo.InvariantCulture, out var remindOn))
        {
            chips.Add(new Chip($"🔔 {remindOn.ToString("d MMM", Culture)}", remindOn <= today ? ChipKind.Warm : ChipKind.Plain));
        }

        if (item.Field(Buddy.Core.Vault.People.CardField) is { } who)
        {
            chips.Add(new Chip($"👤 {who}", item.Waiting ? ChipKind.Warm : ChipKind.Plain));
        }

        if (item.Field("consiglio") is { } advice)
        {
            // 🟢 / 🟡 / 🔴 as written by /valuta, possibly followed by a reason: said in words, coloured by the chip
            // (the reason is in the detail panel).
            var said = advice.Trim();
            chips.Add(said switch
            {
                _ when said.StartsWith("🟢", StringComparison.Ordinal) => new Chip("consiglio: sì", ChipKind.Good),
                _ when said.StartsWith("🟡", StringComparison.Ordinal) => new Chip("consiglio: forse", ChipKind.Warm),
                _ when said.StartsWith("🔴", StringComparison.Ordinal) => new Chip("consiglio: no", ChipKind.Hot),
                _ => new Chip($"consiglio: {said}", ChipKind.Plain),
            });
        }

        if (item.Rework > 0)
        {
            chips.Add(new Chip($"🔁 {item.Rework}", item.Rework > 1 ? ChipKind.Warm : ChipKind.Plain));
        }

        chips.AddRange(item.Tags.Select(t => new Chip(t, t.StartsWith("PR", StringComparison.OrdinalIgnoreCase) ? ChipKind.Good : ChipKind.Plain)));
        return chips;
    }
}

public enum ChipKind
{
    Plain,
    Good,
    Warm,
    Hot,
}

public sealed record Chip(string Text, ChipKind Kind)
{
    public bool IsGood => Kind == ChipKind.Good;

    public bool IsWarm => Kind == ChipKind.Warm;

    public bool IsHot => Kind == ChipKind.Hot;
}

/// <summary>What a card needs from the rest of the board, read once per render.</summary>
/// <param name="Open">IDs of the open tasks (not closed nor rejected).</param>
/// <param name="Timers">Running timers: task → start.</param>
/// <param name="Planned">Today's planned tasks.</param>
/// <param name="Children">Subtasks per parent: how many are closed, of how many.</param>
public sealed record CardContext(IReadOnlySet<string> Open, IReadOnlyDictionary<string, DateTime> Timers, IReadOnlySet<string> Planned,
    IReadOnlyDictionary<string, (int Done, int Total)>? Children = null);
