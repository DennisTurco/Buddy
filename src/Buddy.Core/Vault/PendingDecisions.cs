using System.Globalization;
using System.Text.RegularExpressions;

namespace Buddy.Core.Vault;

/// <summary>
/// One line of the "Da decidere" note: "- 2026-12-15 · Rifacciamo il login o lo correggiamo? [chi:: Mario]
/// [entro:: 2026-12-20] [se-no:: il rilascio slitta] [opzioni:: rifare / correggere] [collega:: T-004]": a choice that
/// waits for someone, by when, and what it costs if nobody makes it. Once made it becomes a line of Decisioni.
/// </summary>
public sealed record PendingDecision(DateOnly? Date, string Question, string? Who, DateOnly? By, string? IfNot, string? Options, string? Link, string Raw)
{
    /// <summary>Its "decide by" day has passed.</summary>
    public bool IsLate(DateOnly today) => By is { } by && by < today;

    /// <summary>Due today or within <paramref name="days"/> days (late included).</summary>
    public bool IsDueWithin(DateOnly today, int days) => By is { } by && by.DayNumber - today.DayNumber <= days;
}

public static partial class PendingDecisions
{
    public const string Note = "Da decidere";
    public const string Section = "Voci";

    /// <summary>The text of a new note, with its empty list.</summary>
    public const string Template = "# Da decidere\n\nScelte aperte: chi deve decidere, entro quando, cosa costa non decidere.\n\n## " + Section + "\n\n";

    public static IReadOnlyList<PendingDecision> Parse(string content)
    {
        var list = new List<PendingDecision>();
        foreach (Match match in Line().Matches(Decisions.StripExamples(content)))
        {
            var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var text = Risks.Field().Replace(match.Groups["text"].Value, m =>
            {
                fields[m.Groups["key"].Value] = m.Groups["value"].Value.Trim();
                return "";
            }).Trim();
            string? Get(string key) => fields.TryGetValue(key, out var value) && value.Length > 0 ? value : null;
            DateOnly? Day(string? value) => DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;
            list.Add(new PendingDecision(Day(match.Groups["date"].Value), text, Get("chi"), Day(Get("entro")), Get("se-no"), Get("opzioni"), Get("collega"), match.Value.Trim()));
        }

        // The ones to decide soonest first; without a day, the oldest.
        return list.OrderBy(p => p.By ?? DateOnly.MaxValue).ThenBy(p => p.Date ?? DateOnly.MaxValue).ToList();
    }

    public static string Format(DateOnly date, string question, string? who, DateOnly? by, string? ifNot, string? options, string? link)
    {
        static string Clean(string text) => text.ReplaceLineEndings(" ").Replace('[', '(').Replace(']', ')').Trim();
        string Optional(string key, string? value) => string.IsNullOrWhiteSpace(value) ? "" : $" [{key}:: {Clean(value)}]";
        return $"- {date:yyyy-MM-dd} · {Clean(question)}" + Optional("chi", who) + (by is { } day ? $" [entro:: {day:yyyy-MM-dd}]" : "")
               + Optional("se-no", ifNot) + Optional("opzioni", options) + Optional("collega", link);
    }

    [GeneratedRegex(@"^- (?<date>\d{4}-\d{2}-\d{2})\s*·\s*(?<text>[^\n]+)$", RegexOptions.Multiline)]
    private static partial Regex Line();
}
