using Avalonia.Controls;
using Avalonia.Media;
using Buddy.Core.Vault;

namespace Buddy.App.Project;

/// <summary>
/// 🚦 Stato: the project's health in pictures — the colour week by week, the hours promised against the time there is,
/// where the open risks sit, how past decisions turned out, colleagues' open commitments — then today's signals as
/// cards, with the Friday ritual, the status report and the management retro one click away.
/// </summary>
public partial class ProjectWindow
{
    private static readonly Color ChartGreen = Color.Parse("#7BC47F");
    private static readonly Color ChartYellow = Color.Parse("#E0B05C");
    private static readonly Color ChartRed = Color.Parse("#E8857A");
    private static readonly Color ChartGrey = Color.Parse("#A0A4B8");

    private static Color LevelColor(ProjectHealthLevel level) => level switch
    {
        ProjectHealthLevel.Red => ChartRed,
        ProjectHealthLevel.Yellow => ChartYellow,
        _ => ChartGreen,
    };

    private PageContent HealthPage(string filter)
    {
        var today = DateOnly.FromDateTime(DateTime.Today);
        var level = ProjectHealth.Level(_health);
        var cards = _health.Where(s => filter.Length == 0 || s.Title.Contains(filter, StringComparison.CurrentCultureIgnoreCase)).Select(s =>
            new PageCard(s.Title, s.Meta.Length > 0 ? s.Meta : null,
                [new Chip(s.Group.Length > 0 ? s.Group : "📋 Bacheca", s.Severe ? ChipKind.Hot : ChipKind.Warm)], null, s.Target,
                s.Severe ? "#E8857A" : "#E0B05C")).ToList();
        return new PageContent(
            $"Stato: {ProjectHealth.Word(level)} · {ProjectHealth.Summary(_health)}",
            null, cards,
            [
                new PageButton("📅 Punto della settimana", "health:ritual", "Stato, rischi, decisioni, deleghe e carico, poi le 3 priorità della prossima settimana"),
                new PageButton("📄 Report di stato", "health:report", "Il report per chi segue il progetto (Word o markdown)"),
                new PageButton("🔍 Retro di gestione", "health:retro", "Esiti delle decisioni, rischi e deleghe del trimestre: i tuoi schemi e un'abitudine da allenare"),
            ],
            "Nessun segnale: il progetto è in ordine.")
        {
            Charts = HealthCharts(today),
            ChartsFirst = true,
        };
    }

    private List<Control> HealthCharts(DateOnly today)
    {
        var charts = new List<Control>();

        // The colour of each week: higher and redder is worse.
        var history = HealthHistory.Read(_settings.ProjectPath);
        if (history.Count > 0)
        {
            var reds = history.Count(h => h.Level == ProjectHealthLevel.Red);
            charts.Add(ChartPanels.Panel("Stato settimana per settimana",
                history.Count == 1 ? "Da questa settimana il buddy tiene il colore di ogni settimana."
                    : $"Ultime {history.Count} settimane · {reds} rosse, {history.Count(h => h.Level == ProjectHealthLevel.Yellow)} gialle",
                new ColumnChart
                {
                    Labels = history.Select(h => h.Week[(h.Week.IndexOf('W'))..]).ToList(),
                    Columns = history.Select(h => (IReadOnlyList<ColumnPart>)[new ColumnPart((int)h.Level + 1, LevelColor(h.Level))]).ToList(),
                    ShowTotals = false,
                    Highlight = history.Count - 1,
                    Height = 150,
                },
                [("verde", ChartGreen, false), ("giallo", ChartYellow, false), ("rosso", ChartRed, false)]));
        }

        // The hours promised for the next weeks against the time there is.
        if (_board is { } board && ProjectHealth.Capacity(board, today, _settings.WeeklyHours) is { Available: > 0 } capacity)
        {
            var over = capacity.Ratio > 1;
            charts.Add(ChartPanels.Panel($"Carico delle prossime {capacity.Weeks} settimane",
                (over ? $"{Math.Round(capacity.Ratio * 100):0}% del tempo che c'è: cosa togli o sposti?" : $"{Math.Round(capacity.Ratio * 100):0}% del tempo che c'è")
                + (capacity.Unestimated > 0 ? $" · {capacity.Unestimated} task senza stima" : "")
                + $" · {_settings.WeeklyHours:0} ore a settimana (Impostazioni → Progetti)",
                new BarChart
                {
                    Rows = [new BarRow("Promesse (stime)", capacity.Promised), new BarRow("Disponibili", capacity.Available)],
                    Max = Math.Max(capacity.Promised, capacity.Available) * 1.05,
                    Color = over ? ChartRed : ChartGreen,
                    Unit = " h",
                }));
        }

        // Where the open risks sit.
        var open = Risks.Ranked(LoadRisks());
        if (open.Count > 0)
        {
            var high = open.Count(r => r.Level == RiskLevel.High);
            charts.Add(ChartPanels.Panel("Matrice dei rischi aperti",
                $"{open.Count} aperti · {high} alti · {open.Count(r => r.Mitigation is null)} senza mitigazione",
                new RiskMatrixChart { Cells = Risks.Matrix(open) }));
        }

        if (DecisionsChart() is { } decisions)
        {
            charts.Add(decisions);
        }

        // Colleagues' open commitments: who the project waits on, and who is late.
        IReadOnlyList<SaidEntry> said;
        try
        {
            said = _vault.IsAvailable ? Said.All(_vault, _settings.ProjectPath) : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            said = [];
        }

        var people = said.Where(c => c.IsOpenCommitment && !Said.IsMe(c.Who, Me)).GroupBy(c => c.Who, StringComparer.CurrentCultureIgnoreCase)
            .Select(g => (Who: g.Key, Open: g.Count(), Late: g.Count(c => c.IsLate(today)))).OrderByDescending(p => p.Open).Take(8).ToList();
        if (people.Count > 0)
        {
            charts.Add(ChartPanels.Panel("Impegni aperti dei colleghi",
                $"Il progetto aspetta {people.Sum(p => p.Open)} cose da {people.Count} persone · {people.Sum(p => p.Late)} scadute",
                new BarChart
                {
                    Rows = people.Select(p => new BarRow(p.Late > 0 ? $"{p.Who} ({p.Late} scaduti)" : p.Who, p.Open)).ToList(),
                    Max = Math.Max(ProjectHealth.OverloadedCommitments, people.Max(p => p.Open)),
                    Color = Color.Parse("#B99BF5"),
                }));
        }

        return charts;
    }

    /// <summary>How the decisions looked back at turned out, as one bar; null when none was looked back at yet.</summary>
    private Control? DecisionsChart()
    {
        var today = DateOnly.FromDateTime(DateTime.Today);
        var decisions = NoteTitled(Decisions.Note) is { } note ? Decisions.Parse(note.Content, _settings.TaskIdPattern) : [];
        var tally = Decisions.Tally(decisions).ToDictionary(t => t.Verdict, t => t.Count);
        var judged = tally.Values.Sum();
        if (judged == 0)
        {
            return null;
        }

        int Count(string verdict) => tally.TryGetValue(verdict, out var n) ? n : 0;
        var awaiting = decisions.Count(d => d.AwaitsOutcome(today));
        var right = Count(Decisions.Verdicts[0]);
        return ChartPanels.Panel("Com'è andata con le decisioni",
            $"{judged} riviste · {Math.Round(right * 100.0 / judged):0}% giuste" + (awaiting > 0 ? $" · {awaiting} da rivedere" : ""),
            ChartPanels.Segments([(right, ChartGreen), (Count(Decisions.Verdicts[1]), ChartYellow), (Count(Decisions.Verdicts[2]), ChartRed), (awaiting, ChartGrey)]),
            [($"giuste {right}", ChartGreen, false), ($"in parte {Count(Decisions.Verdicts[1])}", ChartYellow, false),
                ($"sbagliate {Count(Decisions.Verdicts[2])}", ChartRed, false), ($"da rivedere {awaiting}", ChartGrey, false)]);
    }
}
