namespace Buddy.Core.Vault;

/// <summary>One thing to tidy in the vault; <paramref name="Target"/> is the note to open (null: nothing to open).</summary>
public sealed record HealthIssue(string Icon, string Text, string? Target)
{
    /// <summary>For a broken link: the title linked, and a note with a near-identical name to link instead.</summary>
    public string? MissingTitle { get; init; }

    public string? Suggestion { get; init; }

    public bool IsBrokenLink => MissingTitle is not null && Target is not null;

    public bool HasSuggestion => IsBrokenLink && Suggestion is not null;
}

/// <summary>
/// Small checks that keep the vault useful: links to notes that do not exist, notes nobody links to, tasks to do
/// without a "Fatto quando" (nobody knows when they are finished) and manual checklists left half done for days.
/// </summary>
public static class VaultHealth
{
    /// <summary>Folders whose notes are not meant to be linked (screenshots, archives…).</summary>
    private static readonly string[] UnlinkedFolders = ["Test web", "Test manuali", "Task", "Appunti", "Archivio", "Retro", "Diario"];

    public const int StaleChecklistDays = 7;

    /// <param name="elsewhere">Note titles in the rest of the Obsidian vault: Obsidian resolves links there too.</param>
    /// <param name="projectPath">The project folder: images in its Allegati folder that no note embeds are reported.</param>
    /// <param name="staleFactDays">Facts the AI wrote more than these days ago are listed to confirm again (0: not checked).</param>
    public static IReadOnlyList<HealthIssue> Check(ProjectBoard board, NoteGraph graph, IReadOnlyList<ManualTestDoc> checklists, DateOnly today,
        int max = 8, IReadOnlySet<string>? elsewhere = null, string? projectPath = null, int staleFactDays = 0)
    {
        var issues = new List<HealthIssue>();

        // Facts the AI wrote long ago ("_(call 2026-05-20)_"): roles and habits change, check them again.
        foreach (var fact in DatedFacts.Stale(board.Notes, today, staleFactDays))
        {
            var where = fact.Section.Length > 0 ? $"{fact.Section}: " : "";
            issues.Add(new HealthIssue("🕰",
                $"Da riconfermare in {Path.GetFileNameWithoutExtension(fact.Note)}: {where}{Short(fact.Text)} ({fact.Source} {fact.Date:yyyy-MM-dd}, {today.DayNumber - fact.Date.DayNumber} giorni fa · /ricorda controlla)",
                fact.Note));
        }

        // Links to notes not created: the note that links them is the one to fix.
        foreach (var missing in graph.Nodes.Where(n => n.IsMissing && elsewhere?.Contains(n.Title) != true))
        {
            var from = graph.Edges.Where(e => e.From == missing.Id || e.To == missing.Id)
                .Select(e => e.From == missing.Id ? e.To : e.From)
                .FirstOrDefault();
            var source = from is null ? null : graph.Nodes.FirstOrDefault(n => n.Id == from);
            var titles = graph.Nodes.Where(n => !n.IsMissing).Select(n => n.Title).Concat(elsewhere ?? (IEnumerable<string>)[]);
            issues.Add(new HealthIssue("🔗", $"Link rotto: [[{missing.Title}]]{(source is null ? "" : $" in {source.Title}")}", source?.Id)
            {
                MissingTitle = missing.Title,
                Suggestion = Text.Similarity.Closest(missing.Title, titles),
            });
        }

        // Tasks to do without a "Fatto quando".
        foreach (var item in board.Columns.Where(c => c.Key == "todo").SelectMany(c => c.Items)
                     .Where(i => i.Id is not null && !i.Done && !HasDoneWhen(i)))
        {
            issues.Add(new HealthIssue("🎯", $"{item.Id} senza «Fatto quando»", board.Columns.First(c => c.Key == "todo").NotePath));
        }

        // Checklists started and then left.
        foreach (var doc in checklists.Where(d => d.Total > 0 && d.Done < d.Total && d.Updated is { } updated
                                                  && today.DayNumber - updated.DayNumber >= StaleChecklistDays))
        {
            issues.Add(new HealthIssue("🧪", $"{doc.Title}: {doc.Done}/{doc.Total} casi, ferma da {today.DayNumber - doc.Updated!.Value.DayNumber} giorni", doc.RelativePath));
        }

        // Notes nobody links to (outside the folders that are fine on their own).
        foreach (var orphan in graph.Nodes.Where(n => !n.IsMissing && n.Degree == 0
                                                      && !UnlinkedFolders.Any(f => n.Id.StartsWith(f + "/", StringComparison.OrdinalIgnoreCase))))
        {
            issues.Add(new HealthIssue("🏝", $"Nota isolata: {orphan.Title} (nessun link da o verso altre note)", orphan.Id));
        }

        // Images pasted into a note and then removed from it (or never saved): they only take space.
        foreach (var image in projectPath is null ? [] : UnusedImages(projectPath, board.Notes))
        {
            issues.Add(new HealthIssue("🖼", $"Immagine non usata da nessuna nota: {NoteImages.Folder}/{image} (si può eliminare)", null));
        }

        return issues.Take(max).ToList();
    }

    /// <summary>The images of the project's Allegati folder that no note embeds or links (by file name, as Obsidian does).</summary>
    public static IReadOnlyList<string> UnusedImages(string projectPath, IReadOnlyList<VaultNote> notes)
    {
        var folder = Path.Combine(projectPath, NoteImages.Folder);
        if (!Directory.Exists(folder))
        {
            return [];
        }

        try
        {
            return Directory.EnumerateFiles(folder)
                .Where(NoteImages.IsImage)
                .Select(f => Path.GetFileName(f))
                .Where(name => !notes.Any(n => n.Content.Contains(name, StringComparison.OrdinalIgnoreCase)
                                               || n.Content.Contains(Uri.EscapeDataString(name), StringComparison.OrdinalIgnoreCase)))
                .Order(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>How many issues there are in all (the list shown is cut at a few).</summary>
    public static int Count(ProjectBoard board, NoteGraph graph, IReadOnlyList<ManualTestDoc> checklists, DateOnly today, int staleFactDays = 0) =>
        Check(board, graph, checklists, today, int.MaxValue, staleFactDays: staleFactDays).Count;

    /// <summary>
    /// Titles of the notes in the Obsidian vault around <paramref name="projectPath"/> (the folder holding ".obsidian"),
    /// outside the project; empty when the project is not inside a vault.
    /// </summary>
    public static IReadOnlySet<string> TitlesElsewhere(string projectPath)
    {
        var titles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var vault = Directory.Exists(projectPath) ? new DirectoryInfo(projectPath).Parent : null;
        while (vault is not null && !Directory.Exists(Path.Combine(vault.FullName, ".obsidian")))
        {
            vault = vault.Parent;
        }

        if (vault is null)
        {
            return titles;
        }

        try
        {
            var project = Path.GetFullPath(projectPath).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            foreach (var file in Directory.EnumerateFiles(vault.FullName, "*.md", SearchOption.AllDirectories))
            {
                if (!file.StartsWith(project, StringComparison.OrdinalIgnoreCase) && !file.Contains(Path.DirectorySeparatorChar + ".", StringComparison.Ordinal))
                {
                    titles.Add(Path.GetFileNameWithoutExtension(file));
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A folder that cannot be read: some links may be reported as broken.
        }

        return titles;
    }

    private static string Short(string text) => text.Length > 70 ? text[..69].TrimEnd() + "…" : text;

    private static bool HasDoneWhen(BoardItem item) =>
        item.Details.Any(d => d.Contains("Fatto quando", StringComparison.OrdinalIgnoreCase))
        || item.Raw.Contains("Fatto quando", StringComparison.OrdinalIgnoreCase)
        || item.Field("fatto quando", "fattoquando", "done") is not null;
}
