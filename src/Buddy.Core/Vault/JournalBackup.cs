using System.IO.Compression;

namespace Buddy.Core.Vault;

/// <summary>
/// /backup: the journal folder (diary, profile, pills, episodes, the private people's notes) and, without a journal,
/// the episodes in the project, in one zip under &lt;data&gt;/backups. These notes live outside the shared vault, so
/// nothing else keeps a copy of them. Only the latest <see cref="Kept"/> zips stay.
/// </summary>
public static class JournalBackup
{
    public const int Kept = 10;

    /// <summary>&lt;data&gt;/backups.</summary>
    public static string DefaultFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Buddy", "backups");

    /// <summary>Writes the zip («diario-2026-12-10-1430.zip»); returns its path and how many files went in (0: nothing written).</summary>
    public static (string Zip, int Files) Create(BuddySettings settings, string folder, DateTime now)
    {
        var sources = new List<(string File, string Entry)>();
        var journal = settings.Mentor.JournalPath;
        if (!string.IsNullOrWhiteSpace(journal) && Directory.Exists(journal))
        {
            sources.AddRange(Directory.EnumerateFiles(journal, "*", SearchOption.AllDirectories)
                .Where(f => !Path.GetFileName(f).StartsWith('.'))
                .Select(f => (f, Path.Combine("diario", Path.GetRelativePath(journal, f)).Replace('\\', '/'))));
        }

        var episodes = Episodes.PathFor(settings);
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (File.Exists(episodes) && !sources.Any(s => string.Equals(Path.GetFullPath(s.File), Path.GetFullPath(episodes), comparison)))
        {
            sources.Add((episodes, Episodes.FileName));
        }

        if (sources.Count == 0)
        {
            return ("", 0);
        }

        Directory.CreateDirectory(folder);
        var zip = Path.Combine(folder, $"diario-{now:yyyy-MM-dd-HHmm}.zip");
        var temporary = zip + ".tmp";
        using (var archive = ZipFile.Open(temporary, ZipArchiveMode.Create))
        {
            foreach (var (file, entry) in sources)
            {
                archive.CreateEntryFromFile(file, entry, CompressionLevel.Optimal);
            }
        }

        File.Move(temporary, zip, overwrite: true);
        foreach (var old in Directory.EnumerateFiles(folder, "diario-*.zip").Order(StringComparer.Ordinal).SkipLast(Kept))
        {
            File.Delete(old);
        }

        return (zip, sources.Count);
    }
}
