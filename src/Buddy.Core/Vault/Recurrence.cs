using System.Globalization;
using System.Text.RegularExpressions;

namespace Buddy.Core.Vault;

/// <summary>
/// Tasks that come back ([ripeti:: settimana]): once one is closed and no open copy of it is left, it is offered again
/// (a click writes the new task, with its next deadline). Nothing is created by itself.
/// </summary>
public static partial class Recurrence
{
    /// <summary>The day after <paramref name="from"/> by "giorno", "settimana", "2 settimane", "mese", "trimestre", "anno"; null when not understood.</summary>
    public static DateOnly? Next(string? every, DateOnly from)
    {
        if (every is null || Every().Match(every.Trim().ToLowerInvariant()) is not { Success: true } m)
        {
            return null;
        }

        var n = m.Groups["n"].Success ? int.Parse(m.Groups["n"].Value, CultureInfo.InvariantCulture) : 1;
        return m.Groups["unit"].Value switch
        {
            var u when u.StartsWith("giorn") => from.AddDays(n),
            var u when u.StartsWith("settiman") => from.AddDays(7 * n),
            var u when u.StartsWith("mes") => from.AddMonths(n),
            var u when u.StartsWith("trimestr") => from.AddMonths(3 * n),
            var u when u.StartsWith("ann") => from.AddYears(n),
            _ => null,
        };
    }

    /// <summary>Closed tasks with [ripeti::] and no open task of the same title: the ones to offer again (newest close first).</summary>
    public static IReadOnlyList<BoardItem> Due(ProjectBoard board)
    {
        var open = board.Columns.Where(c => c.Key is not ("fatti" or "rifiutati"))
            .SelectMany(c => c.Items).Select(i => Plain(i.Title)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return board.Columns.Where(c => c.Key == "fatti").SelectMany(c => c.Items)
            .Where(i => i.Repeat is not null && !open.Contains(Plain(i.Title)))
            .GroupBy(i => Plain(i.Title), StringComparer.OrdinalIgnoreCase)
            .Select(g => g.OrderByDescending(i => i.Date).First())
            .ToList();
    }

    /// <summary>The new task: same title, priority, estimate, tags and details, a new ID and the next deadline.</summary>
    public static string NewTask(BoardItem done, string id, DateOnly today)
    {
        var first = $"- [ ] {id} · {today:yyyy-MM-dd} · {done.Title}";
        foreach (var key in new[] { "priorita", "stima", "tag", "tipo", "obiettivo", "ripeti" })
        {
            if (done.Field(key) is { } value)
            {
                first = ItemFields.Set(first, key, value);
            }
        }

        if (Next(done.Repeat, done.Date ?? today) is { } next)
        {
            first = ItemFields.Set(first, "scadenza", (next < today ? Next(done.Repeat, today)!.Value : next).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        }

        var lines = done.Raw.Replace("\r\n", "\n").Split('\n').Skip(1)
            .Where(l => !l.TrimStart().StartsWith("- PR", StringComparison.OrdinalIgnoreCase) && !l.Contains("costo:", StringComparison.OrdinalIgnoreCase))
            .Select(l => l.Replace("✓ ", ""));
        return string.Join('\n', lines.Prepend(first)).TrimEnd();
    }

    private static string Plain(string title) => title.Replace("`", "").Trim();

    [GeneratedRegex(@"^(?:ogni\s+)?(?:(?<n>\d+)\s*)?(?<unit>giorn\w*|settiman\w*|mes\w*|trimestr\w*|ann\w*)$")]
    private static partial Regex Every();
}
