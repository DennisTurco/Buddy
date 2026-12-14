namespace Buddy.Core.Vault;

/// <summary>
/// The notes of the shared notes folder (<see cref="BuddySettings.SharedNotesPath"/>) by title: the company's Persone,
/// Glossario, Decisioni, Registro, read next to the project's own. Read from disk each time: the folder is outside
/// the vault, so the vault's watcher does not see it.
/// </summary>
public static class SharedNotes
{
    /// <summary>The label of what comes from the shared folder.</summary>
    public const string Label = "comune";

    /// <summary>
    /// The full path of the note titled <paramref name="title"/> in the shared folder: at its top, or the first one below
    /// (hidden folders skipped); null when missing, or when the shared folder is the project itself.
    /// </summary>
    public static string? PathOf(string? folder, string title, string? projectPath = null)
    {
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder) || (projectPath is not null && SameFolder(folder, projectPath)))
        {
            return null;
        }

        try
        {
            return Directory.EnumerateFiles(folder, title + ".md", new EnumerationOptions { RecurseSubdirectories = true, MatchCasing = MatchCasing.CaseInsensitive })
                .Where(f => !Path.GetRelativePath(folder, f).Split('/', '\\').Any(part => part.StartsWith('.')))
                .Select(Path.GetFullPath)
                .OrderBy(f => f.Length)
                .FirstOrDefault();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Where a new entry of <paramref name="title"/> goes in the shared folder: the note there, or a new one at its top.</summary>
    public static string NewPath(string folder, string title) => PathOf(folder, title) ?? Path.Combine(Path.GetFullPath(folder), title + ".md");

    /// <summary>The note titled <paramref name="title"/> of the shared folder (path relative to the folder), null when missing.</summary>
    public static VaultNote? Read(string? folder, string title, string? projectPath = null)
    {
        if (PathOf(folder, title, projectPath) is not { } path)
        {
            return null;
        }

        try
        {
            return new VaultNote(Path.GetRelativePath(folder!, path), File.ReadAllText(path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>The shared Decisioni and Glossario, as notes: for what the AI already knows and for the session's summary.</summary>
    public static IReadOnlyList<VaultNote> Known(BuddySettings settings) =>
        new[] { Read(settings.SharedNotesPath, Decisions.Note, settings.ProjectPath), Read(settings.SharedNotesPath, Glossary.Note, settings.ProjectPath) }
            .OfType<VaultNote>().ToList();

    /// <summary>True when the settings have a shared folder other than the project.</summary>
    public static bool Has(BuddySettings settings) => Has(settings.SharedNotesPath, settings.ProjectPath);

    public static bool Has(string? folder, string? projectPath) =>
        !string.IsNullOrWhiteSpace(folder) && Directory.Exists(folder) && (projectPath is null || !SameFolder(folder, projectPath));

    /// <summary>
    /// Moves a decision (its line, <see cref="Decision.Raw"/>) from the project's Decisioni to the company's, first in
    /// its list. The shared note is created when missing.
    /// </summary>
    public static void MoveDecision(string projectFile, string sharedFolder, string raw)
    {
        var to = NewPath(sharedFolder, Decisions.Note);
        if (!File.Exists(to))
        {
            File.WriteAllText(to, Decisions.Template.Replace("\n", Environment.NewLine));
        }

        VaultWriter.InsertItemFirst(to, Decisions.Section, raw.Trim());
        VaultWriter.ReplaceBlock(projectFile, raw, "");
    }

    /// <summary>
    /// Moves a term from the project's Glossario to the company's. When the company already defines it the project's
    /// line just goes (the company's meaning stays), so the two never disagree in silence: the caller says so.
    /// Returns false when it was already there.
    /// </summary>
    public static bool MoveTerm(string projectFile, string sharedFolder, string term)
    {
        var text = File.ReadAllText(projectFile).ReplaceLineEndings("\n");
        var line = System.Text.RegularExpressions.Regex.Match(text,
            $@"^- \*\*{System.Text.RegularExpressions.Regex.Escape(term.Trim())}\*\*[^\n]*$",
            System.Text.RegularExpressions.RegexOptions.Multiline | System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if (!line.Success)
        {
            throw new VaultConflictException(Glossary.Note);
        }

        var to = NewPath(sharedFolder, Glossary.Note);
        var known = File.Exists(to) && Glossary.Parse(File.ReadAllText(to)).Any(t => t.Term.Equals(term.Trim(), StringComparison.CurrentCultureIgnoreCase));
        if (!known)
        {
            if (!File.Exists(to))
            {
                File.WriteAllText(to, Glossary.Template.Replace("\n", Environment.NewLine));
            }

            VaultWriter.AppendItem(to, Glossary.Section, line.Value);
        }

        VaultWriter.ReplaceBlock(projectFile, line.Value, "");
        return !known;
    }

    public static bool SameFolder(string a, string b) =>
        !string.IsNullOrWhiteSpace(a) && !string.IsNullOrWhiteSpace(b)
        && string.Equals(Path.GetFullPath(a).TrimEnd('/', '\\'), Path.GetFullPath(b).TrimEnd('/', '\\'),
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
}
