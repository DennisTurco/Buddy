namespace Buddy.Core.Vault;

/// <summary>
/// "Pianifica la giornata": three tasks chosen for today (in progress first, then due soonest, then P1), kept in Buddy's
/// data folder (<c>day-plan.json</c>) for the day only. They get "🎯 oggi" on their card and a group of the Panoramica.
/// </summary>
public static class DayPlan
{
    private const string File = "day-plan.json";

    public const int Size = 3;

    private sealed class Data
    {
        public string Project { get; set; } = "";

        public DateOnly Day { get; set; }

        public List<string> Ids { get; set; } = [];
    }

    /// <summary>Today's tasks for the project (empty when not planned today).</summary>
    public static IReadOnlyList<string> Today(string project, DateOnly today, string? folder = null) =>
        DataFile.Load<Data>(File, folder) is { } data && data.Day == today && data.Project == project ? data.Ids : [];

    public static void Save(string project, DateOnly today, IEnumerable<string> ids, string? folder = null) =>
        DataFile.Save(File, new Data { Project = project, Day = today, Ids = ids.ToList() }, folder);

    /// <summary>The three to suggest: in progress, then by deadline or due date, then priority, then oldest.</summary>
    public static IReadOnlyList<BoardItem> Suggest(ProjectBoard board, DateOnly today)
    {
        int Priority(BoardItem i) => i.Field("priorita") is { } p && p.Any(char.IsDigit) ? p.First(char.IsDigit) - '0' : 9;
        return board.Columns.Where(c => c.Key is "corso" or "todo").SelectMany(c => c.Items.Select(i => (Column: c.Key, Item: i)))
            .Where(x => x.Item.Id is not null && !x.Item.Waiting)
            .OrderBy(x => x.Column == "corso" || x.Item.InProgress ? 0 : 1)
            .ThenBy(x => x.Item.Deadline ?? DateOnly.MaxValue)
            .ThenBy(x => Priority(x.Item))
            .ThenBy(x => x.Item.Date ?? DateOnly.MaxValue)
            .Select(x => x.Item).Take(Size).ToList();
    }
}
