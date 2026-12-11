using System.ComponentModel;
using System.Globalization;
using System.Text.RegularExpressions;
using Avalonia.Media;
using Buddy.Core.Vault;

namespace Buddy.App.Project;

/// <summary>A board column as shown: title, count, accent colour, its buttons and the cards that pass the filter.</summary>
public sealed class ColumnView(BoardColumn column, IReadOnlyList<CardView> cards, IReadOnlyList<FlowAction> actions)
{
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
    public string OverdueText => Cards.Count(c => c.IsOverdue) is > 0 and var n ? $"{n} da rivedere" : "";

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
    public CardView(BoardItem item, BoardColumn column, DateOnly today, Buddy.Core.Repo.PullRequestInfo? pullRequest = null,
        (int Done, int Total)? manualTests = null)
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

    /// <summary>The open pull request of the card's task (GitHub or Azure Repos), when there is one.</summary>
    public Buddy.Core.Repo.PullRequestInfo? PullRequest { get; }

    public bool HasChips => Chips.Count > 0;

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
        if (item.Field("priorita", "priority") is { } priority)
        {
            chips.Add(new Chip(priority, priority.Contains('1') ? ChipKind.Hot : priority.Contains('2') ? ChipKind.Warm : ChipKind.Plain));
        }

        if (item.Due is { } due)
        {
            // A passed review date of an idea (Da valutare) is a nudge, amber; red stays for real deadlines.
            var late = item.IsDue(today) && !item.Done && !item.Rejected;
            var kind = !late ? ChipKind.Plain : columnKey == "valutare" ? ChipKind.Warm : ChipKind.Hot;
            chips.Add(new Chip($"{(late ? "⏰" : "📅")} {item.DueLabel} {due.ToString("d MMM", Culture)}", kind));
        }

        if (item.Field(Buddy.Core.Vault.Reminders.Field) is { } remind && DateOnly.TryParse(remind, CultureInfo.InvariantCulture, out var remindOn))
        {
            chips.Add(new Chip($"🔔 {remindOn.ToString("d MMM", Culture)}", remindOn <= today ? ChipKind.Warm : ChipKind.Plain));
        }

        if (item.Field(Buddy.Core.Vault.People.CardField) is { } who)
        {
            chips.Add(new Chip($"👤 {who}", item.Waiting ? ChipKind.Warm : ChipKind.Plain));
        }

        if (item.Field("stima", "estimate") is { } estimate)
        {
            chips.Add(new Chip($"⏱ {estimate}", ChipKind.Plain));
        }

        if (item.Field("consiglio") is { } advice)
        {
            chips.Add(new Chip($"consiglio {advice}", ChipKind.Plain));
        }

        if (item.Field("tipo", "type") is { } type)
        {
            chips.Add(new Chip(type, ChipKind.Plain));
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
