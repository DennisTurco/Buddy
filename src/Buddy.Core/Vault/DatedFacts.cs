using System.Globalization;
using System.Text.RegularExpressions;

namespace Buddy.Core.Vault;

/// <summary>A fact the AI wrote with its source and date ("preferisce Teams _(call 2026-11-20)_"), where it is.</summary>
/// <param name="Line">The whole line as written in the note.</param>
/// <param name="Text">The fact without the stamp (and without the list dash).</param>
/// <param name="Section">The "## …" section it is under (the person, for Persone), empty when none.</param>
public sealed record DatedFact(string Note, string Section, string Line, string Text, string Source, DateOnly Date);

/// <summary>
/// Facts written by the AI carry where they come from and when, at the end of the line: " _(call 2026-11-20)_". So
/// an old fact can be told from a fresh one, and checked again after a while (<see cref="Stale"/>) instead of being
/// trusted forever.
/// </summary>
public static partial class DatedFacts
{
    /// <summary>The notes whose AI-written facts are checked for age.</summary>
    public static readonly string[] Notes = [People.Note, Decisions.Note, Glossary.Note, Memory.Note];

    /// <summary>"preferisce Teams" → "preferisce Teams _(call 2026-11-20)_" (an old stamp is replaced).</summary>
    public static string Stamp(string text, string source, DateOnly date)
    {
        var plain = Strip(text);
        var label = source.ReplaceLineEndings(" ").Replace("(", "").Replace(")", "").Replace("_", " ").Trim();
        return $"{plain} _({(label.Length > 0 ? label + " " : "")}{date:yyyy-MM-dd})_";
    }

    /// <summary>The text without its stamp.</summary>
    public static string Strip(string text) => StampPattern().Replace(text.TrimEnd(), "").TrimEnd();

    /// <summary>The stamp of a line: source and date; null when it has none.</summary>
    public static (string Source, DateOnly Date)? Of(string line)
    {
        var match = StampPattern().Match(line.TrimEnd());
        return match.Success && DateOnly.TryParseExact(match.Groups["date"].Value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            ? (match.Groups["source"].Value.Trim(), date)
            : null;
    }

    /// <summary>The line confirmed today: same text and source, today's date (a stamp "confermato" when it had none).</summary>
    public static string Refresh(string line, DateOnly today) =>
        Of(line) is { } stamp ? Stamp(line, stamp.Source, today) : Stamp(line, "confermato", today);

    /// <summary>Every stamped line of a note, with the section it is under.</summary>
    public static IReadOnlyList<DatedFact> InNote(string note, string content)
    {
        var facts = new List<DatedFact>();
        var section = "";
        foreach (var raw in content.ReplaceLineEndings("\n").Split('\n'))
        {
            if (raw.StartsWith("## ", StringComparison.Ordinal))
            {
                section = raw[3..].Trim();
                continue;
            }

            if (Of(raw) is { } stamp)
            {
                var text = Strip(raw).Trim();
                text = text.StartsWith("- ", StringComparison.Ordinal) || text.StartsWith("* ", StringComparison.Ordinal) ? text[2..].Trim() : text;
                facts.Add(new DatedFact(note, section, raw, text, stamp.Source, stamp.Date));
            }
        }

        return facts;
    }

    /// <summary>The stamped facts older than <paramref name="days"/> days, oldest first: to confirm again.</summary>
    public static IReadOnlyList<DatedFact> Stale(IEnumerable<VaultNote> notes, DateOnly today, int days) =>
        days <= 0 ? []
            : notes.Where(n => Notes.Contains(n.Title, StringComparer.OrdinalIgnoreCase))
                .SelectMany(n => InNote(n.Title, n.Content).Select(f => f with { Note = n.RelativePath }))
                .Where(f => today.DayNumber - f.Date.DayNumber > days)
                .OrderBy(f => f.Date)
                .ToList();

    [GeneratedRegex(@"\s*_\((?<source>[^()_\n]*?)\s?(?<date>\d{4}-\d{2}-\d{2})\)_\s*$")]
    private static partial Regex StampPattern();
}
