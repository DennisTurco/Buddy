using System.Globalization;
using System.Text.RegularExpressions;

namespace Buddy.Core.Vault;

/// <summary>
/// One line of the Decisioni note: "- 2026-11-06 · cosa — Perché: motivo · NUSR-2367", optionally with
/// "[rivedere:: 2027-03-01]": a choice made "for now", to look at again that day.
/// </summary>
public sealed record Decision(DateOnly? Date, string What, string? Why, string? TaskId, string Raw, DateOnly? Review = null)
{
    /// <summary>Its review date has come.</summary>
    public bool IsDue(DateOnly today) => Review is { } review && review <= today;
}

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
            decisions.Add(new Decision(date, text, why, id, match.Value.Trim(), review));
        }

        return decisions.OrderByDescending(d => d.Date ?? DateOnly.MinValue).ToList();
    }

    /// <summary>The text of a new Decisioni note, with its empty list.</summary>
    public const string Template = "# Decisioni\n\nScelte fatte e perché.\n\n## " + Section + "\n\n";

    /// <summary>The line to add to the note, in its format.</summary>
    public static string Format(DateOnly date, string what, string why, string? taskId, DateOnly? review = null) =>
        $"- {date:yyyy-MM-dd} · {what.ReplaceLineEndings(" ").Trim()} — Perché: {(why.Trim().Length == 0 ? "—" : why.ReplaceLineEndings(" ").Trim())}"
        + (taskId is null ? "" : $" · {taskId}")
        + (review is { } day ? $" [{ReviewKey}:: {day:yyyy-MM-dd}]" : "");

    /// <summary>The field of a decision to look at again on a day.</summary>
    public const string ReviewKey = "rivedere";

    internal static string StripExamples(string content) => Examples().Replace(content, "");

    [GeneratedRegex(@"^- (?<date>\d{4}-\d{2}-\d{2})\s*·\s*(?<text>[^\n]+)$", RegexOptions.Multiline)]
    private static partial Regex Line();

    [GeneratedRegex(@"\s*\[rivedere::\s*(\d{4}-\d{2}-\d{2})\s*\]")]
    private static partial Regex ReviewField();

    [GeneratedRegex(@"```[\s\S]*?```|<!--[\s\S]*?-->")]
    private static partial Regex Examples();
}
