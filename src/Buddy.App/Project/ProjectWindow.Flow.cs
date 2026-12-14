using Avalonia.Controls;
using Avalonia.Media;
using Buddy.Core.Repo;
using Buddy.Core.Vault;

namespace Buddy.App.Project;

/// <summary>
/// 📈 Flusso: how long the open items have been waiting and how long the closed tasks took, against their
/// estimates.
/// </summary>
public partial class ProjectWindow
{
    /// <summary>The closed tasks with their first trace, read once in a while (the timelines read git and the notes).</summary>
    private (DateTime At, IReadOnlyList<ClosedTask> Tasks)? _flowCache;

    /// <summary>Closed tasks read for the lead time and the estimates: the latest ones, enough for a picture.</summary>
    private const int FlowClosedTasks = 30;

    private static readonly Color[] AgeColors = [Color.Parse("#7FD1AE"), Color.Parse("#F2B544"), Color.Parse("#FF8A65"), Color.Parse("#E57373")];

    /// <summary>
    /// "Flusso": how long the open items have been waiting (per column, by age), how long the last closed tasks took
    /// (working days from their first trace to the closing) and how that compares with their estimates; under the
    /// charts, the items waiting longest, each opening its card on the board.
    /// </summary>
    private async Task<PageContent> FlowPageAsync(bool refresh)
    {
        if (_board is not { } board)
        {
            return new PageContent("", null, [], [], "La bacheca non è ancora pronta.");
        }

        var today = DateOnly.FromDateTime(DateTime.Today);
        var charts = new List<Control>();

        // New and closed week by week (it was on the Panoramica).
        var weeks = Activity.Weeks(board, today);
        if (weeks.Any(w => w.Added + w.Closed > 0))
        {
            var added = Color.Parse("#B99BF5");
            var closedColor = Color.Parse("#5FBF77");
            charts.Add(ChartPanels.Panel("Nuove e chiuse, ultime 8 settimane",
                $"{weeks.Sum(w => w.Added)} voci nuove · {weeks.Sum(w => w.Closed)} task chiusi",
                new ColumnChart
                {
                    Labels = weeks.Select(w => w.Label).ToList(),
                    Columns = weeks.Select(w => (IReadOnlyList<ColumnPart>)[new ColumnPart(w.Added, added), new ColumnPart(w.Closed, closedColor)]).ToList(),
                    Highlight = weeks.FindIndex(w => w.IsCurrent) is var current and >= 0 ? current : null,
                    Height = 170,
                },
                [("nuove", added, false), ("chiuse", closedColor, false)]));
        }

        // Aging: every open column, its items split by age.
        var aging = FlowStats.Aging(board, today);
        var columns = FlowStats.OpenColumns.Where(c => aging.Any(a => a.ColumnKey == c)).ToList();
        if (columns.Count > 0)
        {
            var histogram = FlowStats.AgeHistogram(aging, columns);
            var oldest = aging[0];
            charts.Add(ChartPanels.Panel("Da quanto aspettano le voci aperte",
                $"{aging.Count} voci aperte · la più vecchia: {oldest.Id ?? "«" + Short(oldest.Title) + "»"} in {oldest.ColumnTitle}, da {oldest.Days} giorni",
                new ColumnChart
                {
                    Labels = columns.Select(c => board.Columns.First(b => b.Key == c).Title).ToList(),
                    Columns = histogram.Select(h => (IReadOnlyList<ColumnPart>)h.Select((n, b) => new ColumnPart(n, AgeColors[b])).ToList()).ToList(),
                    Height = 190,
                },
                FlowStats.AgeBuckets.Select((b, i) => (b.Label, AgeColors[i], false))));
        }

        // Closed tasks: their first trace from the timeline (board, notes, journal, commits), read in the background.
        IReadOnlyList<ClosedTask> closed;
        if (!refresh && _flowCache is { } cached && DateTime.Now - cached.At < TimeSpan.FromMinutes(10))
        {
            closed = cached.Tasks;
        }
        else
        {
            _repo ??= new GitRepo(Microsoft.Extensions.Options.Options.Create(_settings), TimeProvider.System);
            var repo = _repo;
            var items = board.Columns.Where(c => c.Key == "fatti").SelectMany(c => c.Items)
                .Where(i => i.Id is not null && i.Date is not null)
                .OrderByDescending(i => i.Date).Take(FlowClosedTasks).ToList();
            closed = await Task.Run(async () =>
            {
                var list = new List<ClosedTask>();
                foreach (var item in items)
                {
                    var events = await TaskTimeline.BuildAsync(item.Id!, board, _vault, repo, _settings.Mentor.JournalPath, _settings.ProjectPath);
                    var start = events.Count > 0 ? events.Min(e => e.Date) : item.Date!.Value;
                    list.Add(new ClosedTask(item.Id!, item.Title, start < item.Date!.Value ? start : item.Date.Value, item.Date.Value,
                        FlowStats.EstimateHours(item.Field("stima"))));
                }

                return (IReadOnlyList<ClosedTask>)list;
            });
            _flowCache = (DateTime.Now, closed);
        }

        if (closed.Count > 0)
        {
            var counts = FlowStats.LeadHistogram(closed);
            var median = FlowStats.Median(closed.Select(t => (double)t.Workdays)) ?? 0;
            var longest = closed.MaxBy(t => t.Workdays)!;
            charts.Add(ChartPanels.Panel("Quanto ci mette un task a chiudersi",
                $"mediana {Format(median)} giorni lavorativi sugli ultimi {closed.Count} chiusi · il più lungo: {longest.Id}, {longest.Workdays} giorni",
                new ColumnChart
                {
                    Labels = FlowStats.LeadBuckets.Select(b => b.Label + " g").ToList(),
                    Columns = counts.Select(n => (IReadOnlyList<ColumnPart>)[new ColumnPart(n, Color.Parse("#5FBF77"))]).ToList(),
                    Height = 190,
                }));

            var estimated = closed.Where(t => t.EstimateHours is > 0).ToList();
            if (estimated.Count >= 3)
            {
                var slope = 1 / FlowStats.HoursPerDay;
                var overrun = FlowStats.Overrun(estimated) ?? 1;
                var verdict = overrun switch
                {
                    < 0.8 => $"In mediana chiudi prima della stima ({Format(overrun)}×)",
                    <= 1.25 => $"In mediana le stime tengono ({Format(overrun)}×)",
                    _ => $"In mediana un task dura {Format(overrun)} volte la stima",
                };
                // With the timer ([tempo::]) the hours really worked, not the days elapsed.
                var worked = WorkTimer.Precision(board) is { } precision
                    ? $" Con il timer, sulle ore lavorate di {precision.Count} task: {WorkTimer.RatioText(precision.Ratio)} rispetto alla stima."
                    : "";
                charts.Add(ChartPanels.Panel("Stima contro realtà",
                    $"{verdict}, su {estimated.Count} task stimati. Conta i giorni lavorativi trascorsi (8 h l'uno): attese e revisioni comprese, non solo le ore di lavoro.{worked}",
                    new ScatterChart
                    {
                        Points = estimated.Select(t => new ScatterPoint(t.EstimateHours!.Value, t.Workdays,
                            t.Workdays * FlowStats.HoursPerDay > t.EstimateHours.Value * 1.25 ? Color.Parse("#E8857A") : Color.Parse("#5FBF77"))).ToList(),
                        XLabel = "stima (ore)",
                        YLabel = "giorni lavorativi",
                        ReferenceSlope = slope,
                        ReferenceLabel = "come stimato",
                    },
                    [("nei tempi", Color.Parse("#5FBF77"), false), ("oltre la stima", Color.Parse("#E8857A"), false), ("come stimato", Color.Parse("#A0A4B8"), true)]));
            }
            else
            {
                var hint = new TextBlock
                {
                    Text = $"Servono almeno 3 task chiusi con la stima: ora {estimated.Count} su {closed.Count}. La stima si scrive nella voce ([stima:: 4h], anche 1g o 30m).",
                    TextWrapping = Avalonia.Media.TextWrapping.Wrap,
                };
                hint.Classes.Add("muted");
                charts.Add(ChartPanels.Panel("Stima contro realtà", null, hint));
            }
        }

        // The items waiting longest, as cards that open on the board.
        var cards = aging.Take(9).Select(a => new PageCard(
            a.Id is null ? Short(a.Title, 90) : $"{a.Id} · {Short(a.Title, 80)}", a.ColumnTitle,
            [new Chip($"⏳ {a.Days} giorni", a.Days > 90 ? ChipKind.Hot : a.Days > 30 ? ChipKind.Warm : ChipKind.Plain)], null,
            a.Id is null ? a.NotePath : TaskTarget + a.Id, Flow.AccentHex(a.ColumnKey))).ToList();
        return new PageContent(
            "Come si muove il lavoro: da quanto aspettano le voci aperte, quanto ci mettono i task a chiudersi, quanto tengono le stime",
            cards.Count > 0 ? "**Le voci che aspettano da più tempo** (un clic le apre sulla bacheca)" : null, cards,
            [new PageButton("↻ Aggiorna", "refresh", "Rilegge la cronologia dei task chiusi (bacheca, note, commit)")],
            "Nessuna voce aperta: la bacheca è vuota.")
        {
            Charts = charts,
            ChartsFirst = true,
        };

        static string Short(string text, int max = 40) => text.Length > max ? text[..(max - 1)] + "…" : text;
        static string Format(double value) => value.ToString(value % 1 == 0 ? "0" : "0.0", Italian);
    }
}
