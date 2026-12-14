using System.Globalization;
using System.Text;

namespace Buddy.Core.Vault;

/// <summary>
/// "📄 Esporta": where the project stands, for a client or a manager — in progress, to review, stalled or blocked, due
/// soon, closed recently, next. In markdown or Word; written where the user chooses, never in the vault.
/// </summary>
public static class BoardReport
{
    private static readonly CultureInfo Italian = CultureInfo.GetCultureInfo("it-IT");

    public sealed record Section(string Title, IReadOnlyList<string> Lines);

    /// <param name="stalled">Since when each open task is unchanged (<see cref="CardActivity"/>).</param>
    public static IReadOnlyList<Section> Build(ProjectBoard board, DateOnly today, IReadOnlyDictionary<string, DateOnly> stalled)
    {
        IEnumerable<BoardItem> Items(params string[] keys) => board.Columns.Where(c => keys.Contains(c.Key)).SelectMany(c => c.Items);
        var open = Items("todo", "attesa", "corso", "controllare", "valutare").Where(i => i.Id is not null).Select(i => i.Id!)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        string Line(BoardItem i, string? more = null) =>
            $"{(i.Id is { } id ? id + " · " : "")}{i.Title.Replace("`", "")}{(more is null ? "" : " — " + more)}";
        int Priority(BoardItem i) => i.Field("priorita") is { } p && p.Any(char.IsDigit) ? p.First(char.IsDigit) - '0' : 9;

        var sections = new List<Section>
        {
            new("In corso", Items("corso").Concat(Items("todo").Where(i => i.InProgress))
                .Select(i => Line(i, i.Worked is { } w ? "lavorate " + w : null)).Distinct().ToList()),
            new("Da controllare", Items("controllare").Select(i => Line(i)).ToList()),
            new("In scadenza (14 giorni)", Items("todo", "attesa", "corso", "controllare").Where(i => i.Deadline is { } d && d.DayNumber - today.DayNumber <= 14)
                .OrderBy(i => i.Deadline).Select(i => Line(i, (i.Deadline < today ? "scaduto il " : "entro il ") + i.Deadline!.Value.ToString("d MMMM", Italian))).ToList()),
            new("Bloccati o fermi", Items("todo", "attesa", "corso").Where(i => i.Id is not null
                    && (i.After.Any(open.Contains) || i.Waiting || CardActivity.Label(stalled.TryGetValue(i.Id!, out var s) ? s : null, today) is not null))
                .Select(i => Line(i, i.After.Where(open.Contains).ToList() is { Count: > 0 } blockers ? "dopo " + string.Join(", ", blockers)
                    : i.Waiting ? "in attesa" + (i.Field(People.CardField) is { } who ? " di " + who : "")
                    : CardActivity.Label(stalled[i.Id!], today))).ToList()),
            new("Chiusi negli ultimi 14 giorni", Items("fatti").Where(i => i.Date is { } d && today.DayNumber - d.DayNumber <= 14)
                .OrderByDescending(i => i.Date).Select(i => Line(i, i.Date!.Value.ToString("d MMM", Italian))).ToList()),
            new("Prossimi", Items("todo").Where(i => !i.InProgress && !i.Waiting).OrderBy(Priority).ThenBy(i => i.Date ?? DateOnly.MaxValue)
                .Take(8).Select(i => Line(i, i.Field("priorita"))).ToList()),
        };
        return sections.Where(s => s.Lines.Count > 0).ToList();
    }

    public static string Markdown(string project, DateOnly today, IReadOnlyList<Section> sections)
    {
        var text = new StringBuilder($"# {project} — stato al {today.ToString("d MMMM yyyy", Italian)}\n");
        foreach (var section in sections)
        {
            text.Append($"\n## {section.Title}\n\n");
            foreach (var line in section.Lines)
            {
                text.Append("- ").Append(line).Append('\n');
            }
        }

        return text.ToString();
    }

    public static void Word(string path, string project, DateOnly today, IReadOnlyList<Section> sections) =>
        ManualTestReport.WriteDocx(path, project, "Stato al " + today.ToString("d MMMM yyyy", Italian),
            sections.SelectMany(s => s.Lines.Select(l => ("• " + l, false, true)).Prepend((s.Title, true, false))));
}
