using System.IO.Compression;
using System.Text;

namespace Buddy.Core;

/// <summary>What a backup holds: the files written and the folders they came from.</summary>
public sealed record BackupResult(int Files, long Bytes, IReadOnlyList<string> Sources);

/// <summary>
/// A backup of the buddy's data in one zip: the data folder (settings, saved conversations, chat history, mentor
/// state, router corrections, source votes, drafts, AI changes, custom prompts) under "dati/", and the mentor's journal
/// under "diario/" when it is set and not inside the data folder. Left out: the trackers' tokens (secrets), the Whisper
/// models (hundreds of MB, downloaded again), the embeddings cache (rebuilt by itself), logs and lock files.
/// The project vaults are not copied: they are Obsidian folders the user already keeps (and syncs) on their own.
/// To restore, the "dati" folder goes back to the data folder with the buddy closed.
/// </summary>
public static class Backup
{
    /// <summary>Names (files or folders) at the top of the data folder that never go in a backup.</summary>
    public static readonly string[] Excluded =
    [
        "models", "logs", "embeddings.json", "instance.lock", "jira-token", "azure-devops-token", "icon.png",
    ];

    /// <summary>"buddy-backup-2026-12-03.zip".</summary>
    public static string FileName(DateTime now) => $"buddy-backup-{now:yyyy-MM-dd}.zip";

    /// <summary>Writes the zip at <paramref name="zipPath"/> (replaced when it exists).</summary>
    public static BackupResult Create(string dataFolder, string? journalFolder, string zipPath, DateTimeOffset? now = null)
    {
        var temp = zipPath + ".tmp";
        var files = 0;
        long bytes = 0;
        var sources = new List<string>();
        using (var zip = ZipFile.Open(temp, ZipArchiveMode.Create))
        {
            if (Directory.Exists(dataFolder))
            {
                sources.Add(dataFolder);
                foreach (var file in Files(dataFolder, top: Excluded))
                {
                    Add(zip, file, "dati/" + Relative(dataFolder, file), ref files, ref bytes);
                }
            }

            if (!string.IsNullOrWhiteSpace(journalFolder) && Directory.Exists(journalFolder)
                && !Inside(journalFolder, dataFolder))
            {
                sources.Add(journalFolder);
                foreach (var file in Files(journalFolder, top: [".obsidian", ".trash"]))
                {
                    Add(zip, file, "diario/" + Relative(journalFolder, file), ref files, ref bytes);
                }
            }

            var readme = zip.CreateEntry("LEGGIMI.txt");
            using var writer = new StreamWriter(readme.Open(), new UTF8Encoding(false));
            writer.Write($"""
                Backup di Buddy del {(now ?? DateTimeOffset.Now):yyyy-MM-dd HH:mm}: {files} file.

                dati/    la cartella dati di Buddy ({dataFolder}): impostazioni, conversazioni, memoria, stato del mentore.
                diario/  il diario del mentore ({(string.IsNullOrWhiteSpace(journalFolder) ? "non impostato" : journalFolder)}), se fuori dalla cartella dati.

                Non ci sono: i token di Jira e Azure DevOps (vanno reinseriti), i modelli Whisper (si riscaricano),
                la cache della ricerca (si ricostruisce), i log. I vault dei progetti restano nelle loro cartelle Obsidian.

                Per ripristinare: chiudi Buddy, copia il contenuto di dati/ nella cartella dati
                (Linux ~/.config/Buddy, Windows %APPDATA%\Buddy) e il diario nella sua cartella, poi riavvia.
                """);
        }

        File.Move(temp, zipPath, overwrite: true);
        return new BackupResult(files, bytes, sources);
    }

    private static void Add(ZipArchive zip, string file, string name, ref int files, ref long bytes)
    {
        try
        {
            // Read shared: the buddy may be writing the chat history or the state while the backup runs.
            using var source = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
            entry.LastWriteTime = File.GetLastWriteTime(file);
            using var target = entry.Open();
            source.CopyTo(target);
            files++;
            bytes += source.Length;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // a file that cannot be read (locked, gone meanwhile) is skipped: the rest is still worth saving
        }
    }

    private static IEnumerable<string> Files(string folder, string[] top)
    {
        foreach (var entry in Directory.EnumerateFileSystemEntries(folder))
        {
            var name = Path.GetFileName(entry);
            if (top.Contains(name, StringComparer.OrdinalIgnoreCase) || name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (File.Exists(entry))
            {
                yield return entry;
            }
            else if (Directory.Exists(entry))
            {
                foreach (var file in Directory.EnumerateFiles(entry, "*", SearchOption.AllDirectories))
                {
                    yield return file;
                }
            }
        }
    }

    private static string Relative(string root, string file) => Path.GetRelativePath(root, file).Replace('\\', '/');

    private static bool Inside(string path, string folder) =>
        Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar)
            .StartsWith(Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar), StringComparison.Ordinal);
}
