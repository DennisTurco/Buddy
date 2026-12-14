using System.Text.RegularExpressions;

namespace Buddy.Core.Vault;

/// <summary>
/// The company's goals: the Obiettivi note of the shared notes folder ("Obiettivi", or the latest "Obiettivi 2027"),
/// read from its "## Obiettivi" section as a list or a table (Obiettivo, Chi, Traguardi), and their progress counted
/// on the boards of all the company's projects: a task of any of them with [obiettivo:: Nome] serves the goal.
/// </summary>
public static partial class CompanyGoals
{
    /// <summary>The company's Obiettivi note (full path): "Obiettivi" or the one starting so with the latest year; null without one.</summary>
    public static string? NotePath(BuddySettings settings) => NotePath(settings.SharedNotesPath, settings.ProjectPath);

    public static string? NotePath(string? folder, string? projectPath)
    {
        if (!SharedNotes.Has(folder, projectPath))
        {
            return null;
        }

        try
        {
            return Directory.EnumerateFiles(folder!, Goals.Note + "*.md", new EnumerationOptions { RecurseSubdirectories = true, MatchCasing = MatchCasing.CaseInsensitive })
                .Where(f => !Path.GetRelativePath(folder!, f).Split('/', '\\').Any(part => part.StartsWith('.')))
                .Select(f => (Path: f, Name: Path.GetFileNameWithoutExtension(f)))
                .Where(f => f.Name.Equals(Goals.Note, StringComparison.OrdinalIgnoreCase) || f.Name.StartsWith(Goals.Note + " ", StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(f => Year().Match(f.Name) is { Success: true } year ? int.Parse(year.Value, System.Globalization.CultureInfo.InvariantCulture) : 0)
                .ThenByDescending(f => File.GetLastWriteTimeUtc(f.Path))
                .Select(f => Path.GetFullPath(f.Path))
                .FirstOrDefault();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// The goals of a company note: only its "## Obiettivi" section when it has one (the rest is analysis, not goals),
    /// as list items ("- **Nome** — perché") and table rows (the "Obiettivo" column, "Chi" and "Traguardi" when there).
    /// </summary>
    public static IReadOnlyList<Goal> Parse(string content)
    {
        var text = content.ReplaceLineEndings("\n");
        if (Section().Match(text) is { Success: true } section)
        {
            text = section.Groups["body"].Value;
        }

        var goals = Goals.Parse(string.Join('\n', text.Split('\n').Where(l => !l.TrimStart().StartsWith('|')))).ToList();
        foreach (var goal in Table(text))
        {
            if (!goals.Any(g => Goals.Same(g.Name, goal.Name)))
            {
                goals.Add(goal);
            }
        }

        return goals;
    }

    /// <summary>The goals of the markdown tables of <paramref name="text"/>.</summary>
    private static IEnumerable<Goal> Table(string text)
    {
        string[]? header = null;
        foreach (var line in text.Split('\n').Select(l => l.Trim()))
        {
            if (!line.StartsWith('|'))
            {
                header = null; // a table ends at the first line that is not a row
                continue;
            }

            var cells = line.Trim('|').Split('|').Select(c => c.Trim()).ToArray();
            if (header is null)
            {
                header = cells.Select(c => c.Replace("*", "").ToLowerInvariant()).ToArray();
                continue;
            }

            if (cells.All(c => Regex.IsMatch(c, @"^:?-{2,}:?$")))
            {
                continue; // the line under the header
            }

            int Column(params string[] words) => Array.FindIndex(header, h => words.Any(w => h.Contains(w, StringComparison.Ordinal)));
            var what = Column("obiettiv", "goal");
            if (what < 0)
            {
                what = Array.FindIndex(header, h => h is not ("#" or "n" or "n."));
            }

            if (what < 0 || what >= cells.Length || cells[what].Length == 0)
            {
                continue;
            }

            var cell = cells[what];
            var bold = Goals.Bold().Match(cell);
            var (name, rest) = bold.Success ? (bold.Groups["name"].Value, cell.Remove(bold.Index, bold.Length)) : Goals.Split(cell);
            string Cell(int index) => index >= 0 && index < cells.Length ? cells[index] : "";
            yield return new Goal(name.Trim(), rest.Trim().TrimStart('—', '-', ':', '–', ',').Trim())
            {
                Who = Cell(Column("chi", "responsabil", "owner")),
                Milestones = Cell(Column("traguard", "milestone", "tappe")),
            };
        }
    }

    /// <summary>
    /// Each company goal with the tasks serving it on the given boards (the active project's and the others'), each task
    /// with its project's name.
    /// </summary>
    public static IReadOnlyList<GoalProgress> Progress(IReadOnlyList<Goal> goals, IEnumerable<(string Project, ProjectBoard Board)> boards)
    {
        var items = boards.SelectMany(b => b.Board.Columns.Where(c => c.Key != "rifiutati")
            .SelectMany(c => c.Items.Select(i => new GoalItem(i, c, b.Project)))).ToList();
        return goals.Select(goal => Goals.Progress(goal, items.Where(i => Goals.GoalOf(i.Item) is { } name && Goals.Same(name, goal.Name)))).ToList();
    }

    /// <summary>The company's key in <see cref="GoalHistory"/>: its shared notes folder.</summary>
    public static string CompanyKey(BuddySettings settings) => Path.GetFullPath(settings.SharedNotesPath ?? "").TrimEnd('/', '\\');

    /// <summary>The company's goals as written, without their progress (to offer them in a task's form); empty without the note.</summary>
    public static IReadOnlyList<Goal> Read(BuddySettings settings)
    {
        try
        {
            return NotePath(settings) is { } path ? Parse(File.ReadAllText(path)) : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>The company's goals with their progress on the active board and those of the other company projects.</summary>
    public static IReadOnlyList<GoalProgress> Load(BuddySettings settings, ProjectBoard activeBoard, string activeName)
    {
        var goals = Read(settings);
        if (goals.Count == 0)
        {
            return [];
        }

        var boards = Said.CompanyProjects(settings)
            .Select(p => (p.Name, ProjectBoard.LoadFolder(p.ProjectPath, string.IsNullOrWhiteSpace(p.TaskIdPattern) ? settings.TaskIdPattern : p.TaskIdPattern)))
            .Prepend((activeName, activeBoard));
        var progress = Progress(goals, boards);
        GoalHistory.Record(CompanyKey(settings), progress, DateOnly.FromDateTime(DateTime.Today)); // for the trend (see GoalHistory)
        return progress;
    }

    [GeneratedRegex(@"^##[ \t]+Obiettivi[^\n]*\n(?<body>.*?)(?=^##[ \t]|\z)", RegexOptions.Multiline | RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex Section();

    [GeneratedRegex(@"\b(19|20)\d{2}\b")]
    private static partial Regex Year();
}
