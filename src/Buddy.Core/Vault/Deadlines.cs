namespace Buddy.Core.Vault;

/// <summary>What the mentor says once a day about deadlines ([scadenza::]) and tasks just unblocked ([dopo::]).</summary>
public static class Deadlines
{
    /// <summary>The message and the tasks it names; null when there is nothing to say.</summary>
    public static (string Text, IReadOnlyList<string> Ids)? Message(ProjectBoard board, DateOnly today)
    {
        var open = board.Columns.Where(c => c.Key is not ("fatti" or "rifiutati")).SelectMany(c => c.Items).ToList();
        var openIds = open.Select(i => i.Id).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        var closedOn = board.Columns.Where(c => c.Key == "fatti").SelectMany(c => c.Items).Where(i => i.Id is not null)
            .GroupBy(i => i.Id!, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().Date, StringComparer.OrdinalIgnoreCase);

        var due = open.Where(i => i.Id is not null && i.Deadline is { } d && d <= today.AddDays(1)).OrderBy(i => i.Deadline).ToList();
        var free = open.Where(i => i.Id is not null && i.After.Count > 0 && !i.After.Any(openIds.Contains)
                                   && i.After.Any(a => closedOn.TryGetValue(a, out var d) && d >= today.AddDays(-1))).ToList();
        if (due.Count == 0 && free.Count == 0)
        {
            return null;
        }

        var lines = new List<string>();
        foreach (var item in due)
        {
            var when = item.Deadline < today ? $"era per il {item.Deadline:dd/MM}" : item.Deadline == today ? "scade oggi" : "scade domani";
            lines.Add($"- 📅 **{item.Id}** · {item.Title.Replace("`", "")} — {when}");
        }

        foreach (var item in free)
        {
            lines.Add($"- 🔓 **{item.Id}** · {item.Title.Replace("`", "")} — {string.Join(", ", item.After)} è chiuso: puoi iniziarlo");
        }

        return ("Da tenere d'occhio oggi:\n" + string.Join('\n', lines), due.Concat(free).Select(i => i.Id!).ToList());
    }
}
