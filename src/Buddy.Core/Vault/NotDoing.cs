using System.Globalization;
using System.Text.RegularExpressions;

namespace Buddy.Core.Vault;

/// <summary>
/// One line of the "Non facciamo" note: "- 2026-12-15 · App mobile nativa [perche:: il budget va sul web]
/// [chi:: Giulia] [riconsiderare:: 2027-06-01]": something decided not to do, so it is not proposed again (Claude reads
/// the list), with who said no and, if any, when it is worth looking at again.
/// </summary>
public sealed record NotDoingItem(DateOnly? Date, string What, string? Why, string? Who, DateOnly? Reconsider, string Raw)
{
    /// <summary>Its day to look at it again has come.</summary>
    public bool IsDue(DateOnly today) => Reconsider is { } day && day <= today;
}

public static partial class NotDoing
{
    public const string Note = "Non facciamo";
    public const string Section = "Voci";

    /// <summary>The text of a new note, with its empty list.</summary>
    public const string Template = "# Non facciamo\n\nCose che abbiamo deciso di non fare, e perché: non vanno riproposte senza un fatto nuovo.\n\n## " + Section + "\n\n";

    public static IReadOnlyList<NotDoingItem> Parse(string content)
    {
        var list = new List<NotDoingItem>();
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
            list.Add(new NotDoingItem(Day(match.Groups["date"].Value), text, Get("perche") ?? Get("perché"), Get("chi"), Day(Get("riconsiderare")), match.Value.Trim()));
        }

        // The ones to look at again first, then the newest.
        return list.OrderByDescending(i => i.Reconsider is not null).ThenBy(i => i.Reconsider ?? DateOnly.MaxValue)
            .ThenByDescending(i => i.Date ?? DateOnly.MinValue).ToList();
    }

    public static string Format(DateOnly date, string what, string? why, string? who, DateOnly? reconsider)
    {
        static string Clean(string text) => text.ReplaceLineEndings(" ").Replace('[', '(').Replace(']', ')').Trim();
        string Optional(string key, string? value) => string.IsNullOrWhiteSpace(value) ? "" : $" [{key}:: {Clean(value)}]";
        return $"- {date:yyyy-MM-dd} · {Clean(what)}" + Optional("perche", why) + Optional("chi", who)
               + (reconsider is { } day ? $" [riconsiderare:: {day:yyyy-MM-dd}]" : "");
    }

    [GeneratedRegex(@"^- (?<date>\d{4}-\d{2}-\d{2})\s*·\s*(?<text>[^\n]+)$", RegexOptions.Multiline)]
    private static partial Regex Line();
}
