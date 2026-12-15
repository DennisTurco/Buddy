using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Buddy.Core.Vault;

/// <summary>The three priorities of a week ("2026-W52"), as written in the Priorità note.</summary>
public sealed record WeekPriorities(string Week, IReadOnlyList<string> Items, string Raw);

/// <summary>
/// The Friday ritual of a manager, in one message: the project's colour, last week's priorities, the risks to look
/// at, the choices due, colleagues' commitments to check, decisions to review, the workload; it ends asking for next
/// week's three priorities, kept in the "Priorità" note (one line per week) and shown on the Panoramica.
/// </summary>
public static partial class WeeklyReview
{
    public const string Note = "Priorità";
    public const string Section = "Settimane";

    public const string Template = "# Priorità\n\nLe tre priorità di ogni settimana, scelte nel punto del venerdì.\n\n## " + Section + "\n\n";

    private static readonly CultureInfo Italian = CultureInfo.GetCultureInfo("it-IT");

    /// <summary>The week the priorities are for: this week until Wednesday, the next one from Thursday.</summary>
    public static string TargetWeek(DateOnly today) =>
        HealthHistory.WeekOf(today.DayOfWeek is DayOfWeek.Thursday or DayOfWeek.Friday or DayOfWeek.Saturday or DayOfWeek.Sunday
            ? today.AddDays(7 - ((int)today.DayOfWeek + 6) % 7) : today);

    public static IReadOnlyList<WeekPriorities> Parse(string content) =>
        Line().Matches(content).Select(m => new WeekPriorities(m.Groups["week"].Value,
                m.Groups["items"].Value.Split('|').Select(i => i.Trim()).Where(i => i.Length > 0).ToList(), m.Value.Trim()))
            .OrderByDescending(p => p.Week, StringComparer.Ordinal).ToList();

    public static string Format(string week, IEnumerable<string> items) =>
        $"- {week} · " + string.Join(" | ", items.Select(i => i.ReplaceLineEndings(" ").Replace("|", "/").Trim()).Where(i => i.Length > 0));

    /// <summary>"1. a\n2) b\n- c" or "a; b; c": the priorities typed in a reply, at most three.</summary>
    public static IReadOnlyList<string> ParseReply(string reply)
    {
        var parts = reply.Contains('\n') ? reply.Split('\n') : reply.Split(';');
        return parts.Select(p => ListMark().Replace(p, "").Trim()).Where(p => p.Length > 1).Take(3).ToList();
    }

    /// <summary>The ritual's message, from what the project knows.</summary>
    public static string Build(DateOnly today, IReadOnlyList<HealthSignal> health, IReadOnlyList<(string Week, ProjectHealthLevel Level)> trend,
        WeekPriorities? last, IReadOnlyList<Risk> risks, IReadOnlyList<PendingDecision> pending, IReadOnlyList<Decision> decisions,
        IReadOnlyList<SaidEntry> commitments, string? me, CapacityCheck? capacity)
    {
        string Day(DateOnly day) => day.ToString("d MMM", Italian);
        var text = new StringBuilder();
        var level = ProjectHealth.Level(health);
        text.Append($"**📅 Punto della settimana** · stato **{ProjectHealth.Word(level)}**");
        if (trend.Count > 1)
        {
            text.Append($" (ultime settimane: {string.Join(" → ", trend.Select(t => ProjectHealth.Word(t.Level)))})");
        }

        text.Append("\n\n");
        if (last is not null)
        {
            text.Append($"**Le priorità di {(last.Week == HealthHistory.WeekOf(today) ? "questa settimana" : last.Week)}:** com'è andata?\n");
            text.Append(string.Join("\n", last.Items.Select((p, i) => $"{i + 1}. {p}"))).Append("\n\n");
        }

        void Section(string title, IEnumerable<string> lines)
        {
            var list = lines.Take(5).ToList();
            if (list.Count > 0)
            {
                text.Append($"**{title}**\n").Append(string.Join("\n", list.Select(l => "- " + l))).Append("\n\n");
            }
        }

        Section("⚠ Rischi da guardare", Risks.Ranked(risks)
            .Where(r => r.State == Risks.Happened || r.IsDue(today) || r.Level == RiskLevel.High)
            .Select(r => $"{r.Title} — {(r.State == Risks.Happened ? "è successo" : r.IsDue(today) ? "da rivedere" : "alto")}"
                         + (r.Mitigation is null ? ", senza mitigazione" : "") + (r.Owner is null ? "" : $" · {r.Owner}")));
        Section("❓ Da decidere entro una settimana", pending.Where(p => p.IsDueWithin(today, 7))
            .Select(p => p.Question + (p.Who is null ? "" : $" — decide {p.Who}") + $" · {(p.IsLate(today) ? "scaduta il" : "entro il")} {Day(p.By!.Value)}"));
        var others = commitments.Where(c => c.IsOpenCommitment && !Said.IsMe(c.Who, me) && c.Due is not null).ToList();
        Section("🤝 Deleghe da sentire", others.Where(c => c.Due!.Value.DayNumber - today.DayNumber <= 7).OrderBy(c => c.Due)
            .Select(c => $"{c.Who}: {c.Text} — {(c.IsLate(today) ? "scaduto il" : "entro il")} {Day(c.Due!.Value)}"));
        Section("⚖ Decisioni da rivedere", decisions.Where(d => d.AwaitsOutcome(today)).Select(d => d.What + (d.Expected is null ? "" : $" — ti aspettavi: {d.Expected}")));
        if (capacity is { Available: > 0 } c)
        {
            text.Append($"**⚖ Carico:** {c.Promised:0} ore promesse nelle prossime {c.Weeks} settimane su {c.Available:0} disponibili"
                        + (c.Ratio > 1 ? " — troppo: cosa togli o sposti?" : "") + (c.Unestimated > 0 ? $" ({c.Unestimated} task senza stima)" : "") + "\n\n");
        }

        text.Append($"Scrivi le **3 priorità {(TargetWeek(today) == HealthHistory.WeekOf(today) ? "di questa settimana" : "della prossima settimana")}**, "
                    + "una per riga: le salvo in Priorità.md (si può annullare) e le vedi nella Panoramica.");
        return text.ToString();
    }

    [GeneratedRegex(@"^- (?<week>\d{4}-W\d{2})\s*·\s*(?<items>[^\n]+)$", RegexOptions.Multiline)]
    private static partial Regex Line();

    [GeneratedRegex(@"^\s*(?:[-*•]|\d+[.)])\s*")]
    private static partial Regex ListMark();
}
