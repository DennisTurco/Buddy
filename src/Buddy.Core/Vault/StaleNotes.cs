using System.Globalization;
using System.Text.Json;

namespace Buddy.Core.Vault;

/// <summary>A file of the vault not changed for a long time: a candidate to delete.</summary>
public sealed record StaleFile(string RelativePath, DateTime Modified, long Size)
{
    public string Name => Path.GetFileName(RelativePath);

    public string Folder => Path.GetDirectoryName(RelativePath) ?? "";
}

/// <summary>
/// The vault grows: the notes you wrote and the files Claude made that nobody touched for three months are offered
/// for deletion (to the vault's .trash, so it can be undone). What the project relies on is never offered: the flow's
/// notes, the call transcripts, the notes the buddy keeps (Decisioni, Rischi, Persone…), the templates and settings,
/// and files a note links or embeds. "Tienila" asks again three months later, remembered in Buddy's data folder.
/// </summary>
public static class StaleNotes
{
    /// <summary>Days without changes after which a file is offered, and after which a kept one is offered again.</summary>
    public const int Days = 90;

    /// <summary>Where the "keep until" days are kept (<c>stale-notes.json</c>); null: not kept (tests).</summary>
    public static string? Path { get; set; }

    private static readonly Lock Gate = new();

    /// <summary>Notes the buddy reads and writes by name: always kept, however old.</summary>
    private static readonly HashSet<string> KeptNotes = new(StringComparer.OrdinalIgnoreCase)
    {
        Decisions.Note, Glossary.Note, People.Note, People.PrivateNote, Said.Note, Risks.Note, PendingDecisions.Note, "Episodi",
        "Contesto", "Obiettivi", "Memoria", "Pillole", "Profilo", "Andamento", "Risultati",
    };

    /// <summary>Folders whose files are kept: transcripts, the flow's templates and skills, settings, attachments' own trash.</summary>
    private static readonly string[] KeptFolders = [CallTranscripts.Folder, "Modelli", "Skill", "Configurazione", "Test manuali", "Retro", "Diario", "Colloqui"];

    /// <summary>Never offered, whatever its age.</summary>
    public static bool IsKept(string relativePath)
    {
        var parts = relativePath.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0 || parts.Any(p => p.StartsWith('.')))
        {
            return true; // .obsidian, .trash, .git, .buddy-template.json…
        }

        if (KeptFolders.Any(f => parts.Take(parts.Length - 1).Any(p => p.Equals(f, StringComparison.OrdinalIgnoreCase))))
        {
            return true;
        }

        var name = parts[^1];
        var title = System.IO.Path.GetFileNameWithoutExtension(name);
        return NoteFiles.IsFlowNote(relativePath) || KeptNotes.Contains(title) || title.StartsWith("Obiettivi", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The files of the project not changed for <see cref="Days"/> days, not kept on purpose and not asked about again yet,
    /// oldest first. A file a note names (an image embedded, a PDF linked) is still in use and stays out.
    /// </summary>
    public static IReadOnlyList<StaleFile> Find(string projectPath, IEnumerable<VaultNote> notes, DateOnly today)
    {
        if (string.IsNullOrWhiteSpace(projectPath) || !Directory.Exists(projectPath))
        {
            return [];
        }

        var limit = today.AddDays(-Days).ToDateTime(TimeOnly.MinValue);
        var snoozed = Snoozed(projectPath);
        var texts = notes.Select(n => n.Content).ToList();
        var stale = new List<StaleFile>();
        foreach (var file in SafeFiles(projectPath))
        {
            var relative = System.IO.Path.GetRelativePath(projectPath, file);
            if (IsKept(relative))
            {
                continue;
            }

            var info = new FileInfo(file);
            if (info.LastWriteTime >= limit
                || snoozed.TryGetValue(relative.Replace('\\', '/'), out var until) && until > today)
            {
                continue;
            }

            if (!relative.EndsWith(".md", StringComparison.OrdinalIgnoreCase)
                && texts.Any(t => t.Contains(info.Name, StringComparison.OrdinalIgnoreCase)))
            {
                continue; // an attachment still used by a note
            }

            stale.Add(new StaleFile(relative, info.LastWriteTime, info.Length));
        }

        return stale.OrderBy(s => s.Modified).ToList();
    }

    /// <summary>Every file under the folder, skipping hidden folders and the ones that cannot be read.</summary>
    public static IEnumerable<string> SafeFiles(string folder)
    {
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.Hidden | FileAttributes.System };
        return Directory.EnumerateFiles(folder, "*", options)
            .Where(f => !System.IO.Path.GetRelativePath(folder, f).Replace('\\', '/').Split('/').Any(p => p.StartsWith('.')));
    }

    /// <summary>"Tienila": not asked about again for <see cref="Days"/> days.</summary>
    public static void Keep(string projectPath, string relativePath, DateOnly today)
    {
        if (Path is not { } path)
        {
            return;
        }

        lock (Gate)
        {
            var data = Load(path);
            if (!data.TryGetValue(projectPath, out var files))
            {
                data[projectPath] = files = [];
            }

            files[relativePath.Replace('\\', '/')] = today.AddDays(Days).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            try
            {
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
                File.WriteAllText(path, JsonSerializer.Serialize(data));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Asked again next time: harmless.
            }
        }
    }

    private static Dictionary<string, DateOnly> Snoozed(string projectPath)
    {
        if (Path is not { } path)
        {
            return [];
        }

        lock (Gate)
        {
            return Load(path).TryGetValue(projectPath, out var files)
                ? files.Select(f => (f.Key, Day: DateOnly.TryParseExact(f.Value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : (DateOnly?)null))
                    .Where(f => f.Day is not null).ToDictionary(f => f.Key, f => f.Day!.Value, StringComparer.OrdinalIgnoreCase)
                : [];
        }
    }

    private static Dictionary<string, Dictionary<string, string>> Load(string path)
    {
        try
        {
            return File.Exists(path) ? JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, string>>>(File.ReadAllText(path)) ?? [] : [];
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return [];
        }
    }
}
