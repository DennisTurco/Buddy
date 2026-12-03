using System.Text.RegularExpressions;

namespace Buddy.Core.Context;

/// <summary>
/// A check after a local answer: the task ids, dates and file names it cites must come from the notes it was given
/// (or from the question). A small model told "do not invent" still does, now and then; what it cites from nowhere is
/// listed under the answer so the user knows what to verify. Deterministic, no model.
/// </summary>
public static partial class Grounding
{
    /// <summary>The ids, dates and file names in <paramref name="answer"/> found neither in the context nor in the question.</summary>
    public static IReadOnlyList<string> Unsupported(string answer, string context, string question, string? taskIdPattern)
    {
        var known = context + "\n" + question;
        var cited = new List<string>();
        cited.AddRange(Matches(answer, taskIdPattern));
        cited.AddRange(IsoDate().Matches(answer).Select(m => m.Value));
        cited.AddRange(ItalianDate().Matches(answer).Select(m => m.Value));
        cited.AddRange(FileName().Matches(answer).Select(m => m.Value).Where(f => !f.StartsWith("http", StringComparison.OrdinalIgnoreCase)));

        return cited
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(c => !known.Contains(c, StringComparison.OrdinalIgnoreCase) && !KnownDate(c, known))
            .Take(5)
            .ToList();
    }

    /// <summary>The line written under the answer, or null when everything cited is in the notes.</summary>
    public static string? Warning(IReadOnlyList<string> unsupported) =>
        unsupported.Count == 0
            ? null
            : $"⚠️ _Non trovo nelle note: {string.Join(", ", unsupported.Select(u => $"`{u}`"))}. Controlla prima di fidarti._";

    private static IEnumerable<string> Matches(string text, string? pattern)
    {
        if (string.IsNullOrWhiteSpace(pattern))
        {
            return [];
        }

        try
        {
            return Regex.Matches(text, pattern, RegexOptions.None, TimeSpan.FromMilliseconds(200)).Select(m => m.Value);
        }
        catch (Exception ex) when (ex is ArgumentException or RegexMatchTimeoutException)
        {
            return [];
        }
    }

    /// <summary>A date written differently in the notes (2026-12-03 there, 3/12/2026 in the answer) is still known.</summary>
    private static bool KnownDate(string cited, string known)
    {
        if (ItalianDate().Match(cited) is not { Success: true } m)
        {
            return false;
        }

        var parts = m.Value.Split('/', '.', '-');
        if (parts.Length != 3 || !int.TryParse(parts[0], out var day) || !int.TryParse(parts[1], out var month) || !int.TryParse(parts[2], out var year))
        {
            return false;
        }

        year = year < 100 ? 2000 + year : year;
        return known.Contains($"{year:D4}-{month:D2}-{day:D2}", StringComparison.Ordinal);
    }

    [GeneratedRegex(@"\b\d{4}-\d{2}-\d{2}\b")]
    private static partial Regex IsoDate();

    [GeneratedRegex(@"\b\d{1,2}[/.]\d{1,2}[/.]\d{2,4}\b")]
    private static partial Regex ItalianDate();

    /// <summary>A file name with a code or document extension (Program.cs, appsettings.json, Decisioni.md).</summary>
    [GeneratedRegex(@"\b[\w\-]+(?:[/\\][\w\-.]+)*\.(?:cs|axaml|xaml|json|md|ts|tsx|js|py|sql|yml|yaml|xml|csproj|sln|config|java|kt|go|rs|cpp|h)\b",
        RegexOptions.IgnoreCase)]
    private static partial Regex FileName();
}
