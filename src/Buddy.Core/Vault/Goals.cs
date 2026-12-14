using System.Text.RegularExpressions;

namespace Buddy.Core.Vault;

/// <summary>A goal of the Obiettivi note: "- **Nome** — perché conta" (the bold and the description are optional).</summary>
public sealed record Goal(string Name, string Description)
{
    /// <summary>Who follows it (a company goal's "Chi" column); empty when not said.</summary>
    public string Who { get; init; } = "";

    /// <summary>The intermediate milestones (a company goal's "Traguardi" column); empty when not said.</summary>
    public string Milestones { get; init; } = "";
}

/// <summary>One item of the flow under a goal, with the step it is in and, for a company goal, the project it is in.</summary>
public sealed record GoalItem(BoardItem Item, BoardColumn Column, string? Project = null);

/// <summary>
/// A goal with the board's items that serve it: closed, open (to do, waiting, in progress, to review) and ideas not
/// decided yet. <see cref="Goals.NoGoal"/> holds the open work that serves no goal.
/// </summary>
public sealed record GoalProgress(Goal Goal, IReadOnlyList<GoalItem> Done, IReadOnlyList<GoalItem> Open, IReadOnlyList<GoalItem> Ideas)
{
    public IEnumerable<GoalItem> Waiting => Open.Where(i => i.Column.Key == "attesa");

    public IEnumerable<GoalItem> InProgress => Open.Where(i => i.Column.Key == "corso");

    /// <summary>Closed out of closed and open, 0–100; null with nothing decided to do yet.</summary>
    public int? Percent => Done.Count + Open.Count == 0 ? null : Done.Count * 100 / (Done.Count + Open.Count);
}

/// <summary>
/// The strategy's view of the board: the goals of the project (the Obiettivi note) and the cards that serve each one,
/// linked by the inline field [obiettivo:: Nome]. A goal named on a card but not in the note still counts, so the
/// note is optional.
/// </summary>
public static partial class Goals
{
    public const string Note = "Obiettivi";

    /// <summary>The card field naming the goal ([obiettivo:: Nome]).</summary>
    public const string CardField = "obiettivo";

    public const string NoGoal = "Senza obiettivo";

    public const string Template =
        "# Obiettivi\n\nI risultati a cui serve il lavoro, dal più importante. Ogni task ci si collega con `[obiettivo:: Nome]`: "
        + "la pagina Obiettivi di Buddy mostra a che punto è ciascuno e cosa lo blocca.\n\n";

    private static readonly string[] OpenSteps = ["todo", "attesa", "corso", "controllare"];
    private static readonly string[] IdeaSteps = ["appunti", "valutare"];

    /// <summary>The goals of the note, in order: top-level list items, name before " — " (or " - ", ":").</summary>
    public static IReadOnlyList<Goal> Parse(string content)
    {
        var goals = new List<Goal>();
        foreach (Match match in Item().Matches(Decisions.StripExamples(content).Replace("\r\n", "\n")))
        {
            var text = match.Groups["text"].Value.Trim();
            var bold = Bold().Match(text);
            var (name, rest) = bold.Success && bold.Index == 0
                ? (bold.Groups["name"].Value, text[bold.Length..])
                : Split(text);
            name = name.Trim();
            if (name.Length > 0 && !goals.Any(g => Same(g.Name, name)))
            {
                goals.Add(new Goal(name, rest.Trim().TrimStart('—', '-', ':', '–').Trim()));
            }
        }

        return goals;
    }

    internal static (string Name, string Remainder) Split(string text)
    {
        foreach (var separator in new[] { " — ", " – ", " - ", ": " })
        {
            var at = text.IndexOf(separator, StringComparison.Ordinal);
            if (at > 0)
            {
                return (text[..at], text[at..]);
            }
        }

        return (text, "");
    }

    /// <summary>
    /// Each goal (the note's, then those only named on cards) with its items, and last <see cref="NoGoal"/> with the
    /// open work that names none (left out when there is none). Rejected items do not count.
    /// </summary>
    public static IReadOnlyList<GoalProgress> Group(ProjectBoard board, IReadOnlyList<Goal> goals)
    {
        var items = board.Columns.Where(c => c.Key != "rifiutati").SelectMany(c => c.Items.Select(i => new GoalItem(i, c))).ToList();
        var all = goals.ToList();
        foreach (var named in items.Select(i => GoalOf(i.Item)).OfType<string>())
        {
            if (!all.Any(g => Same(g.Name, named)))
            {
                all.Add(new Goal(named, ""));
            }
        }

        var result = all.Select(goal => Progress(goal, items.Where(i => GoalOf(i.Item) is { } name && Same(name, goal.Name)))).ToList();
        var loose = Progress(new Goal(NoGoal, "Il lavoro aperto che non dice a quale obiettivo serve."), items.Where(i => GoalOf(i.Item) is null));
        if (loose.Open.Count > 0)
        {
            result.Add(loose with { Done = [], Ideas = [] }); // only what is open: the closed and the ideas would be noise
        }

        return result;
    }

    /// <summary>The goal a card names, if any.</summary>
    public static string? GoalOf(BoardItem item) => item.Field(CardField, "goal")?.Trim() is { Length: > 0 } name ? name : null;

    internal static GoalProgress Progress(Goal goal, IEnumerable<GoalItem> items)
    {
        var list = items.ToList();
        return new GoalProgress(goal,
            list.Where(i => i.Column.Key == "fatti").ToList(),
            list.Where(i => OpenSteps.Contains(i.Column.Key)).ToList(),
            list.Where(i => IdeaSteps.Contains(i.Column.Key)).ToList());
    }

    internal static bool Same(string a, string b) => string.Equals(a.Trim(), b.Trim(), StringComparison.CurrentCultureIgnoreCase);

    /// <summary>The line to add to the note for a new goal.</summary>
    public static string Format(string name, string description) =>
        string.IsNullOrWhiteSpace(description) ? $"- **{name.Trim()}**" : $"- **{name.Trim()}** — {description.Trim()}";

    [GeneratedRegex(@"^[-*][ \t]+(?!\[[ xX]\])(?<text>.+)$", RegexOptions.Multiline)]
    private static partial Regex Item();

    [GeneratedRegex(@"\*\*(?<name>[^*]+)\*\*")]
    internal static partial Regex Bold();
}
