using System.Globalization;

namespace Buddy.Core.Vault;

public enum ProjectHealthLevel
{
    Green,
    Yellow,
    Red,
}

/// <summary>
/// One thing that weighs on the project's health. <paramref name="Group"/> is the line's group on the Panoramica
/// (empty: counted for the level only, already shown elsewhere); <paramref name="Severe"/> makes the project red;
/// <paramref name="RiskTitle"/> is what to register as a risk from it, when that makes sense.
/// </summary>
public sealed record HealthSignal(string Group, bool Severe, string Title, string Meta, string Target, string? RiskTitle = null);

/// <summary>Hours promised in the next weeks (tasks in progress, due in the window, P1) against the hours there are.</summary>
public sealed record CapacityCheck(double Promised, double Available, int Unestimated, int Weeks)
{
    public double Ratio => Available <= 0 ? 0 : Promised / Available;
}

/// <summary>What the health is computed from: the project's notes and the counts the board already knows.</summary>
public sealed record HealthInputs(
    IReadOnlyList<Risk> Risks,
    IReadOnlyList<PendingDecision> Pending,
    IReadOnlyList<SaidEntry> Commitments,
    string? Me,
    int StalledTasks,
    int InProgress,
    int GoalsLate,
    int GoalsAtRisk,
    CapacityCheck? Capacity,
    int WipLimit = 2);

/// <summary>
/// The project's health in one word (green, yellow, red) and the signals behind it: risks that happened or are high
/// and unhandled, choices late, colleagues' commitments due (to check before they slip), people with too many
/// commitments, more hours promised than there are, tasks stalled, goals late. A management view: what needs a
/// decision or a word with someone, not what to code.
/// </summary>
public static class ProjectHealth
{
    public const string RisksGroup = "⚠ Rischi da guardare";
    public const string DecisionsGroup = "❓ Decisioni da prendere";
    public const string DelegationGroup = "🤝 Deleghe da verificare";
    public const string LoadGroup = "⚖ Carico di lavoro";

    /// <summary>Open commitments of one person (to the project) from which they are a bottleneck.</summary>
    public const int OverloadedCommitments = 4;

    /// <summary>Days before a colleague's commitment is due when it is worth checking on it.</summary>
    public const int FollowUpDays = 2;

    private static readonly CultureInfo Italian = CultureInfo.GetCultureInfo("it-IT");

    public static IReadOnlyList<HealthSignal> Signals(HealthInputs inputs, DateOnly today)
    {
        string Day(DateOnly day) => day.ToString("d MMM", Italian);
        var signals = new List<HealthSignal>();

        foreach (var risk in Risks.Ranked(inputs.Risks))
        {
            if (risk.State == Risks.Happened)
            {
                signals.Add(new(RisksGroup, true, risk.Title, "è successo: va gestito", "view:risks"));
            }
            else if (risk.Level == RiskLevel.High && risk.Mitigation is null)
            {
                signals.Add(new(RisksGroup, true, risk.Title, "alto, senza mitigazione", "view:risks"));
            }
            else if (risk.IsDue(today))
            {
                signals.Add(new(RisksGroup, false, risk.Title, "da rivedere dal " + Day(risk.Review!.Value), "view:risks"));
            }
        }

        foreach (var choice in inputs.Pending.Where(p => p.IsDueWithin(today, 3)))
        {
            var late = choice.IsLate(today);
            signals.Add(new(DecisionsGroup, late, choice.Question,
                (late ? "scaduta il " : choice.By == today ? "oggi" : "entro il ") + (choice.By == today && !late ? "" : Day(choice.By!.Value))
                + (choice.Who is null ? "" : " · decide " + choice.Who),
                "view:pending", late ? "Decisione non presa in tempo: " + choice.Question : null));
        }

        var others = inputs.Commitments.Where(c => c.IsOpenCommitment && !Said.IsMe(c.Who, inputs.Me)).ToList();
        foreach (var c in others.Where(c => c.Due is { } due && due >= today && due.DayNumber - today.DayNumber <= FollowUpDays).OrderBy(c => c.Due))
        {
            signals.Add(new(DelegationGroup, false, $"{c.Who}: {c.Text}", c.Due == today ? "scade oggi: senti come va" : "scade il " + Day(c.Due!.Value) + ": senti come va",
                "view:commitments"));
        }

        foreach (var person in others.GroupBy(c => c.Who, StringComparer.CurrentCultureIgnoreCase).Where(g => g.Count() >= OverloadedCommitments))
        {
            var late = person.Count(c => c.IsLate(today));
            signals.Add(new(DelegationGroup, false, $"{person.Key} ha {person.Count()} impegni aperti",
                late > 0 ? $"{late} scaduti: è un collo di bottiglia" : "rischio di collo di bottiglia", "view:commitments",
                $"Troppo lavoro che dipende da {person.Key}"));
        }

        if (inputs.Capacity is { Available: > 0 } capacity && capacity.Ratio > 1)
        {
            var severe = capacity.Ratio >= 1.3;
            signals.Add(new(LoadGroup, severe,
                $"Nelle prossime {capacity.Weeks} settimane: {Hours(capacity.Promised)} promesse su {Hours(capacity.Available)}",
                (severe ? "troppo: cosa togli o sposti?" : "al limite") + (capacity.Unestimated > 0 ? $" · {capacity.Unestimated} task senza stima" : ""),
                "view:board", "Più lavoro promesso del tempo che c'è"));
        }

        if (inputs.WipLimit > 0 && inputs.InProgress > inputs.WipLimit)
        {
            signals.Add(new(LoadGroup, false, $"{inputs.InProgress} task in corso insieme", "meglio chiuderne uno prima di aprirne altri", "view:board"));
        }

        if (inputs.StalledTasks > 0)
        {
            signals.Add(new("", inputs.StalledTasks >= 3, $"{inputs.StalledTasks} task fermi", "", "view:board"));
        }

        if (inputs.GoalsLate > 0)
        {
            signals.Add(new("", true, $"{inputs.GoalsLate} obiettivi in ritardo", "", "view:goals"));
        }
        else if (inputs.GoalsAtRisk > 0)
        {
            signals.Add(new("", false, $"{inputs.GoalsAtRisk} obiettivi a rischio", "", "view:goals"));
        }

        return signals;
    }

    /// <summary>Red with something severe, yellow with any signal, green otherwise.</summary>
    public static ProjectHealthLevel Level(IReadOnlyList<HealthSignal> signals) =>
        signals.Any(s => s.Severe) ? ProjectHealthLevel.Red : signals.Count > 0 ? ProjectHealthLevel.Yellow : ProjectHealthLevel.Green;

    public static string Word(ProjectHealthLevel level) => level switch
    {
        ProjectHealthLevel.Red => "rosso",
        ProjectHealthLevel.Yellow => "giallo",
        _ => "verde",
    };

    /// <summary>"Progetto in giallo: 2 rischi da guardare, 1 decisione da prendere" (green: all under control).</summary>
    public static string Summary(IReadOnlyList<HealthSignal> signals)
    {
        var level = Level(signals);
        if (level == ProjectHealthLevel.Green)
        {
            return "Progetto in verde: nessun rischio scoperto, nessuna decisione in ritardo, carico sostenibile.";
        }

        var parts = signals.GroupBy(s => s.Group.Length > 0 ? s.Group[(s.Group.IndexOf(' ') + 1)..].ToLowerInvariant() : s.Title)
            .Select(g => g.First().Group.Length > 0 ? $"{g.Count()} {g.Key}" : g.Key);
        return $"Progetto in {Word(level)}: " + string.Join(", ", parts) + ".";
    }

    /// <summary>
    /// The hours promised in the next <paramref name="weeks"/> weeks: tasks in progress, the ones due in the window and
    /// the P1s, from their estimate (what was already worked is not taken off: estimates are rough anyway).
    /// </summary>
    public static CapacityCheck Capacity(ProjectBoard board, DateOnly today, double weeklyHours, int weeks = 3)
    {
        var end = today.AddDays(7 * weeks);
        var promised = board.Columns.Where(c => c.Key is "corso" or "todo")
            .SelectMany(c => c.Items.Select(i => (Column: c.Key, Item: i)))
            .Where(x => !x.Item.Done && !x.Item.Rejected
                        && (x.Column == "corso" || x.Item.InProgress || x.Item.Deadline is { } d && d <= end
                            || string.Equals(x.Item.Field("priorita", "priority"), "P1", StringComparison.OrdinalIgnoreCase)))
            .Select(x => FlowStats.EstimateHours(x.Item.Field("stima", "estimate")))
            .ToList();
        return new CapacityCheck(promised.Sum(h => h ?? 0), weeklyHours * weeks, promised.Count(h => h is null), weeks);
    }

    private static string Hours(double hours) => $"{Math.Round(hours):0}h";
}
