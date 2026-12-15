using System.Globalization;
using System.Text;
using Avalonia.Controls;
using Buddy.Core.Mentor;
using Buddy.Core.Vault;

namespace Buddy.App.Project;

/// <summary>
/// 🪞 Il mio profilo: the mentor's latest report on you, with its charts (marks, mood, episodes, interventions).
/// </summary>
public partial class ProjectWindow
{
    private static readonly Avalonia.Media.Color Lilac = Avalonia.Media.Color.Parse("#B99BF5");
    private static readonly Avalonia.Media.Color Grey = Avalonia.Media.Color.Parse("#A0A4B8");
    private static readonly Avalonia.Media.Color Green = Avalonia.Media.Color.Parse("#7BC47F");
    private static readonly Avalonia.Media.Color Amber = Avalonia.Media.Color.Parse("#E0B05C");
    private static readonly Avalonia.Media.Color Red = Avalonia.Media.Color.Parse("#E8857A");
    private static readonly Avalonia.Media.Color Blue = Avalonia.Media.Color.Parse("#7FA7E8");
    private static readonly Avalonia.Media.Color Teal = Avalonia.Media.Color.Parse("#5CC2C7");
    private static readonly Avalonia.Media.Color Pink = Avalonia.Media.Color.Parse("#D98BC8");

    /// <summary>
    /// The latest report of the mentor (Resoconto.md, in the journal): the portrait and the marks with how they moved on
    /// top; then the charts (the marks as a radar and over time, mood and hours from Andamento.md, the episodes month by
    /// month, the relationships with the people, the interventions' balance); then strengths, things to improve, next
    /// steps, one card per intervention, the skills from the pills.
    /// </summary>
    private PageContent ProfilePage(string filter)
    {
        var path = ProfileReports.PathFor(_settings);
        var reports = ProfileReports.Read(path);
        var report = reports.Count > 0 ? reports[0] : null;
        var previous = reports.Count > 1 ? reports[1] : null;
        var journal = _settings.Mentor.JournalPath ?? "";
        PageButton[] buttons =
        [
            new PageButton("＋ Nuovo resoconto", "profile:new", "Il mentore rilegge diario, profilo ed episodi e ti dà un resoconto con i voti (anche /resoconto in chat)"),
            new PageButton("📄 Apri il file", "profile:file", $"{ProfileReports.FileName} così com'è scritto, con i resoconti precedenti"),
            new PageButton("📒 Risultati", "profile:results", "Aggiorna il dossier di cosa hai ottenuto e con quale impatto, per valutazioni e colloqui (anche /risultati in chat)"),
            new PageButton("🧭 Direzione", "profile:direction", "Dove vuoi arrivare tra uno o due anni (anche /direzione in chat)"),
            new PageButton("🗣 Colloquio 1:1", "profile:one-to-one", "Prepara il colloquio con il tuo responsabile (anche /colloquio in chat)"),
        ];

        var header = new StringBuilder();
        if (report is not null)
        {
            if (report.Summary.Length > 0)
            {
                header.AppendLine(report.Summary).AppendLine();
            }

            if (report.Since.Length > 0)
            {
                header.AppendLine($"**Rispetto al {previous?.Date.ToString("d MMMM", Italian) ?? "resoconto precedente"}:** {report.Since}").AppendLine();
            }

            if (report.Average is { } average)
            {
                var line = $"*Media dei voti {average.ToString("0.0", Italian)}/10";
                if (previous?.Average is { } before)
                {
                    line += $" (il {previous.Date.ToString("d MMMM", Italian)} era {before.ToString("0.0", Italian)})";
                }

                header.AppendLine(line + ". Sono ipotesi dai fatti del diario, non giudizi: se non ti ritrovi, correggi il file.*");
            }
        }

        var charts = filter.Length == 0 ? ProfileCharts(reports, journal) : [];

        bool Matches(string text) => filter.Length == 0 || text.Contains(filter, StringComparison.CurrentCultureIgnoreCase);
        var cards = new List<PageCard>();
        void ListCard(string title, string? subtitle, IReadOnlyList<string> items, string accent)
        {
            var shown = items.Where(Matches).ToList();
            if (shown.Count > 0)
            {
                cards.Add(new PageCard(title, subtitle, [], string.Join("\n", shown.Select(i => "- " + i)), path, accent));
            }
        }

        if (report is not null)
        {
            // Why each mark: the evidence the mentor read, how many facts it rests on, how it moved since last time. A
            // mark on fewer than MinEvidence facts is not given as a number ("in formazione").
            var reasons = report.Scores
                .Where(s => Matches($"{s.Aspect} {s.Reason} {string.Join(" ", s.Evidence ?? [])}"))
                .Select(s =>
                {
                    var change = ProfileReports.Change(report, previous, s.Aspect);
                    var trend = change switch { > 0 => $" ↑{change}", < 0 => $" ↓{-change}", _ => "" };
                    var count = s.Evidence is { } ev ? $" · {Facts(ev.Count)}" : "";
                    var mark = s.Shown is { } v ? $"{v}/10{trend}{count}"
                        : s.Forming ? $"in formazione · {Facts(s.Evidence!.Count)} su {ProfileReports.MinEvidence}"
                        : "n.d.";
                    var line = $"- **{s.Aspect}** {mark}" + (s.Reason.Length > 0 ? $" — {s.Reason}" : "");
                    return s.Evidence is { Count: > 0 } facts ? $"{line}\n  - *{string.Join(" · ", facts)}*" : line;
                })
                .ToList();
            if (reasons.Count > 0)
            {
                var forming = report.Forming.Count();
                var unknown = report.Scores.All(s => s.Evidence is null);
                cards.Add(new PageCard("Perché questi voti",
                    unknown ? "indizi non contati: chiedi un nuovo resoconto per vederli"
                    : forming > 0 ? $"un voto compare con almeno {ProfileReports.MinEvidence} indizi distinti · {forming} ancora in formazione"
                    : $"ogni voto poggia su almeno {ProfileReports.MinEvidence} indizi distinti",
                    [], string.Join("\n", reasons), path, "#B99BF5"));
            }

            ListCard("Punti di forza", null, report.Strengths, "#7BC47F");
            ListCard("Da migliorare", null, report.Improvements, "#E0B05C");
            ListCard("Prossimi passi", "piccole azioni per le prossime due settimane", report.NextSteps, "#7FA7E8");
            void Interventions(IReadOnlyList<Intervention> items, bool positive)
            {
                foreach (var item in items.Where(i => Matches($"{i.What} {i.Why}")))
                {
                    var when = DateOnly.TryParseExact(item.When, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)
                        ? day.ToString("dddd d MMMM yyyy", Italian) : null;
                    cards.Add(new PageCard(item.What, when,
                        [positive ? new Chip("✅ intervento positivo", ChipKind.Good) : new Chip("⚠ da fare diversamente", ChipKind.Hot)],
                        item.Why.Length > 0 ? (positive ? "**Perché ha funzionato:** " : "**Cosa potevi fare diversamente:** ") + item.Why : null,
                        path, positive ? "#7BC47F" : "#E8857A"));
                }
            }

            Interventions(report.Positive, positive: true);
            Interventions(report.Negative, positive: false);
        }

        // Skills, from the pills and their reviews.
        var pills = Path.Combine(journal, "Pillole.md");
        if (filter.Length == 0 && journal.Length > 0 && File.Exists(pills) && SkillsMap.Parse(File.ReadAllText(pills)) is { Count: > 0 } skills)
        {
            cards.Add(new PageCard("Competenze", "dalle pillole e dai ripassi", [], SkillsMap.ToMarkdown(skills), pills, "#5CC2C7"));
        }

        if (reports.Count > 1 && filter.Length == 0)
        {
            var history = new StringBuilder("| Data | Media | Voti |\n|---|---|---|\n");
            foreach (var past in reports.Take(6))
            {
                history.AppendLine($"| {past.Date.ToString("d MMM yyyy", Italian)} | {past.Average?.ToString("0.0", Italian) ?? "n.d."} | "
                                   + string.Join(" · ", past.Rated.Select(s => $"{s.Aspect} {s.Shown}")) + " |");
            }

            cards.Add(new PageCard("Com'è cambiato", $"{reports.Count} resoconti", [], history.ToString(), path, "#B99BF5"));
        }

        return new PageContent(
            report is null
                ? $"Il resoconto del mentore su di te · in {ProfileReports.FileName}, privato"
                : $"Resoconto del {report.Date.ToString("d MMMM yyyy", Italian)}"
                  + (previous is null ? "" : $" · confronto con il {previous.Date.ToString("d MMMM", Italian)}")
                  + $" · in {ProfileReports.FileName}, privato",
            header.Length > 0 ? header.ToString().TrimEnd() : null, cards, buttons,
            report is null
                ? "Ancora nessun resoconto: chiedilo con «＋ Nuovo resoconto» o con /resoconto in chat. Più episodi, diari e retro ci sono, più è preciso."
                : "Nessuna voce corrisponde alla ricerca.")
        {
            Charts = charts,
        };
    }

    /// <summary>"1 indizio", "3 indizi".</summary>
    private static string Facts(int count) => count == 1 ? "1 indizio" : $"{count} indizi";

    /// <summary>The profile page's charts, each only when there is something to draw.</summary>
    private List<Control> ProfileCharts(IReadOnlyList<ProfileReport> reports, string journal)
    {
        var charts = new List<Control>();
        var report = reports.Count > 0 ? reports[0] : null;
        var previous = reports.Count > 1 ? reports[1] : null;

        // The marks as a radar, the previous report dashed under them.
        // Marks still forming (too few facts) are drawn as missing, with a note saying why.
        string? Note(AspectScore s) => s.Forming ? "pochi indizi" : null;
        if (report is not null && report.Scores.Any(s => s.Score is not null))
        {
            var series = new List<ChartSeries> { new("Oggi", Lilac, report.Scores.Select(s => (double?)s.Shown).ToList()) };
            var legend = new List<(string, Avalonia.Media.Color, bool)> { ($"{report.Date.ToString("d MMM", Italian)}", Lilac, false) };
            if (previous is not null)
            {
                series.Add(new ChartSeries("Prima", Grey, ProfileReports.Aspects
                    .Select(a => (double?)previous.Scores.FirstOrDefault(s => s.Aspect == a)?.Shown).ToList(), Dashed: true));
                legend.Add(($"{previous.Date.ToString("d MMM", Italian)}", Grey, true));
            }

            var missing = report.Scores.Count(s => s.Shown is null);
            charts.Add(ChartPanels.Panel("Il tuo profilo a colpo d'occhio",
                missing > 0 ? $"{missing} aspett{(missing == 1 ? "o" : "i")} senza voto: servono almeno {ProfileReports.MinEvidence} indizi nel diario" : "voti da 1 a 10",
                new RadarChart { Axes = report.Scores.Select(s => s.Aspect).ToList(), Series = series, Notes = report.Scores.Select(Note).ToList() }, legend));

            charts.Add(ChartPanels.Panel("I voti",
                previous is null ? "il primo resoconto: dal prossimo vedrai come cambiano" : $"↑↓ rispetto al {previous.Date.ToString("d MMMM", Italian)}",
                new BarChart
                {
                    Rows = report.Scores.Select(s => new BarRow(s.Aspect, s.Shown, ProfileReports.Change(report, previous, s.Aspect),
                        s.Forming ? $"in formazione {s.Evidence!.Count}/{ProfileReports.MinEvidence}" : null)).ToList(),
                }));
        }

        // The marks over time: the average, and the aspects that moved the most.
        if (reports.Count > 1)
        {
            var timeline = reports.Take(8).Reverse().ToList();
            Avalonia.Media.Color[] palette = [Blue, Green, Amber];
            var moved = ProfileReports.Aspects
                .Select(a => (Aspect: a, Values: timeline.Select(r => r.Scores.FirstOrDefault(s => s.Aspect == a)?.Shown).ToList()))
                .Where(x => x.Values.Count(v => v is not null) >= 2)
                .OrderByDescending(x => Math.Abs((x.Values.Last(v => v is not null) ?? 0) - (x.Values.First(v => v is not null) ?? 0)))
                .Take(3)
                .ToList();
            var series = new List<ChartSeries> { new("Media", Lilac, timeline.Select(r => r.Average).ToList()) };
            series.AddRange(moved.Select((m, i) => new ChartSeries(m.Aspect, palette[i], m.Values.Select(v => (double?)v).ToList())));
            charts.Add(ChartPanels.Panel("Come cambiano i voti", "la media e gli aspetti che si sono mossi di più",
                new LineChart { Labels = timeline.Select(r => r.Date.ToString("d MMM", Italian)).ToList(), Series = series, Min = 0, Max = 10 },
                series.Select(s => (s.Name, s.Color, false))));
        }

        // Mood and hours, week by week, from the weekly retro.
        var weeks = ProfileTrends.ReadAndamento(journal).TakeLast(12).ToList();
        if (weeks.Any(w => w.Mood is not null))
        {
            var moods = weeks.Where(w => w.Mood is not null).Select(w => w.Mood!.Value).ToList();
            charts.Add(ChartPanels.Panel("Umore per settimana", $"media {moods.Average().ToString("0.0", Italian)} su 5 · dai check-out (Andamento.md)",
                new LineChart
                {
                    Labels = weeks.Select(w => ProfileTrends.ShortWeek(w.Week)).ToList(),
                    Series = [new ChartSeries("Umore", Pink, weeks.Select(w => w.Mood).ToList())],
                    Min = 1, Max = 5, Step = 1,
                }));
        }

        if (weeks.Any(w => w.Hours is not null))
        {
            Avalonia.Media.Color Kept(WeekTrend w) => w.KeptKind switch { "sì" => Green, "in parte" => Amber, "no" => Red, _ => Grey };
            var kept = weeks.Count(w => w.KeptKind == "sì");
            var rated = weeks.Count(w => w.KeptKind.Length > 0);
            charts.Add(ChartPanels.Panel("Ore attive e abitudini",
                rated > 0 ? $"abitudine della settimana mantenuta {kept} volte su {rated}" : "ore al PC per settimana",
                new ColumnChart
                {
                    Labels = weeks.Select(w => ProfileTrends.ShortWeek(w.Week)).ToList(),
                    Columns = weeks.Select(w => (IReadOnlyList<ColumnPart>)[new ColumnPart(Math.Round(w.Hours ?? 0), Kept(w))]).ToList(),
                },
                rated > 0 ? [("mantenuta", Green, false), ("in parte", Amber, false), ("no", Red, false), ("non valutata", Grey, false)] : null));
        }

        // The episodes, month by month: those that went smoothly and those that hurt.
        var episodes = Episodes.Read(Episodes.PathFor(_settings));
        if (episodes.Count > 0)
        {
            var months = ProfileTrends.EpisodesByMonth(episodes, DateOnly.FromDateTime(DateTime.Today));
            var tense = months.Sum(m => m.Tense);
            var total = months.Sum(m => m.Calm + m.Tense);
            charts.Add(ChartPanels.Panel("Episodi con i colleghi", $"ultimi 6 mesi: {total} episodi, {tense} tes{(tense == 1 ? "o" : "i")}",
                new ColumnChart
                {
                    Labels = months.Select(m => m.Month.ToString("MMM", Italian)).ToList(),
                    Columns = months.Select(m => (IReadOnlyList<ColumnPart>)[new ColumnPart(m.Calm, Teal), new ColumnPart(m.Tense, Red)]).ToList(),
                },
                [("sereni", Teal, false), ("tesi", Red, false)]));
        }

        // How things stand with the people of the project.
        if (LoadPeople().All is { Count: > 0 } people)
        {
            var (counts, unset) = ProfileTrends.Relationships(people);
            if (counts.Any(c => c.Count > 0))
            {
                Avalonia.Media.Color[] shades = [Green, Teal, Blue, Amber, Red];
                charts.Add(ChartPanels.Panel("Rapporti con le persone",
                    $"{people.Count} persone nella nota Persone" + (unset > 0 ? $" · {unset} senza rapporto scritto" : ""),
                    new ColumnChart
                    {
                        Labels = counts.Select(c => c.Relationship).ToList(),
                        Columns = counts.Select((c, i) => (IReadOnlyList<ColumnPart>)[new ColumnPart(c.Count, shades[i])]).ToList(),
                    }));
            }
        }

        // The interventions' balance in the latest report.
        if (report is not null && report.Positive.Count + report.Negative.Count > 0)
        {
            var (good, bad) = (report.Positive.Count, report.Negative.Count);
            charts.Add(ChartPanels.Panel("Bilancio degli interventi",
                $"{good} riuscit{(good == 1 ? "o" : "i")} · {bad} da fare diversamente, nel resoconto del {report.Date.ToString("d MMMM", Italian)}",
                ChartPanels.Ratio(good, bad, Green, Red), [("riusciti", Green, false), ("da fare diversamente", Red, false)]));
        }

        return charts;
    }
}
