using System.Globalization;
using System.Text.RegularExpressions;

namespace Buddy.Core.Vault;

/// <summary>
/// The user's own pages of the project window: each sub-folder of "Pagine/" in the project folder is a page, its notes
/// are the page's cards. Pages and notes are plain markdown in the vault, so Obsidian sees and edits them too.
/// </summary>
public static class CustomPages
{
    public const string Folder = "Pagine";

    /// <summary>The page names (sub-folders of Pagine/), alphabetical.</summary>
    public static IReadOnlyList<string> List(string projectPath)
    {
        var root = Path.Combine(projectPath, Folder);
        return Directory.Exists(root)
            ? Directory.EnumerateDirectories(root).Select(Path.GetFileName).OfType<string>()
                .Where(n => !n.StartsWith('.')).Order(StringComparer.CurrentCultureIgnoreCase).ToList()
            : [];
    }

    /// <summary>The notes of a page, newest first.</summary>
    public static IReadOnlyList<VaultNote> Notes(VaultIndex vault, string page)
    {
        var prefix = $"{Folder}/{page}/";
        return vault.Notes.Where(n => n.RelativePath.Replace('\\', '/').StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(n => Created(n) ?? DateOnly.MinValue)
            .ThenBy(n => n.Title, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    /// <summary>A new page: an empty folder under Pagine/. The name must be usable as a folder name.</summary>
    public static string CreatePage(string projectPath, string name)
    {
        name = Clean(name);
        if (name.Length == 0)
        {
            throw new IOException("Il nome della pagina è vuoto o contiene solo caratteri non validi.");
        }

        var path = Path.Combine(projectPath, Folder, name);
        if (Directory.Exists(path))
        {
            throw new IOException($"La pagina «{name}» esiste già.");
        }

        Directory.CreateDirectory(path);
        return name;
    }

    /// <summary>
    /// A note in a page, with the date it was written (and the task, when given) in the front matter; returns its path
    /// relative to the project. A note with the same title gets a number, never overwritten.
    /// </summary>
    public static string CreateNote(string projectPath, string page, string title, string markdown, string? taskId = null, DateOnly? today = null)
    {
        var name = Clean(title);
        if (name.Length == 0)
        {
            name = "Nota " + (today ?? DateOnly.FromDateTime(DateTime.Today)).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }

        var folder = Path.Combine(projectPath, Folder, page);
        Directory.CreateDirectory(folder);
        var file = Path.Combine(folder, name + ".md");
        for (var i = 2; File.Exists(file); i++)
        {
            file = Path.Combine(folder, $"{name} ({i}).md");
        }

        var date = (today ?? DateOnly.FromDateTime(DateTime.Today)).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var front = $"---\ncreated: {date}\n{(taskId is null ? "" : $"task: {taskId}\n")}---\n\n";
        File.WriteAllText(file, front + $"# {title.Trim()}\n\n{markdown.Trim()}\n".ReplaceLineEndings(Environment.NewLine));
        return Path.GetRelativePath(projectPath, file);
    }

    /// <summary>
    /// Renames a page (its folder). Links written with the folder ([[Pagine/Old/Nota]]) are updated in the project's
    /// notes; links by title alone keep working by themselves. Returns the new name.
    /// </summary>
    public static string RenamePage(string projectPath, string page, string newName)
    {
        newName = Clean(newName);
        var from = Path.Combine(projectPath, Folder, page);
        var to = Path.Combine(projectPath, Folder, newName);
        if (newName.Length == 0)
        {
            throw new IOException("Il nome della pagina è vuoto o contiene solo caratteri non validi.");
        }

        if (!Directory.Exists(from))
        {
            throw new IOException($"La pagina «{page}» non esiste più.");
        }

        if (string.Equals(page, newName, StringComparison.Ordinal))
        {
            return newName;
        }

        if (Directory.Exists(to) && !string.Equals(page, newName, StringComparison.OrdinalIgnoreCase))
        {
            throw new IOException($"La pagina «{newName}» esiste già.");
        }

        Directory.Move(from, to);
        var oldPrefix = $"{Folder}/{page}/";
        foreach (var file in Directory.EnumerateFiles(projectPath, "*.md", SearchOption.AllDirectories))
        {
            var text = File.ReadAllText(file);
            if (text.Contains(oldPrefix, StringComparison.Ordinal))
            {
                VaultWriter.WriteAtomic(file, text.Replace(oldPrefix, $"{Folder}/{newName}/", StringComparison.Ordinal));
            }
        }

        return newName;
    }

    /// <summary>Moves a page and its notes to the vault's trash (see <see cref="VaultTrash"/>); returns where.</summary>
    public static string DeletePage(string projectPath, string page)
    {
        var folder = Path.Combine(projectPath, Folder, page);
        if (!Directory.Exists(folder))
        {
            throw new IOException($"La pagina «{page}» non esiste più.");
        }

        return VaultTrash.Move(projectPath, folder);
    }

    /// <summary>"created: 2026-11-06" in the front matter, else null.</summary>
    public static DateOnly? Created(VaultNote note) =>
        Regex.Match(note.Content, @"^created:\s*(\d{4}-\d{2}-\d{2})", RegexOptions.Multiline) is { Success: true } m
        && DateOnly.TryParse(m.Groups[1].Value, CultureInfo.InvariantCulture, out var date) ? date : null;

    /// <summary>The text of a note without front matter and its first heading, for a card's preview.</summary>
    public static string Body(VaultNote note)
    {
        var text = Regex.Replace(note.Content, @"\A---[\s\S]*?\n---\s*\n", "");
        return Regex.Replace(text, @"\A\s*#\s+[^\n]*\n", "").Trim();
    }

    private static string Clean(string name) =>
        string.Concat(name.Trim().Split(Path.GetInvalidFileNameChars())).Trim().TrimEnd('.');
}
