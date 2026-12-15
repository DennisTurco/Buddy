using System.Globalization;

namespace Buddy.Core.Vault;

/// <summary>
/// "📄 Report di stato": what who you answer to needs to know, not the task list — the colour and its trend, what was
/// done, the main risks with what is done about them, the decisions you need from them, where help is needed and the
/// next steps. Written where the user chooses (Word or markdown), never in the vault.
/// </summary>
public static class StatusReport
{
    private static readonly CultureInfo Italian = CultureInfo.GetCultureInfo("it-IT");

    public static IReadOnlyList<BoardReport.Section> Build(ProjectBoard board, DateOnly today, IReadOnlyList<HealthSignal> health,
        IReadOnlyList<(string Week, ProjectHealthLevel Level)> trend, IReadOnlyList<Risk> risks, IReadOnlyList<PendingDecision> pending,
        IReadOnlyList<SaidEntry> commitments, string? me)
    {
        IEnumerable<BoardItem> Items(params string[] keys) => board.Columns.Where(c => keys.Contains(c.Key)).SelectMany(c => c.Items);
        string Line(BoardItem i, string? more = null) => $"{(i.Id is { } id ? id + " · " : "")}{i.Title.Replace("`", "")}{(more is null ? "" : " — " + more)}";
        string Day(DateOnly day) => day.ToString("d MMMM", Italian);
        int Priority(BoardItem i) => i.Field("priorita") is { } p && p.Any(char.IsDigit) ? p.First(char.IsDigit) - '0' : 9;

        var level = ProjectHealth.Level(health);
        var summary = new List<string> { $"Stato: {ProjectHealth.Word(level).ToUpperInvariant()}" + (trend.Count > 1 ? $" (ultime settimane: {string.Join(" → ", trend.Select(t => ProjectHealth.Word(t.Level)))})" : "") };
        summary.AddRange(health.Where(s => s.Severe).Take(4).Select(s => $"{s.Title}{(s.Meta.Length > 0 ? " — " + s.Meta : "")}"));

        var sections = new List<BoardReport.Section>
        {
            new("Sintesi", summary),
            new("Fatto nelle ultime 2 settimane", Items("fatti").Where(i => i.Date is { } d && today.DayNumber - d.DayNumber <= 14)
                .OrderByDescending(i => i.Date).Select(i => Line(i)).ToList()),
            new("In corso", Items("corso").Concat(Items("todo").Where(i => i.InProgress)).Select(i => Line(i)).Distinct().ToList()),
            new("Rischi principali", Risks.Ranked(risks).Take(3).Select(r => $"{r.Title} — {Risks.Weight(r)}"
                + (r.State == Risks.Happened ? " · è successo" : "") + $" · {(r.Mitigation is null ? "mitigazione da decidere" : "si fa: " + r.Mitigation)}"
                + (r.Owner is null ? "" : $" · segue {r.Owner}")).ToList()),
            new("Decisioni che servono", pending.Where(p => p.Who is null || !Said.IsMe(p.Who, me))
                .Select(p => p.Question + (p.Who is null ? "" : $" — decide {p.Who}") + (p.By is { } by ? $" · entro il {Day(by)}" : "")
                             + (p.IfNot is null ? "" : $" · se no: {p.IfNot}")).ToList()),
            new("Dove serve aiuto", Items("attesa").Concat(Items("todo").Where(i => i.Waiting)).Select(i => Line(i, "in attesa" + (i.Field(People.CardField) is { } who ? " di " + who : "")))
                .Concat(commitments.Where(c => c.IsLate(today) && !Said.IsMe(c.Who, me)).Select(c => $"{c.Who}: {c.Text} — scaduto il {Day(c.Due!.Value)}"))
                .ToList()),
            new("Prossimi passi", Items("todo").Where(i => !i.InProgress && !i.Waiting).OrderBy(Priority).ThenBy(i => i.Deadline ?? DateOnly.MaxValue)
                .Take(5).Select(i => Line(i, i.Deadline is { } d ? "entro il " + Day(d) : null)).ToList()),
        };
        return sections.Where(s => s.Lines.Count > 0).ToList();
    }
}
