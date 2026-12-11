using System.ComponentModel;
using System.Globalization;
using System.Text.RegularExpressions;
using Avalonia.Media;
using Buddy.Core.Vault;

namespace Buddy.App.Project;

/// <summary>
/// Obsidian's [[Note]], [[Folder/Note|alias]], ![[image.png]], callouts and comments in plain markdown: links use the
/// "note:" scheme, which the project window opens in its notes view.
/// </summary>
public static partial class NoteLinks
{
    public const string Scheme = "note:";

    /// <summary>A task of the board: "task:NUSR-12" opens it (see <see cref="LinkTasks"/>).</summary>
    public const string TaskScheme = "task:";

    /// <summary>
    /// The board's task IDs written in the text (NUSR-2368, T-020) become links that open the task, so an ID stands out
    /// from the words around it and leads somewhere. Only <paramref name="ids"/> (the tasks on the board) are linked,
    /// and never inside `code`, an existing link or a heading.
    /// </summary>
    public static string LinkTasks(string markdown, IReadOnlySet<string> ids)
    {
        if (ids.Count == 0)
        {
            return markdown;
        }

        return string.Join('\n', markdown.Split('\n').Select(line => line.TrimStart().StartsWith('#') ? line
            : Protected().Replace(line, m => m.Groups["id"].Success && ids.Contains(m.Value) ? $"[{m.Value}]({TaskScheme}{m.Value})" : m.Value)));
    }

    /// <summary>The ID of a "task:" link; null for any other.</summary>
    public static string? TaskTarget(string link) =>
        link.StartsWith(TaskScheme, StringComparison.OrdinalIgnoreCase) && link[TaskScheme.Length..] is { Length: > 0 } id ? Uri.UnescapeDataString(id) : null;

    /// <summary>Code spans and links (kept as they are) or a task ID (group "id").</summary>
    [GeneratedRegex(@"`[^`\n]*`|!?\[[^\]\n]*\]\([^)\n]*\)|\[\[[^\]\n]*\]\]|<[^>\n]+>|(?<id>\b[A-Z][A-Z0-9]{0,9}-\d+\b)")]
    private static partial Regex Protected();

    private static readonly string[] ImageExtensions = [".png", ".jpg", ".jpeg", ".gif", ".webp", ".bmp", ".svg"];

    /// <param name="folder">The note's folder: relative images (![alt](image.png)) are read from there.</param>
    /// <param name="root">The project folder, searched for ![[image.png]] embeds that are not next to the note.</param>
    public static string ToMarkdown(string text, string? folder = null, string? root = null)
    {
        text = HtmlComment().Replace(text, "");

        // The viewer has no idea where the note is: give relative images an absolute file:// address.
        if (folder is not null)
        {
            text = MarkdownImage().Replace(text, m =>
            {
                var path = m.Groups["path"].Value.Trim('<', '>');
                return path.Contains(':') || ImagePath(Uri.UnescapeDataString(path), folder, null) is not { } full
                    ? m.Value
                    : $"![{m.Groups["alt"].Value}]({new Uri(full).AbsoluteUri})";
            });
        }

        // Callout header "> [!warning] Credenziali" → "> ⚠️ **Credenziali**".
        text = Callout().Replace(text, m =>
        {
            var icon = m.Groups["type"].Value.ToLowerInvariant() switch
            {
                "warning" or "caution" or "attention" => "⚠️",
                "tip" or "hint" => "💡",
                "example" => "📎",
                "danger" or "error" or "bug" => "⛔",
                "question" or "help" or "faq" => "❓",
                "success" or "check" or "done" => "✅",
                _ => "ℹ️",
            };
            var title = m.Groups["title"].Value.Trim();
            return $"{m.Groups["quote"].Value}{icon} **{(title.Length > 0 ? title : m.Groups["type"].Value)}**";
        });

        return WikiLink().Replace(text, m =>
        {
            var target = m.Groups["target"].Value.Trim();
            var name = Path.GetFileName(target.Replace('\\', '/'));
            if (m.Groups["embed"].Success)
            {
                return ImageExtensions.Contains(Path.GetExtension(name).ToLowerInvariant()) && ImagePath(target, folder, root) is { } full
                    ? $"![{name}]({new Uri(full).AbsoluteUri})"
                    : $"🖼 {name}";
            }

            var label = m.Groups["alias"].Success ? m.Groups["alias"].Value.Trim() : name;
            return $"[{label.Replace("[", "").Replace("]", "")}]({Scheme}{Uri.EscapeDataString(target)})";
        });
    }

    /// <summary>The note title a "note:" link points to, or null for any other link.</summary>
    public static string? Target(string link) =>
        link.StartsWith(Scheme, StringComparison.OrdinalIgnoreCase)
            ? Path.GetFileName(Uri.UnescapeDataString(link[Scheme.Length..]).Replace('\\', '/'))
            : null;

    /// <summary>
    /// The image file for a reference: next to the note, then (like Obsidian's shortest-path embeds) from the project
    /// folder, then anywhere under it by file name. Null when it does not exist.
    /// </summary>
    private static string? ImagePath(string reference, string? folder, string? root)
    {
        reference = reference.Replace('\\', '/').TrimStart('/');
        foreach (var baseFolder in new[] { folder, root })
        {
            if (baseFolder is not null && Path.GetFullPath(Path.Combine(baseFolder, reference)) is var full && File.Exists(full))
            {
                return full;
            }
        }

        if (root is null || !Directory.Exists(root))
        {
            return null;
        }

        try
        {
            return Directory.EnumerateFiles(root, Path.GetFileName(reference), SearchOption.AllDirectories).FirstOrDefault();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    [GeneratedRegex(@"!\[(?<alt>[^\]]*)\]\((?<path><[^>]+>|[^)\s]+)(?:\s+""[^""]*"")?\)")]
    private static partial Regex MarkdownImage();

    [GeneratedRegex(@"<!--.*?-->", RegexOptions.Singleline)]
    private static partial Regex HtmlComment();

    [GeneratedRegex(@"^(?<quote>>\s*)\[!(?<type>\w+)\][+-]?(?<title>[^\n]*)$", RegexOptions.Multiline)]
    private static partial Regex Callout();

    [GeneratedRegex(@"(?<embed>!)?\[\[(?<target>[^\]|#]+)(?:#[^\]|]*)?(?:\|(?<alias>[^\]]+))?\]\]")]
    private static partial Regex WikiLink();
}
