using System.Globalization;
using System.Text.Json;

namespace Buddy.Core.Vault;

/// <summary>How a goal moved in the last weeks: the change of its percentage and the weeks it has not moved.</summary>
public sealed record GoalTrend(int? Change, int Weeks, int StalledWeeks);

/// <summary>
/// The company goals' progress week by week, so a goal that does not move shows: one value per goal and ISO week (the
/// last one seen that week), kept in Buddy's data folder (<c>goal-history.json</c>), not in the vault, since nobody
/// asked to write it there. Recorded whenever the goals are computed (the Obiettivi and Azienda pages, the check-in).
/// </summary>
public static class GoalHistory
{
    /// <summary>The file (set by the app); null keeps no history (tests, tools).</summary>
    public static string? Path { get; set; }

    private static readonly Lock Gate = new();

    /// <summary>Weeks kept per company.</summary>
    private const int MaxWeeks = 104;

    /// <summary>Company (its shared folder) → week ("2026-W51") → goal → percentage.</summary>
    private sealed class Data : Dictionary<string, SortedDictionary<string, Dictionary<string, int>>>
    {
        public Data()
            : base(StringComparer.Ordinal)
        {
        }
    }

    public static string Week(DateOnly day) =>
        $"{ISOWeek.GetYear(day.ToDateTime(TimeOnly.MinValue))}-W{ISOWeek.GetWeekOfYear(day.ToDateTime(TimeOnly.MinValue)):00}";

    /// <summary>Saves this week's percentages of the goals with tasks; a failure to write is ignored (only the trend is lost).</summary>
    public static void Record(string company, IEnumerable<GoalProgress> goals, DateOnly today, string? path = null)
    {
        path ??= Path;
        if (path is null)
        {
            return;
        }

        lock (Gate)
        {
            try
            {
                var data = Load(path);
                var weeks = data.TryGetValue(company, out var known) ? known : data[company] = new SortedDictionary<string, Dictionary<string, int>>(StringComparer.Ordinal);
                var week = weeks.TryGetValue(Week(today), out var current) ? current : weeks[Week(today)] = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                var changed = false;
                foreach (var goal in goals.Where(g => g.Percent is not null))
                {
                    if (!week.TryGetValue(goal.Goal.Name, out var old) || old != goal.Percent)
                    {
                        week[goal.Goal.Name] = goal.Percent!.Value;
                        changed = true;
                    }
                }

                while (weeks.Count > MaxWeeks)
                {
                    weeks.Remove(weeks.Keys.First());
                }

                if (changed)
                {
                    Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
                    VaultWriter.WriteAtomic(path, JsonSerializer.Serialize(data, new JsonSerializerOptions { WriteIndented = true }));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                // no history this time
            }
        }
    }

    /// <summary>
    /// The goal's change over the last <paramref name="span"/> weeks it was recorded in (null with one week only), and
    /// how many of the last weeks it stayed at today's value. Weeks with no record (Buddy not opened) do not count.
    /// </summary>
    public static GoalTrend Trend(string company, string goal, DateOnly today, int span = 4, string? path = null)
    {
        path ??= Path;
        if (path is null)
        {
            return new GoalTrend(null, 0, 0);
        }

        List<int> values;
        lock (Gate)
        {
            try
            {
                values = Load(path).TryGetValue(company, out var weeks)
                    ? weeks.Where(w => string.CompareOrdinal(w.Key, Week(today)) <= 0 && w.Value.ContainsKey(goal))
                        .Select(w => w.Value[goal]).ToList()
                    : [];
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                values = [];
            }
        }

        if (values.Count == 0)
        {
            return new GoalTrend(null, 0, 0);
        }

        var last = values[^1];
        var stalled = values.AsEnumerable().Reverse().TakeWhile(v => v == last).Count() - 1; // weeks before this one at the same value
        var from = values[Math.Max(0, values.Count - 1 - span)];
        return new GoalTrend(values.Count > 1 ? last - from : null, Math.Min(span, values.Count - 1), stalled);
    }

    /// <summary>"+15% in 4 settimane", "fermo da 3 settimane"; null when there is not enough history to say.</summary>
    public static string? Label(GoalTrend trend, int percent)
    {
        if (trend.StalledWeeks >= 3 && percent < 100)
        {
            return $"fermo da {trend.StalledWeeks} settimane";
        }

        return trend.Change is { } change and not 0 && trend.Weeks > 0
            ? $"{(change > 0 ? "+" : "")}{change}% in {trend.Weeks} settiman{(trend.Weeks == 1 ? "a" : "e")}"
            : null;
    }

    private static Data Load(string path) =>
        File.Exists(path) ? JsonSerializer.Deserialize<Data>(File.ReadAllText(path)) ?? new Data() : new Data();
}
