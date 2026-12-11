using System.ComponentModel;
using System.Globalization;
using System.Text.RegularExpressions;
using Avalonia.Media;
using Buddy.Core.Vault;

namespace Buddy.App.Project;

/// <summary>A step in the flow bar of the overview: its share of all items.</summary>
public sealed record SegmentView(string Label, int Count, IBrush Accent)
{
    public Avalonia.Controls.GridLength Width => new(Math.Max(Count, 0), Avalonia.Controls.GridUnitType.Star);

    public string Text => $"{Label} {Count}";
}

/// <summary>One week of the activity chart: items added and tasks closed, with bar heights in pixels.</summary>
public sealed record WeekView(string Label, int Added, int Closed, double AddedHeight, double ClosedHeight, bool IsCurrent)
{
    public string Tip => $"Settimana del {Label}: {Added} voci nuove, {Closed} task chiusi";

    /// <summary>"5 · 2": new and closed, over the bars under the pointer.</summary>
    public string ValueText => $"{Added} · {Closed}";

    public bool HasAdded => Added > 0;

    public bool HasClosed => Closed > 0;
}

/// <summary>One plan limit drawn like Claude Code's usage panel: label, reset time and share on one line, the bar below.</summary>
public sealed record LimitView(string Label, string Reset, string PercentText, double Percent, bool IsWarning, bool HasPercent)
{
    public static LimitView From(Buddy.Core.Claude.ClaudeRateLimit limit) => new(
        limit.Label, limit.ResetText, limit.PercentText, Math.Clamp((limit.Utilization ?? 0) * 100, 0, 100),
        limit.IsWarning || limit.IsBlocked || limit.Utilization >= 0.8, limit.Utilization is not null);
}

/// <summary>Builds the overview's chart data from the board.</summary>
public static class Activity
{
    /// <summary>
    /// The last <paramref name="weeks"/> weeks (Monday first): "added" counts the dates of items still in the flow or
    /// rejected (the day they were written), "closed" the dates in Fatti (the day they were approved).
    /// </summary>
    public static List<WeekView> Weeks(ProjectBoard board, DateOnly today, int weeks = 8, double maxHeight = 90)
    {
        var monday = today.AddDays(-(((int)today.DayOfWeek + 6) % 7));
        var starts = Enumerable.Range(0, weeks).Select(i => monday.AddDays(-7 * (weeks - 1 - i))).ToList();
        int WeekOf(DateOnly date) => starts.FindLastIndex(s => date >= s);

        var added = new int[weeks];
        var closed = new int[weeks];
        foreach (var column in board.Columns)
        {
            foreach (var item in column.Items.Where(i => i.Date is not null))
            {
                var week = WeekOf(item.Date!.Value);
                if (week < 0 || item.Date > today)
                {
                    continue;
                }

                if (column.Key == "fatti")
                {
                    closed[week]++;
                }
                else
                {
                    added[week]++;
                }
            }
        }

        var max = Math.Max(1, Math.Max(added.Max(), closed.Max()));
        var culture = CultureInfo.GetCultureInfo("it-IT");
        return starts.Select((start, i) => new WeekView(
            start.ToString("d MMM", culture), added[i], closed[i],
            Math.Max(added[i] > 0 ? 4 : 0, added[i] * maxHeight / max),
            Math.Max(closed[i] > 0 ? 4 : 0, closed[i] * maxHeight / max),
            i == weeks - 1)).ToList();
    }
}
