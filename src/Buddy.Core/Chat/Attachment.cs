using System.Text;

namespace Buddy.Core.Chat;

/// <summary>
/// Something the user hands to the buddy with a question: clipboard or dragged text, dropped files, images.
/// Text goes to both models; images only to Claude (the local model cannot see them).
/// </summary>
/// <param name="Text">Text pasted or dragged (not from a file).</param>
/// <param name="Files">Every file attached, by path (images included).</param>
/// <param name="Inlined">The files whose text is in the attachment, each with its text (cut to the limit).</param>
public sealed record Attachment(string Label, string? Text, IReadOnlyList<string> Files, IReadOnlyList<AttachedImage> Images,
    IReadOnlyList<InlinedFile>? Inlined = null)
{
    private static readonly HashSet<string> TextExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".log", ".md", ".json", ".xml", ".config", ".cs", ".vb", ".sql", ".ts", ".js", ".html", ".css", ".scss",
        ".less", ".yml", ".yaml", ".ps1", ".csproj", ".vbproj", ".sqlproj", ".aspx", ".ascx", ".cshtml", ".razor", ".csv",
    };

    private static readonly Dictionary<string, string> ImageTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        [".png"] = "image/png",
        [".jpg"] = "image/jpeg",
        [".jpeg"] = "image/jpeg",
        [".gif"] = "image/gif",
        [".webp"] = "image/webp",
    };

    public IReadOnlyList<InlinedFile> InlinedFiles => Inlined ?? [];

    /// <summary>All the text the attachment carries: the files' text, then what was pasted.</summary>
    public string? AllText
    {
        get
        {
            var parts = InlinedFiles.Select(f => $"--- {f.Path} ---\n{f.Text}").ToList();
            if (!string.IsNullOrEmpty(Text))
            {
                parts.Add(Text);
            }

            return parts.Count > 0 ? string.Join("\n\n", parts) : null;
        }
    }

    /// <summary>True when what it carries reads as documentation or notes, not a log, a stack trace or code.</summary>
    public bool IsDocument =>
        AllText is not null
        && InlinedFiles.All(f => DocumentText.IsDocument(f.Path, f.Text))
        && (string.IsNullOrEmpty(Text) || DocumentText.LooksLikeProse(Text));

    public static Attachment FromText(string text, string label = "testo") => new(label, text, [], []);

    /// <summary>
    /// Adds <paramref name="added"/> to what is already attached (pasting a second screenshot keeps the first):
    /// texts are joined, files and images listed together.
    /// </summary>
    public static Attachment Combine(Attachment? existing, Attachment added)
    {
        if (existing is null)
        {
            return added;
        }

        var text = string.Join("\n\n", new[] { existing.Text, added.Text }.Where(t => !string.IsNullOrEmpty(t)));
        var images = existing.Images.Concat(added.Images).ToList();
        var files = existing.Files.Concat(added.Files).Distinct().ToList();
        var inlined = existing.InlinedFiles.Concat(added.InlinedFiles).DistinctBy(f => f.Path).ToList();
        var label = images.Count > 1 && files.Count == 0 && text.Length == 0 ? $"{images.Count} immagini" : $"{existing.Label} + {added.Label}";
        return new Attachment(label, text.Length > 0 ? text : null, files, images, inlined);
    }

    public static Attachment FromImage(byte[] png, string label = "immagine") =>
        new(label, null, [], [new AttachedImage("image/png", Convert.ToBase64String(png))]);

    /// <summary>
    /// Reads dropped files: text files and documents (.docx, .odt, .pdf) are inlined up to <paramref name="maxChars"/>
    /// in all, images become image blocks, others are listed by path.
    /// </summary>
    public static Attachment FromFiles(IEnumerable<string> paths, int maxChars)
    {
        var files = new List<string>();
        var images = new List<AttachedImage>();
        var inlined = new List<InlinedFile>();
        var used = 0;

        foreach (var path in paths.Where(File.Exists))
        {
            files.Add(path);
            var extension = Path.GetExtension(path);
            if (ImageTypes.TryGetValue(extension, out var mediaType) && new FileInfo(path).Length < 5_000_000)
            {
                images.Add(new AttachedImage(mediaType, Convert.ToBase64String(File.ReadAllBytes(path))));
            }
            else if (used < maxChars && (TextExtensions.Contains(extension) ? File.ReadAllText(path)
                         : DocumentText.Extensions.Contains(extension) ? DocumentText.Read(path) : null) is { Length: > 0 } content)
            {
                var room = maxChars - used;
                var cut = content.Length > room;
                inlined.Add(new InlinedFile(path, cut ? content[..room] + "\n[…tagliato]" : content, content.Length, cut));
                used += Math.Min(content.Length, room);
            }
        }

        var label = files.Count == 1 ? Path.GetFileName(files[0]) : $"{files.Count} file";
        return new Attachment(label, null, files, images, inlined);
    }

    /// <summary>
    /// The attachment as Claude gets it: documents longer than <paramref name="aboveChars"/> are not pasted but left for
    /// Claude to open by path, whole and fresh (the local model's summary would lose what matters in them, and the cut
    /// to the limit the end of them).
    /// </summary>
    public Attachment ForClaude(int aboveChars)
    {
        var kept = InlinedFiles.Where(f => !(f.Length > aboveChars && DocumentText.IsDocument(f.Path, f.Text))).ToList();
        return kept.Count == InlinedFiles.Count ? this : this with { Inlined = kept };
    }

    /// <summary>Text for the prompt: inlined content plus the paths, so Claude can open the files itself.</summary>
    public string ToPromptText(int maxChars)
    {
        var sb = new StringBuilder();
        if (Files.Count > 0)
        {
            sb.AppendLine("File allegati:");
            foreach (var file in Files)
            {
                sb.AppendLine($"- {file}");
            }

            var toRead = Files.Where(f => !ImageTypes.ContainsKey(Path.GetExtension(f)) && InlinedFiles.All(i => i.Path != f)).ToList();
            if (toRead.Count > 0)
            {
                sb.AppendLine(toRead.Count == 1
                    ? $"Il contenuto di {Path.GetFileName(toRead[0])} non è qui sotto: aprilo tu se serve."
                    : $"Il contenuto di {string.Join(", ", toRead.Select(Path.GetFileName))} non è qui sotto: aprili tu se servono.");
            }
        }

        if (AllText is { Length: > 0 } text)
        {
            sb.AppendLine(text.Length > maxChars ? text[..maxChars] + "\n[…tagliato]" : text);
        }

        return sb.ToString().TrimEnd();
    }

    public string Preview
    {
        get
        {
            var parts = new List<string>();
            if (Images.Count > 0) parts.Add(Images.Count == 1 ? "1 immagine" : $"{Images.Count} immagini");
            if (Files.Count > 0) parts.Add(Files.Count == 1 ? Path.GetFileName(Files[0]) : $"{Files.Count} file");
            if (Files.Count == 0 && Text is { } t)
            {
                var line = t.ReplaceLineEndings(" ").Trim();
                parts.Add($"\"{(line.Length > 80 ? line[..80] + "…" : line)}\"");
            }

            return string.Join(" · ", parts);
        }
    }
}

/// <summary>A file whose text is in the attachment.</summary>
/// <param name="Text">Its text, cut to the attachment's limit (said at the end when cut).</param>
/// <param name="Length">Its whole length in characters.</param>
/// <param name="Cut">True when <paramref name="Text"/> is only the start of it.</param>
public sealed record InlinedFile(string Path, string Text, int Length, bool Cut);

public sealed record AttachedImage(string MediaType, string Base64);

/// <summary>
/// Files of the repository dropped on the chat become "@path" references (relative to the repo, with forward
/// slashes), which Claude Code reads by itself: nothing is pasted into the prompt and the file is read fresh.
/// </summary>
public static class FileReferences
{
    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase) { ".png", ".jpg", ".jpeg", ".gif", ".webp", ".bmp" };

    /// <summary>The references, or null when some file is outside every root or is an image (those are attached).</summary>
    public static IReadOnlyList<string>? ForRepo(IReadOnlyList<string> paths, IEnumerable<string?> roots)
    {
        var folders = roots.Where(r => !string.IsNullOrWhiteSpace(r) && Directory.Exists(r))
            .Select(r => Path.GetFullPath(r!).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar)
            .ToList();
        if (paths.Count == 0 || folders.Count == 0)
        {
            return null;
        }

        var references = new List<string>();
        foreach (var path in paths)
        {
            var full = Path.GetFullPath(path);
            var root = folders.FirstOrDefault(f => full.StartsWith(f, StringComparison.OrdinalIgnoreCase));
            if (root is null || ImageExtensions.Contains(Path.GetExtension(full)))
            {
                return null;
            }

            var relative = full[root.Length..].Replace('\\', '/');
            references.Add("@" + (relative.Contains(' ') ? $"\"{relative}\"" : relative));
        }

        return references;
    }
}
