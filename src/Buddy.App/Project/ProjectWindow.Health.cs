using Avalonia.Interactivity;
using Avalonia.Media;
using Buddy.Core.Vault;

namespace Buddy.App.Project;

/// <summary>
/// The project's health on the Panoramica: a coloured line (green, yellow, red) with what weighs on it and how it went
/// in the last weeks, and the groups of "Da guardare oggi" a manager needs (risks, choices to make, colleagues'
/// commitments to check, workload). A line that is a risk in the making can be registered as one with a click.
/// </summary>
public partial class ProjectWindow
{
    private IReadOnlyList<HealthSignal> _health = [];

    private static readonly IBrush HealthGreen = new SolidColorBrush(Color.Parse("#7BC47F"));
    private static readonly IBrush HealthYellow = new SolidColorBrush(Color.Parse("#E0B05C"));
    private static readonly IBrush HealthRed = new SolidColorBrush(Color.Parse("#E8857A"));

    private static IBrush HealthBrush(ProjectHealthLevel level) => level switch
    {
        ProjectHealthLevel.Red => HealthRed,
        ProjectHealthLevel.Yellow => HealthYellow,
        _ => HealthGreen,
    };

    /// <summary>The signals of today, from the notes and from what the board already counted.</summary>
    private IReadOnlyList<HealthSignal> HealthSignals(DateOnly today, IReadOnlyList<CardView> open, int inProgress)
    {
        IReadOnlyList<SaidEntry> commitments;
        try
        {
            commitments = _vault.IsAvailable ? Said.All(_vault, _settings.ProjectPath) : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            commitments = [];
        }

        var goals = GoalsAtRisk(today);
        var late = goals.Count(g => GoalDeadlines.Pace(g, today) == GoalPace.Late);
        var capacity = _board is { } board ? ProjectHealth.Capacity(board, today, _settings.WeeklyHours) : null;
        return ProjectHealth.Signals(new HealthInputs(LoadRisks(), LoadPending(), commitments, Me, open.Count(c => c.StaleText is not null),
            inProgress, late, goals.Count - late, capacity, _settings.LimitInProgress), today);
    }

    /// <summary>The coloured line above the day's summary, with the last weeks' trend in words.</summary>
    private void RenderHealthLine(DateOnly today)
    {
        var level = ProjectHealth.Level(_health);
        var trend = HealthHistory.Record(_settings.ProjectPath, level, today);
        HealthDot.Fill = HealthBrush(level);
        HealthLine.Text = ProjectHealth.Summary(_health);
        HealthTrend.Text = trend.Count > 1 ? "Ultime settimane: " + string.Join(" → ", trend.Select(t => ProjectHealth.Word(t.Level))) : "";
        HealthTrend.IsVisible = HealthTrend.Text.Length > 0;

        // The week's priorities from the Friday ritual (or next week's, once chosen).
        var weeks = NoteTitled(WeeklyReview.Note) is { } note ? WeeklyReview.Parse(note.Content) : [];
        var current = weeks.FirstOrDefault(w => w.Week == HealthHistory.WeekOf(today));
        var next = weeks.FirstOrDefault(w => w.Week == WeeklyReview.TargetWeek(today) && w.Week != HealthHistory.WeekOf(today));
        var shown = current ?? next;
        HealthPriorities.Text = shown is null ? ""
            : $"🎯 Priorità {(shown == current ? "della settimana" : "della prossima settimana")}: " + string.Join(" · ", shown.Items.Select((p, i) => $"{i + 1}. {p}"));
        HealthPriorities.IsVisible = shown is not null;
    }

    private void OnHealthPageClick(object? sender, RoutedEventArgs e) => ShowView("health");

    private void OnWeeklyReviewClick(object? sender, RoutedEventArgs e) => ChatCommandRequested?.Invoke("/punto");

    /// <summary>The management groups of "Da guardare oggi", in the order they matter.</summary>
    private IEnumerable<AttentionGroup> HealthGroups()
    {
        foreach (var group in new[] { ProjectHealth.RisksGroup, ProjectHealth.DecisionsGroup, ProjectHealth.DelegationGroup, ProjectHealth.LoadGroup })
        {
            var rows = _health.Where(s => s.Group == group).Select(s => new AttentionRow(null, s.Title, s.Meta, s.Target, s.Severe ? HealthRed : HealthYellow, s.Severe)
            {
                Quick = s.RiskTitle is null ? null : "⚠ Rischio",
                QuickKey = s.RiskTitle is null ? "" : "risk:" + s.RiskTitle,
                QuickTip = "Registralo tra i rischi, per decidere chi lo segue e cosa fare",
            }).ToList();
            if (rows.Count > 0)
            {
                yield return new AttentionGroup(group, rows.Any(r => r.IsLate) ? HealthRed : HealthYellow, rows.Take(AttentionGroup.Shown).ToList(), rows.Count,
                    rows[0].Target);
            }
        }
    }

    /// <summary>"⚠ Rischio" on a line: the risk form, already filled in with its title.</summary>
    private async Task RegisterRiskFromSignalAsync(string title)
    {
        var line = Risks.Format(DateOnly.FromDateTime(DateTime.Today), title, 2, 2, null, null, null);
        if (Risks.Parse(line).FirstOrDefault() is { } draft)
        {
            await NewRiskAsync(draft with { Raw = "" }, isNew: true);
        }
    }

    /// <summary>"📄 Report di stato": the report for who you answer to, saved in Word or markdown.</summary>
    private async void OnStatusReportClick(object? sender, RoutedEventArgs e) => await ExportStatusReportAsync();
}
