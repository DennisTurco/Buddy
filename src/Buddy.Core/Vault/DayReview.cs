namespace Buddy.Core.Vault;

/// <summary>
/// "🌙 Chiudi la giornata": what was done today (tasks moved or closed, time from the timer) and what is left of the
/// three planned in the morning, which can move to tomorrow's plan.
/// </summary>
public static class DayReview
{
    public sealed record Result(string Text, IReadOnlyList<string> Left);

    /// <param name="planned">This morning's plan (<see cref="DayPlan"/>).</param>
    /// <param name="moved">Tasks that reached a column today (<see cref="CardActivity.MovedOn"/>).</param>
    /// <param name="sessions">Today's timer sessions.</param>
    public static Result Build(ProjectBoard board, DateOnly today, IReadOnlyList<string> planned,
        IReadOnlyList<(string Id, string Column)> moved, IReadOnlyList<WorkTimer.Session> sessions)
    {
        var columns = board.Columns.SelectMany(c => c.Items.Where(i => i.Id is not null).Select(i => (Id: i.Id!, c.Key, c.Title, Item: i)))
            .GroupBy(x => x.Id, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        string Name(string id) => columns.TryGetValue(id, out var x) ? $"{id} · {x.Item.Title.Replace("`", "")}" : id;

        var text = new List<string>();
        var closed = board.Columns.Where(c => c.Key == "fatti").SelectMany(c => c.Items).Where(i => i.Date == today && i.Id is not null).ToList();
        if (closed.Count > 0)
        {
            text.Add("Chiusi oggi: " + string.Join("; ", closed.Select(i => Name(i.Id!))) + ".");
        }

        var moves = moved.Where(m => m.Column is not "fatti").ToList();
        if (moves.Count > 0)
        {
            text.Add("Spostati: " + string.Join("; ", moves.Select(m => $"{m.Id} → {(board.Columns.FirstOrDefault(c => c.Key == m.Column)?.Title ?? (m.Column == "corso" ? "In corso" : m.Column))}")) + ".");
        }

        if (sessions.Count > 0)
        {
            var minutes = sessions.Sum(s => s.Minutes);
            text.Add($"Tempo misurato: {WorkTimer.Format(TimeSpan.FromMinutes(minutes))} su " + string.Join(", ",
                sessions.GroupBy(s => s.Id).Select(g => $"{g.Key} {WorkTimer.Format(TimeSpan.FromMinutes(g.Sum(s => s.Minutes)))}")) + ".");
        }

        // Planned and not done (or sent to review): left for tomorrow.
        var left = planned.Where(id => columns.TryGetValue(id, out var x) && x.Key is not ("fatti" or "rifiutati" or "controllare")).ToList();
        if (planned.Count > 0)
        {
            text.Add(left.Count == 0
                ? "Dei task pianificati stamattina non ne resta nessuno: giornata chiusa."
                : $"Dei {planned.Count} pianificati restano: " + string.Join("; ", left.Select(Name)) + ".");
        }

        if (text.Count == 0)
        {
            text.Add("Oggi la Bacheca non è cambiata e il timer non ha misurato niente.");
        }

        return new Result(string.Join("\n\n", text), left);
    }
}
