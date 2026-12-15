namespace Buddy.Core.Vault;

/// <summary>
/// The notes about people and about the user (episodes, profile, diary, people's cards, what colleagues said, call
/// transcripts): personal data that must not end up in a commit or a shared folder. Lists them for the commit check
/// and says where they sit when that place is risky.
/// </summary>
public static class PrivateNotes
{
    /// <summary>
    /// Paths that are never committed, matched like the "File da non committare" lines (the end of the path, "*" a
    /// wildcard): always on, on top of the user's list.
    /// </summary>
    public static readonly IReadOnlyList<string> CommitRules =
    [
        Episodes.FileName, "Profilo.md", "Pillole.md", "Andamento.md", People.Note + ".md", People.PrivateNote + ".md", Said.FileName,
        CallTranscripts.Folder + "/*", "Diario/*", "Risultati.md", "Colloqui/*",
    ];

    /// <summary>Folder names of the sync clients that copy files to a cloud others may reach (company tenants, shared drives).</summary>
    private static readonly string[] SyncedFolders = ["OneDrive", "Dropbox", "Google Drive", "GoogleDrive", "iCloudDrive", "iCloud Drive", "Box"];

    /// <summary>
    /// What is risky about where the private notes are, one line each (empty when nothing is): the episodes in the
    /// project vault for lack of a journal, the vault or the journal inside the repository, a synced folder.
    /// </summary>
    public static IReadOnlyList<string> Warnings(BuddySettings settings, string? repoRoot)
    {
        var warnings = new List<string>();
        var journal = settings.Mentor.JournalPath;
        var hasJournal = !string.IsNullOrWhiteSpace(journal);
        if (!hasJournal && File.Exists(Episodes.PathFor(settings)))
        {
            warnings.Add($"{Episodes.FileName} è nella cartella del progetto perché non c'è una cartella del diario: "
                         + "impostala in Impostazioni → Mentore e spostaci il file, così resta tuo.");
        }

        if (!string.IsNullOrWhiteSpace(repoRoot))
        {
            foreach (var (name, folder) in new[] { ("Il vault del progetto", settings.ProjectPath), ("La cartella del diario", journal) })
            {
                if (!string.IsNullOrWhiteSpace(folder) && IsInside(folder, repoRoot))
                {
                    warnings.Add($"{name} è dentro il repository ({repoRoot}): Persone, Episodi e Registro finirebbero in un commit. "
                                 + "Spostalo fuori, o almeno mettilo nel .gitignore.");
                }
            }
        }

        if (hasJournal && SyncFolder(journal) is { } sync)
        {
            warnings.Add($"La cartella del diario è sincronizzata con {sync}: va bene se è il tuo spazio personale, "
                         + "non se è condiviso con l'azienda o con altri.");
        }

        return warnings;
    }

    /// <summary>True when <paramref name="path"/> is <paramref name="folder"/> or under it.</summary>
    public static bool IsInside(string path, string folder)
    {
        try
        {
            var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            var child = Path.GetFullPath(path).TrimEnd('/', '\\') + Path.DirectorySeparatorChar;
            var parent = Path.GetFullPath(folder).TrimEnd('/', '\\') + Path.DirectorySeparatorChar;
            return child.StartsWith(parent, comparison);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    /// <summary>The sync client whose folder holds <paramref name="path"/> ("OneDrive"), or null.</summary>
    public static string? SyncFolder(string path)
    {
        var parts = path.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        return parts.Select(p => SyncedFolders.FirstOrDefault(s => p.Equals(s, StringComparison.OrdinalIgnoreCase)
                                                                    || p.StartsWith(s + " - ", StringComparison.OrdinalIgnoreCase)))
            .FirstOrDefault(s => s is not null);
    }
}
