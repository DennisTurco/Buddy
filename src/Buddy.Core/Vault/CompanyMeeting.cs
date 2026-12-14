using System.Globalization;
using System.Text;

namespace Buddy.Core.Vault;

/// <summary>
/// The request behind «Prepara la riunione»: the company's state in one place (goals and their pace, open commitments,
/// the projects' work, what closed this week, its calls and decisions), for Claude to turn into a meeting's agenda.
/// </summary>
public static class CompanyMeeting
{
    private static readonly CultureInfo Italian = CultureInfo.GetCultureInfo("it-IT");

    /// <param name="boards">Each company project's board by name, the active one included.</param>
    public static string Prompt(BuddySettings settings, IReadOnlyList<GoalProgress> goals, IReadOnlyList<SaidEntry> said,
        IReadOnlyList<(string Project, ProjectBoard Board)> boards, IReadOnlyList<CallTranscript> calls, IReadOnlyList<Decision> decisions, DateOnly today)
    {
        static string Or(IEnumerable<string> lines, string empty) => string.Join('\n', lines) is { Length: > 0 } text ? text : empty;

        var goalLines = goals.Select(g => $"- {g.Goal.Name}" + (g.Goal.Who.Length > 0 ? $" (lo segue {g.Goal.Who})" : "")
                                          + $": {(g.Percent is { } p ? $"{p}% dei task chiusi, {g.Open.Count} aperti" : "nessun task")}"
                                          + (GoalDeadlines.Label(g, today) is { } when ? $" · {when}" : "")
                                          + (g.Waiting.Any() ? $" · {g.Waiting.Count()} in attesa" : ""));
        var open = said.Where(e => e.IsOpenCommitment).OrderBy(e => e.Due ?? DateOnly.MaxValue).Take(20)
            .Select(e => $"- {(e.IsLate(today) ? "SCADUTO · " : e.Due is { } due ? $"entro {due:yyyy-MM-dd} · " : "")}{e.Who}: {e.Text.Trim()}"
                         + (Said.SourceLabel(e) is { Length: > 0 } where ? $" ({where})" : ""));
        var projects = boards.Select(b =>
        {
            IReadOnlyList<BoardItem> Items(string key) => b.Board.Columns.FirstOrDefault(c => c.Key == key)?.Items ?? [];
            var waiting = Items("attesa").Take(3).Select(i => $"{i.Id} {i.Title}".Trim());
            return $"- {b.Project}: {Items("corso").Count} in corso, {Items("todo").Count} da fare, {Items("attesa").Count} in attesa, {Items("controllare").Count} da controllare"
                   + (Items("attesa").Count > 0 ? $" — in attesa: {string.Join("; ", waiting)}" : "");
        });
        var done = boards.SelectMany(b => (b.Board.Columns.FirstOrDefault(c => c.Key == "fatti")?.Items ?? [])
                .Where(i => i.Date is { } d && d >= today.AddDays(-7)).Select(i => $"- {b.Project}: {i.Id} {i.Title}".TrimEnd()))
            .Take(15);
        var recentCalls = calls.Where(c => c.Date >= today.AddDays(-21)).Take(6)
            .Select(c => $"- {c.Date:yyyy-MM-dd} «{c.Title}»: {c.OpenActions} azioni ancora aperte · nota: {c.RelativePath}");
        var recentDecisions = decisions.Where(d => d.Date is { } date && date >= today.AddDays(-30)).Take(8)
            .Select(d => $"- {d.Date:yyyy-MM-dd} · {d.What}");

        return Prompts.PromptLibrary.Render("Company/meeting",
            ("company", ProjectGroups.CompanyName(settings.SharedNotesPath) ?? "l'azienda"),
            ("today", today.ToString("dddd d MMMM yyyy", Italian)),
            ("shared_folder", settings.SharedNotesPath),
            ("goals", Or(goalLines, "_Nessun obiettivo nelle note comuni._")),
            ("commitments", Or(open, "_Nessun impegno aperto._")),
            ("projects", Or(projects, "_—_")),
            ("done", Or(done, "_Niente chiuso questa settimana._")),
            ("calls", Or(recentCalls, "_Nessuna call dell'azienda nelle ultime tre settimane._")),
            ("decisions", Or(recentDecisions, "_Nessuna decisione comune nell'ultimo mese._")));
    }
}
