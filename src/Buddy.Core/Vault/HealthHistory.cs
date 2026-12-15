using System.Globalization;
using System.Text.Json;

namespace Buddy.Core.Vault;

/// <summary>
/// The project's health week by week (the last level seen that week), in Buddy's data folder (<c>health-history.json</c>),
/// not in the vault: the trend says more than today's colour ("giallo da tre settimane").
/// </summary>
public static class HealthHistory
{
    /// <summary>The file, set at startup; null: nothing is kept (tests, snapshots).</summary>
    public static string? Path { get; set; }

    private static readonly Lock Gate = new();

    /// <summary>"2026-W51" for a day.</summary>
    public static string WeekOf(DateOnly day) =>
        $"{ISOWeek.GetYear(day.ToDateTime(TimeOnly.MinValue))}-W{ISOWeek.GetWeekOfYear(day.ToDateTime(TimeOnly.MinValue)):00}";

    /// <summary>The last <paramref name="weeks"/> weeks known for the project, oldest first, without recording anything.</summary>
    public static IReadOnlyList<(string Week, ProjectHealthLevel Level)> Read(string project, int weeks = 12)
    {
        if (Path is not { } path || string.IsNullOrWhiteSpace(project) || !File.Exists(path))
        {
            return [];
        }

        lock (Gate)
        {
            try
            {
                var data = JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, ProjectHealthLevel>>>(File.ReadAllText(path)) ?? [];
                return data.TryGetValue(project, out var history)
                    ? history.OrderBy(h => h.Key, StringComparer.Ordinal).TakeLast(weeks).Select(h => (h.Key, h.Value)).ToList()
                    : [];
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
            {
                return [];
            }
        }
    }

    /// <summary>Records today's level for the project and returns its last <paramref name="weeks"/> weeks, oldest first.</summary>
    public static IReadOnlyList<(string Week, ProjectHealthLevel Level)> Record(string project, ProjectHealthLevel level, DateOnly today, int weeks = 6)
    {
        if (Path is not { } path || string.IsNullOrWhiteSpace(project))
        {
            return [(WeekOf(today), level)];
        }

        lock (Gate)
        {
            Dictionary<string, Dictionary<string, ProjectHealthLevel>> data;
            try
            {
                data = File.Exists(path) ? JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, ProjectHealthLevel>>>(File.ReadAllText(path)) ?? [] : [];
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
            {
                data = [];
            }

            if (!data.TryGetValue(project, out var history))
            {
                data[project] = history = [];
            }

            var week = WeekOf(today);
            if (!history.TryGetValue(week, out var known) || known != level)
            {
                history[week] = level;
                foreach (var old in history.Keys.OrderByDescending(k => k, StringComparer.Ordinal).Skip(52).ToList())
                {
                    history.Remove(old);
                }

                try
                {
                    Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
                    File.WriteAllText(path, JsonSerializer.Serialize(data));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Only the trend is lost.
                }
            }

            return history.OrderBy(h => h.Key, StringComparer.Ordinal).TakeLast(weeks).Select(h => (h.Key, h.Value)).ToList();
        }
    }
}
