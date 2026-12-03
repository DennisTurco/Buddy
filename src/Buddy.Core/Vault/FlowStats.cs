using System.Globalization;
using System.Text.RegularExpressions;

namespace Buddy.Core.Vault;

/// <summary>An open item of the board and how long it has been there (from the date written on it).</summary>
public sealed record AgingItem(string ColumnKey, string ColumnTitle, string? Id, string Title, int Days, string NotePath);

/// <summary>A closed task: when its life started and ended, its estimate in hours (null when none or unreadable).</summary>
public sealed record ClosedTask(string Id, string Title, DateOnly Start, DateOnly End, double? EstimateHours)
{
    /// <summary>Working days from the first trace to the closing, both included, at least 1.</summary>
    public int Workdays => FlowStats.Workdays(Start, End);
}

/// <summary>
/// The numbers behind the Flusso page's charts: how long open items wait (aging), how long tasks take to close
/// (lead time, in working days) and how the estimates compare with what happened. Pure functions over the board and
/// the dates; the page gathers them.
/// </summary>
public static partial class FlowStats
{
    /// <summary>The open columns, in the flow's order.</summary>
    public static readonly string[] OpenColumns = ["appunti", "valutare", "todo", "attesa", "corso", "controllare"];

    /// <summary>The age buckets of the aging chart: up to (inclusive) these days, then "older".</summary>
    public static readonly (int UpTo, string Label)[] AgeBuckets = [(7, "≤ 1 settimana"), (30, "≤ 1 mese"), (90, "≤ 3 mesi"), (int.MaxValue, "oltre 3 mesi")];

    /// <summary>The lead time buckets (working days).</summary>
    public static readonly (int UpTo, string Label)[] LeadBuckets = [(1, "1"), (3, "2–3"), (5, "4–5"), (10, "6–10"), (20, "11–20"), (int.MaxValue, "> 20")];

    /// <summary>Hours of work in a day, to read "2g" as hours.</summary>
    public const double HoursPerDay = 8;

    /// <summary>Every open item with a date, oldest first.</summary>
    public static IReadOnlyList<AgingItem> Aging(ProjectBoard board, DateOnly today) =>
        board.Columns.Where(c => OpenColumns.Contains(c.Key))
            .SelectMany(c => c.Items.Where(i => i.Date is not null)
                .Select(i => new AgingItem(c.Key, c.Title, i.Id, i.Title, Math.Max(0, today.DayNumber - i.Date!.Value.DayNumber), c.NotePath)))
            .OrderByDescending(a => a.Days)
            .ToList();

    /// <summary>How many items of each column fall in each <see cref="AgeBuckets"/> bucket: [column][bucket].</summary>
    public static int[][] AgeHistogram(IReadOnlyList<AgingItem> items, IReadOnlyList<string> columns) =>
        columns.Select(c => AgeBuckets.Select((b, i) => items.Count(a => a.ColumnKey == c && Bucket(a.Days, AgeBuckets) == i)).ToArray()).ToArray();

    /// <summary>How many tasks fall in each <see cref="LeadBuckets"/> bucket.</summary>
    public static int[] LeadHistogram(IEnumerable<ClosedTask> tasks)
    {
        var counts = new int[LeadBuckets.Length];
        foreach (var task in tasks)
        {
            counts[Bucket(task.Workdays, LeadBuckets)]++;
        }

        return counts;
    }

    public static int Bucket(int value, IReadOnlyList<(int UpTo, string Label)> buckets)
    {
        for (var i = 0; i < buckets.Count; i++)
        {
            if (value <= buckets[i].UpTo)
            {
                return i;
            }
        }

        return buckets.Count - 1;
    }

    /// <summary>Monday to Friday from <paramref name="first"/> to <paramref name="last"/>, both included; at least 1.</summary>
    public static int Workdays(DateOnly first, DateOnly last)
    {
        if (last < first)
        {
            (first, last) = (last, first);
        }

        var days = Enumerable.Range(0, last.DayNumber - first.DayNumber + 1)
            .Count(d => first.AddDays(d).DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday));
        return Math.Max(1, days);
    }

    /// <summary>
    /// An estimate as written on a card, in hours: "4h", "2 ore", "30m", "1g", "1,5 giorni", "2d", "1h30". Null when it
    /// cannot be read ("S", "?", a range is read as its upper end: "2-4h" → 4).
    /// </summary>
    public static double? EstimateHours(string? estimate)
    {
        if (string.IsNullOrWhiteSpace(estimate))
        {
            return null;
        }

        var text = estimate.Trim().ToLowerInvariant().Replace(',', '.');
        double hours = 0;
        var found = false;
        var previous = "";
        foreach (Match m in EstimatePart().Matches(text))
        {
            var value = double.Parse(m.Groups["n"].Value, CultureInfo.InvariantCulture);
            var unit = m.Groups["u"].Value;
            if (unit.Length == 0 && previous is "h" or "ora" or "ore")
            {
                unit = "min"; // "1h30": the bare number after the hours is minutes
            }

            previous = unit;
            hours += unit switch
            {
                _ when unit.StartsWith('g') || unit.StartsWith('d') => value * HoursPerDay,
                _ when unit.StartsWith('m') => value / 60,
                _ when unit.StartsWith('s') && unit.Length > 1 => value * HoursPerDay * 5, // settimana
                _ => value,
            };
            found = true;
        }

        return found && hours > 0 ? hours : null;
    }

    /// <summary>The median, or null for no values.</summary>
    public static double? Median(IEnumerable<double> values)
    {
        var sorted = values.Order().ToList();
        if (sorted.Count == 0)
        {
            return null;
        }

        var middle = sorted.Count / 2;
        return sorted.Count % 2 == 1 ? sorted[middle] : (sorted[middle - 1] + sorted[middle]) / 2;
    }

    /// <summary>
    /// How much longer than estimated the tasks took, as a median ratio: working days elapsed × <see cref="HoursPerDay"/>
    /// over the hours estimated. 1 = on time; 2 = twice as long. It compares elapsed time with effort, so it measures
    /// the whole path (interruptions, waits, reviews), not the hours worked. Null with fewer than 3 estimated tasks.
    /// </summary>
    public static double? Overrun(IEnumerable<ClosedTask> tasks)
    {
        var ratios = tasks.Where(t => t.EstimateHours is > 0).Select(t => t.Workdays * HoursPerDay / t.EstimateHours!.Value).ToList();
        return ratios.Count >= 3 ? Median(ratios) : null;
    }

    // A number, then an optional unit; "2-4h": the last number of a range wins through the (?!-) guard.
    [GeneratedRegex(@"(?<n>\d+(?:\.\d+)?)(?!\s*-\s*\d)\s*(?<u>settiman\w*|giorn\w*|gg|g|d|days?|ore|ora|h|hours?|min\w*|m)?")]
    private static partial Regex EstimatePart();
}
