using System.Text;
using Avalonia.Controls;
using Avalonia.Media;
using Buddy.Core.Claude;

namespace Buddy.App.Project;

/// <summary>
/// 💳 Costi: what Claude cost, per day and per kind of token, with its charts.
/// </summary>
public partial class ProjectWindow
{
    private PageContent CostsPage(string filter)
    {
        var header = new StringBuilder();
        var today = DateOnly.FromDateTime(DateTime.Today);
        if (_usage is { } usage)
        {
            var days = usage.Days;
            decimal Sum(Func<DateOnly, bool> when) => days.Where(d => when(d.Key)).Sum(d => d.Value.Cost);
            var monday = today.AddDays(-(((int)today.DayOfWeek + 6) % 7));
            header.AppendLine($"**Oggi** {usage.TodayCost.ToString("0.00", Italian)} $ · **questa settimana** {Sum(d => d >= monday).ToString("0.00", Italian)} $ · "
                              + $"**questo mese** {Sum(d => d.Year == today.Year && d.Month == today.Month).ToString("0.00", Italian)} $")
                .AppendLine();

            // The plan's limits (they were on the side bar's card): what is left and when it starts again.
            var limits = usage.Limits.Select(LimitView.From).ToList();
            if (limits.Count > 0)
            {
                header.AppendLine("**Limiti del piano** " + string.Join(" · ", limits.Select(l => $"{l.Label} {l.PercentText}" + (l.Reset.Length > 0 ? $" ({l.Reset})" : ""))))
                    .AppendLine();
            }
            else if (usage.LimitsProblem is { } problem)
            {
                header.AppendLine($"*Limiti del piano: {problem}*").AppendLine();
            }

            AppendTokenSplit(header, usage, today, monday, filter);
            header.AppendLine().AppendLine("*Lo storico per giorno e per modello parte da quando il Buddy ha iniziato a registrarlo.*");
        }

        // Tasks by Claude cost, from the "costo: …" tag the flow writes on the item.
        var tasks = (_board?.Columns ?? [])
            .SelectMany(c => c.Items.Select(i => (Column: c, Item: i)))
            .Where(x => x.Item.Id is not null && x.Item.Cost is > 0)
            .GroupBy(x => x.Item.Id!)
            .Select(g => g.OrderByDescending(x => x.Item.Date ?? DateOnly.MinValue).First())
            .Where(x => filter.Length == 0 || x.Item.Title.Contains(filter, StringComparison.CurrentCultureIgnoreCase)
                                           || x.Item.Id!.Contains(filter, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(x => x.Item.Cost)
            .ToList();
        var total = tasks.Sum(t => t.Item.Cost ?? 0);
        var cards = tasks.Select(t =>
        {
            var chips = new List<Chip> { new($"💳 {t.Item.Cost!.Value.ToString("0.00", Italian)} $", t.Item.Cost > 10 ? ChipKind.Hot : t.Item.Cost > 4 ? ChipKind.Warm : ChipKind.Plain), new(t.Column.Title, ChipKind.Plain) };
            if (t.Item.Field("stima") is { } estimate)
            {
                chips.Add(new Chip($"⏱ stima {estimate}", ChipKind.Plain));
            }

            if (t.Item.Rework > 0)
            {
                chips.Add(new Chip($"🔁 {t.Item.Rework}", ChipKind.Warm));
            }

            return new PageCard($"{t.Item.Id} · {t.Item.Title.Replace("`", "")}", t.Item.Date?.ToString("d MMMM yyyy", Italian), chips, null,
                t.Column.NotePath, total > 0 && t.Item.Cost >= total / Math.Max(1, tasks.Count) * 2 ? "#E8857A" : "#B99BF5");
        }).ToList();
        return new PageContent(
            $"Quanto hai speso con Claude · {tasks.Count} task con il costo segnato, {total.ToString("0.00", Italian)} $ in tutto",
            header.ToString(), cards, [],
            "Nessun task ha ancora il costo segnato (lo scrive /chiudi nella voce: «costo: 7,22 $»).")
        {
            Charts = _usage is { } shown ? CostCharts(shown, today) : [],
            ChartsFirst = true,
        };
    }

    private static readonly Color CostAccent = Color.Parse("#B99BF5");

    /// <summary>The colour of each part of the tokens, the same in the bar and its legend.</summary>
    private static Color TokenColor(TokenUse use) => use switch
    {
        TokenUse.Context => Color.Parse("#B99BF5"),
        TokenUse.Task => Color.Parse("#7FD1AE"),
        TokenUse.VaultRead => Color.Parse("#8AB4F8"),
        _ => Color.Parse("#F2B544"),
    };

    /// <summary>
    /// The Costi page's charts: the last 30 days of spending (with the average and the most expensive day), where this
    /// week's tokens went (and what to do when the context dominates), and the spending per model.
    /// </summary>
    private static List<Control> CostCharts(ClaudeUsage usage, DateOnly today)
    {
        var charts = new List<Control>();
        var days = usage.Days;
        var month = Enumerable.Range(0, 30).Select(i => today.AddDays(i - 29)).ToList();
        var costs = month.Select(d => (double)(days.TryGetValue(d, out var stat) ? stat.Cost : 0)).ToList();
        if (costs.Any(c => c > 0))
        {
            var peak = month[costs.IndexOf(costs.Max())];
            var spent = costs.Sum();
            var active = costs.Count(c => c > 0);
            charts.Add(ChartPanels.Panel("Spesa degli ultimi 30 giorni",
                $"{spent.ToString("0.00", Italian)} $ in {active} giorni con Claude · il più caro: {peak.ToString("dddd d MMMM", Italian)}, "
                + $"{costs.Max().ToString("0.00", Italian)} $",
                new ColumnChart
                {
                    Labels = month.Select(d => d.Day.ToString(Italian)).ToList(),
                    Columns = month.Select((d, i) => (IReadOnlyList<ColumnPart>)[new ColumnPart(costs[i], d == today ? CostAccent : Color.FromArgb(200, CostAccent.R, CostAccent.G, CostAccent.B))]).ToList(),
                    LabelEvery = 5,
                    ShowTotals = false,
                    Unit = "$",
                    Average = active > 0 ? spent / active : null,
                    Highlight = 29,
                    Height = 180,
                }, wide: true));
        }

        static DateTimeOffset Start(DateOnly day) => new(day.ToDateTime(TimeOnly.MinValue), TimeZoneInfo.Local.GetUtcOffset(day.ToDateTime(TimeOnly.MinValue)));
        var monday = today.AddDays(-(((int)today.DayOfWeek + 6) % 7));
        var week = usage.SplitSince(Start(monday));
        var (split, period) = week.Cost > 0 ? (week, "questa settimana") : (usage.SplitSince(DateTimeOffset.MinValue), $"ultime {usage.Requests.Count} richieste");
        if (split.Cost > 0)
        {
            var uses = Enum.GetValues<TokenUse>();
            var share = uses.ToDictionary(u => u, u => (double)(split[u].Cost / split.Cost));
            var top = share.MaxBy(s => s.Value);
            var advice = top.Key == TokenUse.Context && top.Value >= 0.5
                ? " Conversazioni lunghe e istruzioni grandi la fanno crescere: una conversazione nuova (↺) per ogni lavoro la tiene bassa."
                : "";
            var body = new StackPanel { Spacing = 8 };
            body.Children.Add(ChartPanels.Segments(uses.Select(u => ((double)split[u].Cost, TokenColor(u))).ToList()));
            charts.Add(ChartPanels.Panel($"Dove vanno i token · {period}",
                $"{TokenSplit.Label(top.Key)}: {Math.Round(top.Value * 100):0}% della spesa ({split.Cost.ToString("0.00", Italian)} $).{advice}",
                body,
                uses.Select(u => ($"{TokenSplit.Label(u)} {Math.Round(share[u] * 100):0}%", TokenColor(u), false))));
        }

        var models = usage.Models.Where(m => m.Value.Cost > 0).OrderByDescending(m => m.Value.Cost).ToList();
        if (models.Count > 0)
        {
            var max = (double)models.Max(m => m.Value.Cost);
            charts.Add(ChartPanels.Panel("Spesa per modello",
                "media a turno: " + string.Join(" · ", models.Select(m => $"{m.Key} {(m.Value.Turns == 0 ? 0 : m.Value.Cost / m.Value.Turns).ToString("0.00", Italian)} $")),
                new BarChart
                {
                    Rows = models.Select(m => new BarRow($"{m.Key} ({m.Value.Turns} turni)", (double)m.Value.Cost)).ToList(),
                    Max = max,
                    Color = CostAccent,
                    Unit = " $",
                }));
        }

        return charts;
    }

    /// <summary>
    /// Where the tokens went (context, task, vault read, vault update), today / this week / everything tracked,
    /// then the latest requests one by one with the same split.
    /// </summary>
    private static void AppendTokenSplit(StringBuilder header, ClaudeUsage usage, DateOnly today, DateOnly monday, string filter)
    {
        var requests = usage.Requests;
        if (requests.Count == 0)
        {
            header.AppendLine().AppendLine("*Il dettaglio per richiesta (contesto, task, vault) parte dalla prossima risposta di Claude.*");
            return;
        }

        static DateTimeOffset Start(DateOnly day) => new(day.ToDateTime(TimeOnly.MinValue), TimeZoneInfo.Local.GetUtcOffset(day.ToDateTime(TimeOnly.MinValue)));
        var periods = new (string Label, TokenSplit Split)[]
        {
            ("Oggi", usage.SplitSince(Start(today))),
            ("Settimana", usage.SplitSince(Start(monday))),
            ($"Ultime {requests.Count} richieste", usage.SplitSince(DateTimeOffset.MinValue)),
        };
        static string Cell(TokenShare share, TokenSplit of) =>
            $"{share.Cost.ToString("0.00", Italian)} $ · {ClaudeUsage.TokenText(share.Tokens)}"
            + (of.Cost > 0 ? $" · {Math.Round(share.Cost / of.Cost * 100):0}%" : "");

        header.AppendLine().AppendLine("### Dove vanno i token")
            .AppendLine($"| Voce | {string.Join(" | ", periods.Select(p => p.Label))} |")
            .AppendLine($"|---|{string.Concat(periods.Select(_ => "---|"))}");
        foreach (var use in Enum.GetValues<TokenUse>())
        {
            header.AppendLine($"| {TokenSplit.Label(use)} | {string.Join(" | ", periods.Select(p => Cell(p.Split[use], p.Split)))} |");
        }

        header.AppendLine($"| **Totale** | {string.Join(" | ", periods.Select(p => $"**{p.Split.Cost.ToString("0.00", Italian)} $** · {ClaudeUsage.TokenText(p.Split.Tokens)}"))} |")
            .AppendLine()
            .AppendLine("*Lettura contesto: istruzioni, CLAUDE.md, skill, conversazione e messaggio letti all'inizio. Esecuzione task: codice letto, comandi, "
                        + "ragionamento e risposta. Lettura e aggiornamento vault: note del progetto lette o scritte. A ogni passo Claude rilegge tutta la "
                        + "conversazione: quelle riletture sono contate a chi le ha portate dentro. I costi sono una stima ripartita sul costo vero del turno.*");

        var shown = requests.AsEnumerable().Reverse()
            .Where(r => filter.Length == 0 || r.Request.Contains(filter, StringComparison.CurrentCultureIgnoreCase))
            .Take(30).ToList();
        if (shown.Count == 0)
        {
            return;
        }

        header.AppendLine().AppendLine("### Ultime richieste")
            .AppendLine("| Quando | Richiesta | Modello | Passi | Contesto | Task | Vault ↓ | Vault ↑ | Totale |")
            .AppendLine("|---|---|---|---|---|---|---|---|---|");
        foreach (var r in shown)
        {
            var local = r.At.ToLocalTime();
            var when = DateOnly.FromDateTime(local.DateTime) == today ? local.ToString("HH:mm", Italian) : local.ToString("d MMM HH:mm", Italian);
            var text = r.Request.Replace("|", "/").Replace("`", "").Replace("*", "").Replace("[", "(").Replace("]", ")");
            string Part(TokenShare share) => share.Tokens == 0 ? "–" : $"{share.Cost.ToString("0.000", Italian)} $ · {ClaudeUsage.TokenText(share.Tokens)}";
            header.AppendLine($"| {when} | {(text.Length > 70 ? text[..70] + "…" : text)} | {r.Model} | {r.Calls} | {Part(r.Split.Context)} | {Part(r.Split.Task)} | "
                              + $"{Part(r.Split.VaultRead)} | {Part(r.Split.VaultWrite)} | **{r.Cost.ToString("0.000", Italian)} $** · {ClaudeUsage.TokenText(r.TotalTokens)} · {r.Seconds:0}s |");
        }
    }

    private static string Bar(decimal value, decimal full)
    {
        var blocks = full <= 0 ? 0 : (int)Math.Round(Math.Min(1, value / full) * 10);
        return new string('█', blocks) + new string('░', 10 - blocks);
    }
}
