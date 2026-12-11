using System.Globalization;
using System.Text.RegularExpressions;

namespace Buddy.Core.Vault;

/// <summary>Renaming and deleting a single note from Buddy.</summary>
public static class NoteFiles
{
    /// <summary>
    /// Renames a note: the file, its first heading when it repeated the old title, and the links to it in the
    /// project's notes. Returns the new path relative to the project.
    /// </summary>
    public static string Rename(string projectPath, string relativePath, string newTitle)
    {
        var from = Path.Combine(projectPath, relativePath);
        var oldTitle = Path.GetFileNameWithoutExtension(from);
        newTitle = string.Concat(newTitle.Trim().Split(Path.GetInvalidFileNameChars())).Trim().TrimEnd('.');
        if (newTitle.Length == 0)
        {
            throw new IOException("Il titolo è vuoto o contiene solo caratteri non validi.");
        }

        if (!File.Exists(from))
        {
            throw new IOException($"La nota «{oldTitle}» non esiste più.");
        }

        var to = Path.Combine(Path.GetDirectoryName(from)!, newTitle + ".md");
        if (string.Equals(from, to, StringComparison.Ordinal))
        {
            return relativePath;
        }

        if (File.Exists(to) && !string.Equals(from, to, StringComparison.OrdinalIgnoreCase))
        {
            throw new IOException($"Esiste già una nota «{newTitle}» in questa cartella.");
        }

        var text = File.ReadAllText(from);
        var heading = new Regex($@"^#\s+{Regex.Escape(oldTitle)}\s*$", RegexOptions.Multiline);
        File.Move(from, to);
        if (heading.IsMatch(text))
        {
            VaultWriter.WriteAtomic(to, heading.Replace(text, $"# {newTitle}", 1));
        }

        foreach (var file in Directory.EnumerateFiles(projectPath, "*.md", SearchOption.AllDirectories))
        {
            VaultWriter.ReplaceLink(file, oldTitle, newTitle);
        }

        return Path.GetRelativePath(projectPath, to);
    }

    /// <summary>Moves a note to the vault's trash; returns where.</summary>
    public static string Delete(string projectPath, string relativePath)
    {
        var path = Path.Combine(projectPath, relativePath);
        if (!File.Exists(path))
        {
            throw new IOException($"La nota «{Path.GetFileNameWithoutExtension(path)}» non esiste più.");
        }

        return VaultTrash.Move(projectPath, path);
    }

    /// <summary>The flow's own notes (To-Do, Scheda progetto…): Buddy and Claude rely on them, so they cannot be renamed or deleted here.</summary>
    public static bool IsFlowNote(string relativePath) =>
        FlowTemplate.ProjectNotes.Contains(Path.GetFileName(relativePath), StringComparer.OrdinalIgnoreCase);
}
