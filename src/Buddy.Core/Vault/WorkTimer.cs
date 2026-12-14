namespace Buddy.Core.Vault;

/// <summary>
/// "▶ Inizia" on a card: the time worked on a task, kept running in Buddy's data folder (<c>timers.json</c>) until
/// "⏹ Ferma" adds it to the card's [tempo:: …]. Compared with [stima:: …] on the card and, for the closed tasks, in Andamento.
/// </summary>
public static class WorkTimer
{
    private const string File = "timers.json";

    /// <summary>Task id → when its timer started.</summary>
    public static IReadOnlyDictionary<string, DateTime> Running(string? folder = null) => DataFile.Load<Dictionary<string, DateTime>>(File, folder);

    public static void Start(string id, DateTime now, string? folder = null)
    {
        var all = DataFile.Load<Dictionary<string, DateTime>>(File, folder);
        all[id] = now;
        DataFile.Save(File, all, folder);
    }

    /// <summary>Stops the timer and logs the session (with the task's tags); returns how long it ran (null when it was not running).</summary>
    public static TimeSpan? Stop(string id, DateTime now, string? folder = null, IReadOnlyList<string>? tags = null)
    {
        var all = DataFile.Load<Dictionary<string, DateTime>>(File, folder);
        if (!all.Remove(id, out var started))
        {
            return null;
        }

        DataFile.Save(File, all, folder);
        var log = DataFile.Load<List<Session>>(LogFile, folder);
        log.Add(new Session(id, DateOnly.FromDateTime(now), (int)Math.Round((now - started).TotalMinutes), tags?.ToList() ?? []));
        DataFile.Save(LogFile, log.Where(s => s.Day.DayNumber > DateOnly.FromDateTime(now).DayNumber - 400).ToList(), folder);
        return now - started;
    }

    private const string LogFile = "timer-log.json";

    /// <summary>A stretch of work measured by the timer: on which task, which day, how long, under which tags.</summary>
    public sealed record Session(string Id, DateOnly Day, int Minutes, List<string> Tags);

    /// <summary>The sessions from <paramref name="from"/> to <paramref name="to"/>, both included.</summary>
    public static IReadOnlyList<Session> Sessions(DateOnly from, DateOnly to, string? folder = null) =>
        DataFile.Load<List<Session>>(LogFile, folder).Where(s => s.Day >= from && s.Day <= to).ToList();

    /// <summary>Forgets the last logged session of a task (its stop was undone).</summary>
    public static void Unlog(string id, string? folder = null)
    {
        var log = DataFile.Load<List<Session>>(LogFile, folder);
        if (log.FindLastIndex(s => s.Id == id) is var at and >= 0)
        {
            log.RemoveAt(at);
            DataFile.Save(LogFile, log, folder);
        }
    }

    /// <summary>"bug 6h, feature 10h, senza tag 2h": minutes per tag (a session counts for each of its tags), most first.</summary>
    public static IReadOnlyList<(string Tag, int Minutes)> ByTag(IEnumerable<Session> sessions) =>
        sessions.SelectMany(s => (s.Tags.Count == 0 ? ["senza tag"] : s.Tags).Select(t => (Tag: t.ToLowerInvariant(), s.Minutes)))
            .GroupBy(x => x.Tag).Select(g => (g.Key, g.Sum(x => x.Minutes))).OrderByDescending(x => x.Item2).ToList();

    /// <summary>Puts back a timer stopped by mistake (the card's undo).</summary>
    public static void Restore(string id, DateTime started, string? folder = null)
    {
        Unlog(id, folder);
        Start(id, started, folder);
    }

    /// <summary>"1h20", "45m", "3h": hours and minutes, as written in [tempo::].</summary>
    public static string Format(TimeSpan time)
    {
        var minutes = (int)Math.Round(time.TotalMinutes);
        return minutes < 60 ? $"{Math.Max(minutes, 1)}m" : minutes % 60 == 0 ? $"{minutes / 60}h" : $"{minutes / 60}h{minutes % 60:00}";
    }

    /// <summary>A [tempo::] value read back in hours ("1h20", "45m", "2h"); null when unreadable.</summary>
    public static double? Hours(string? worked) => FlowStats.EstimateHours(worked);

    /// <summary>The time already on the card plus <paramref name="more"/>.</summary>
    public static string Add(string? worked, TimeSpan more) =>
        Format(TimeSpan.FromHours(Hours(worked) ?? 0) + more);

    /// <summary>"⏱ 1h20 su 2h": the time against the estimate, for the card's chip.</summary>
    public static string Label(string worked, string? estimate) =>
        estimate is null ? $"⏱ {worked} lavorate" : $"⏱ {worked} su {estimate}";

    /// <summary>Over the estimate (by a quarter): the chip turns amber.</summary>
    public static bool Over(string worked, string? estimate) =>
        Hours(worked) is { } h && FlowStats.EstimateHours(estimate) is { } e && e > 0 && h > e * 1.25;

    /// <summary>
    /// The closed tasks with both an estimate and a time worked: how much longer they took than estimated (median ratio,
    /// 1 = on time) and how many. Null with fewer than 3.
    /// </summary>
    public static (double Ratio, int Count)? Precision(ProjectBoard board)
    {
        var ratios = board.Columns.Where(c => c.Key == "fatti").SelectMany(c => c.Items)
            .Select(i => (Worked: Hours(i.Worked), Estimate: FlowStats.EstimateHours(i.Field("stima", "estimate"))))
            .Where(x => x.Worked is > 0 && x.Estimate is > 0)
            .Select(x => x.Worked!.Value / x.Estimate!.Value).Order().ToList();
        return ratios.Count < 3 ? null : (ratios[ratios.Count / 2], ratios.Count);
    }

    /// <summary>"+30%" longer than estimated, "-10%" shorter, "in linea" within 5%.</summary>
    public static string RatioText(double ratio) =>
        Math.Abs(ratio - 1) < 0.05 ? "in linea" : ratio > 1 ? $"+{(ratio - 1) * 100:0}%" : $"-{(1 - ratio) * 100:0}%";
}
