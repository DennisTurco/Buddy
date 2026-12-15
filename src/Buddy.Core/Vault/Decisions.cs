using System.Globalization;
using System.Text.RegularExpressions;

namespace Buddy.Core.Vault;

/// <summary>
/// One line of the Decisioni note: "- 2026-11-06 · cosa — Perché: motivo · NUSR-2367", optionally with
/// "[rivedere:: 2027-03-01]": a choice made "for now", to look at again that day; "[atteso:: …]": what it should
/// bring; "[esito:: 2027-03-02 · giusta — …]": how it went, once looked at again.
/// </summary>
public sealed record Decision(DateOnly? Date, string What, string? Why, string? TaskId, string Raw, DateOnly? Review = null)
{
    /// <summary>What the decision was expected to bring, written when it was taken; null: not said.</summary>
    public string? Expected { get; init; }

    /// <summary>How it went, written when it was looked at again; null: not yet.</summary>
    public DecisionOutcome? Outcome { get; init; }

    /// <summary>Its review date has come.</summary>
    public bool IsDue(DateOnly today) => Review is { } review && review <= today;

    /// <summary>Worth looking back on: its review day came, or it said what to expect, has no review day and is a month old.</summary>
    public bool AwaitsOutcome(DateOnly today) =>
        IsDue(today) || (Outcome is null && Expected is not null && Review is null && Date is { } day && day.AddDays(30) <= today);
}

/// <summary>How a decision went: when it was looked at again, the verdict (see <see cref="Decisions.Verdicts"/>) and what happened.</summary>
public sealed record DecisionOutcome(DateOnly? Date, string Verdict, string Text);

public static partial class Decisions
{
    public const string Note = "Decisioni";
    public const string Section = "Voci";

    public static IReadOnlyList<Decision> Parse(string content, string taskIdPattern)
    {
        var taskId = new Regex(taskIdPattern);
        var decisions = new List<Decision>();
        foreach (Match match in Line().Matches(StripExamples(content)))
        {
            var text = match.Groups["text"].Value.Trim();
            DateOnly? review = null;
            if (ReviewField().Match(text) is { Success: true } field)
            {
                review = DateOnly.ParseExact(field.Groups[1].Value, "yyyy-MM-dd", CultureInfo.InvariantCulture);
                text = text.Remove(field.Index, field.Length).Trim();
            }

            string? expected = null;
            if (ExpectedField().Match(text) is { Success: true } expectedField)
            {
                expected = expectedField.Groups[1].Value.Trim();
                text = text.Remove(expectedField.Index, expectedField.Length).Trim();
            }

            DecisionOutcome? outcome = null;
            if (OutcomeField().Match(text) is { Success: true } outcomeField)
            {
                outcome = ParseOutcome(outcomeField.Groups[1].Value);
                text = text.Remove(outcomeField.Index, outcomeField.Length).Trim();
            }

            var why = (string?)null;
            var because = text.IndexOf("— Perché:", StringComparison.OrdinalIgnoreCase);
            if (because >= 0)
            {
                why = text[(because + "— Perché:".Length)..].Trim();
                text = text[..because].Trim();
            }

            // A trailing "· NUSR-2367" names the task; else the first id in the text.
            var id = (string?)null;
            var tail = (why ?? text).LastIndexOf(" · ", StringComparison.Ordinal);
            if (tail >= 0 && taskId.Match((why ?? text)[(tail + 3)..]) is { Success: true } trailing)
            {
                id = trailing.Value;
                if (why is not null)
                {
                    why = why[..tail].Trim();
                }
                else
                {
                    text = text[..tail].Trim();
                }
            }

            id ??= taskId.Match(text) is { Success: true } inText ? inText.Value : null;
            DateOnly? date = DateOnly.TryParse(match.Groups["date"].Value, CultureInfo.InvariantCulture, out var d) ? d : null;
            decisions.Add(new Decision(date, text, why, id, match.Value.Trim(), review)
            {
                Expected = string.IsNullOrWhiteSpace(expected) ? null : expected,
                Outcome = outcome,
            });
        }

        return decisions.OrderByDescending(d => d.Date ?? DateOnly.MinValue).ToList();
    }

    /// <summary>The text of a new Decisioni note, with its empty list.</summary>
    public const string Template = "# Decisioni\n\nScelte fatte e perché.\n\n## " + Section + "\n\n";

    /// <summary>The line to add to the note, in its format.</summary>
    public static string Format(DateOnly date, string what, string why, string? taskId, DateOnly? review = null,
        string? expected = null, DecisionOutcome? outcome = null) =>
        $"- {date:yyyy-MM-dd} · {what.ReplaceLineEndings(" ").Trim()} — Perché: {(why.Trim().Length == 0 ? "—" : why.ReplaceLineEndings(" ").Trim())}"
        + (taskId is null ? "" : $" · {taskId}")
        + (review is { } day ? $" [{ReviewKey}:: {day:yyyy-MM-dd}]" : "")
        + (string.IsNullOrWhiteSpace(expected) ? "" : $" [{ExpectedKey}:: {FieldText(expected)}]")
        + (outcome is null ? "" : $" [{OutcomeKey}:: {FormatOutcome(outcome)}]");

    /// <summary>The same decision written again with a new outcome, review date and expectation (date, what, why and task kept).</summary>
    public static string WithOutcome(Decision decision, DecisionOutcome? outcome, DateOnly? review, string? expected) =>
        Format(decision.Date ?? DateOnly.FromDateTime(DateTime.Today), decision.What, decision.Why is null or "—" ? "" : decision.Why,
            decision.TaskId, review, expected, outcome);

    /// <summary>The field of a decision to look at again on a day.</summary>
    public const string ReviewKey = "rivedere";

    /// <summary>The field of what the decision should bring.</summary>
    public const string ExpectedKey = "atteso";

    /// <summary>The field of how the decision went.</summary>
    public const string OutcomeKey = "esito";

    /// <summary>How a decision turned out, from best to worst.</summary>
    public static readonly IReadOnlyList<string> Verdicts = ["giusta", "in parte", "sbagliata"];

    /// <summary>How many looked-back decisions per verdict, in <see cref="Verdicts"/>' order.</summary>
    public static IReadOnlyList<(string Verdict, int Count)> Tally(IEnumerable<Decision> decisions)
    {
        var outcomes = decisions.Select(d => d.Outcome?.Verdict).OfType<string>().ToList();
        return Verdicts.Select(v => (v, outcomes.Count(o => o == v))).ToList();
    }

    /// <summary>"2027-03-02 · giusta — what happened" (the text may be empty).</summary>
    internal static string FormatOutcome(DecisionOutcome outcome) =>
        (outcome.Date is { } day ? $"{day:yyyy-MM-dd} · " : "") + outcome.Verdict
        + (string.IsNullOrWhiteSpace(outcome.Text) ? "" : $" — {FieldText(outcome.Text)}");

    internal static DecisionOutcome ParseOutcome(string text)
    {
        text = text.Trim();
        DateOnly? date = null;
        if (text.Length >= 10 && DateOnly.TryParseExact(text[..10], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
        {
            date = day;
            text = text[10..].TrimStart(' ', '·').Trim();
        }

        var dash = text.IndexOf('—');
        var head = (dash < 0 ? text : text[..dash]).Trim();
        var verdict = Verdicts.FirstOrDefault(v => head.Equals(v, StringComparison.OrdinalIgnoreCase));
        return verdict is null
            ? new DecisionOutcome(date, "", text)
            : new DecisionOutcome(date, verdict, dash < 0 ? "" : text[(dash + 1)..].Trim());
    }

    /// <summary>A text that fits in a [campo:: …]: one line, no square brackets.</summary>
    private static string FieldText(string text) => text.ReplaceLineEndings(" ").Replace('[', '(').Replace(']', ')').Trim();

    internal static string StripExamples(string content) => Examples().Replace(content, "");

    [GeneratedRegex(@"^- (?<date>\d{4}-\d{2}-\d{2})\s*·\s*(?<text>[^\n]+)$", RegexOptions.Multiline)]
    private static partial Regex Line();

    [GeneratedRegex(@"\s*\[rivedere::\s*(\d{4}-\d{2}-\d{2})\s*\]")]
    private static partial Regex ReviewField();

    [GeneratedRegex(@"\s*\[atteso::\s*([^\]]*)\]")]
    private static partial Regex ExpectedField();

    [GeneratedRegex(@"\s*\[esito::\s*([^\]]*)\]")]
    private static partial Regex OutcomeField();

    [GeneratedRegex(@"```[\s\S]*?```|<!--[\s\S]*?-->")]
    private static partial Regex Examples();
}
