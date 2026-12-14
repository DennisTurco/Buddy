using Buddy.Core.Vault;

namespace Buddy.Core.Mentor;

/// <summary>
/// What the mentor recalls of the company's work at the start and end of the day: the user's own commitments that are
/// late or due by tomorrow (in any project of the company, the shared registry and the company's calls included), and
/// on Mondays the company's goals no project is working on. Short lines, so the check-in stays a greeting.
/// </summary>
public static class CompanyNudges
{
    /// <summary>The user's open commitments late or due by tomorrow, the oldest due first, with where they come from.</summary>
    public static IReadOnlyList<string> Commitments(IEnumerable<SaidEntry> said, string? me, DateOnly today, int max = 4) =>
        said.Where(e => e.IsOpenCommitment && Said.IsMe(e.Who, me) && e.Due is { } due && due <= today.AddDays(1))
            .OrderBy(e => e.Due)
            .Take(max)
            .Select(e => $"{(e.IsLate(today) ? "scaduto" : e.Due == today ? "oggi" : "domani")}: {e.Text.Trim()}"
                         + (e.Project is { } project ? $" ({project})" : ""))
            .ToList();

    /// <summary>The company's goals with no open task in any of its projects (on Mondays only: a weekly nudge, not a daily one).</summary>
    public static IReadOnlyList<string> GoalsWithoutWork(IEnumerable<GoalProgress> company, DateOnly today, int max = 3) =>
        today.DayOfWeek != DayOfWeek.Monday ? []
            : company.Where(p => p.Open.Count == 0).Take(max).Select(p => p.Goal.Name + (p.Goal.Who.Length > 0 ? $" (lo segue {p.Goal.Who})" : "")).ToList();

    /// <summary>The company's goals at risk or past their date (see <see cref="GoalDeadlines"/>), whatever the day.</summary>
    public static IReadOnlyList<string> GoalsAtRisk(IEnumerable<GoalProgress> company, DateOnly today, int max = 3) =>
        company.Where(p => GoalDeadlines.Pace(p, today) is GoalPace.AtRisk or GoalPace.Late).Take(max)
            .Select(p => $"{p.Goal.Name}: {GoalDeadlines.Label(p, today)}" + (p.Percent is { } percent ? $", {percent}% dei task chiusi" : ", nessun task")).ToList();

    /// <summary>The lines above as one block for the check-in, empty when there is nothing.</summary>
    public static string ForCheckIn(IReadOnlyList<string> commitments, IReadOnlyList<string> goals, IReadOnlyList<string>? atRisk = null) =>
        (atRisk is { Count: > 0 } ? "\nObiettivi dell'azienda a rischio per la data:\n" + string.Join('\n', atRisk.Select(g => "- " + g)) : "") +
        (commitments.Count == 0 ? "" : "\nImpegni suoi scaduti o in scadenza (anche di altri progetti dell'azienda):\n" + string.Join('\n', commitments.Select(c => "- " + c)))
        + (goals.Count == 0 ? "" : "\nObiettivi dell'azienda su cui nessun progetto ha task aperti:\n" + string.Join('\n', goals.Select(g => "- " + g)));
}
