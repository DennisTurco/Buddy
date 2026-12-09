using System.ComponentModel;
using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace Buddy.Core.Chat;

/// <summary>
/// The text of the documents the user attaches: Word (.docx) and OpenDocument (.odt) read from their XML, PDF through
/// <c>pdftotext</c> (poppler) when it is installed. And a guess whether a text is prose (documentation, notes, a spec)
/// or a log, a stack trace, code: the two are summarized keeping different things.
/// </summary>
public static partial class DocumentText
{
    /// <summary>Extensions read as text by <see cref="Read"/>.</summary>
    public static readonly IReadOnlySet<string> Extensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".docx", ".odt", ".pdf" };

    /// <summary>Extensions that are documents to read, not logs or code, whatever their content.</summary>
    private static readonly HashSet<string> DocumentExtensions = new(StringComparer.OrdinalIgnoreCase) { ".md", ".docx", ".odt", ".pdf", ".rtf" };

    /// <summary>The text of a .docx, .odt or .pdf; null when it cannot be read (damaged, encrypted, pdftotext missing).</summary>
    public static string? Read(string path)
    {
        try
        {
            return Path.GetExtension(path).ToLowerInvariant() switch
            {
                ".docx" => FromZip(path, "word/document.xml", Docx),
                ".odt" => FromZip(path, "content.xml", Odt),
                ".pdf" => Pdf(path),
                _ => null,
            };
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or XmlException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// True for a document (documentation, notes, a spec): a document's extension, or a text whose lines are mostly
    /// sentences rather than log lines, stack frames or code.
    /// </summary>
    public static bool IsDocument(string? path, string text) =>
        (path is not null && DocumentExtensions.Contains(Path.GetExtension(path))) || LooksLikeProse(text);

    /// <summary>Share of technical lines (log, stack frame, code) above which a text is not prose.</summary>
    internal const double TechnicalShare = 0.25;

    /// <summary>True when most non-empty lines read as prose: few timestamps, stack frames, exceptions or code lines.</summary>
    public static bool LooksLikeProse(string text)
    {
        var lines = text.Split('\n').Select(l => l.TrimEnd()).Where(l => l.Trim().Length > 0).Take(2000).ToList();
        if (lines.Count == 0)
        {
            return false;
        }

        var technical = lines.Count(l => TechnicalLine().IsMatch(l));
        return technical < TechnicalShare * lines.Count;
    }

    [GeneratedRegex(@"^\s*(\[?\d{4}-\d\d-\d\d[ T]\d\d:|\[?\d\d:\d\d:\d\d)|^\s+at \S|^\s*File "".*"", line \d|Exception\b|Traceback|\b(ERROR|WARN|WARNING|FATAL|DEBUG|INFO)\b|[;{}]\s*$|^\s*(using|import|#include|public|private|def|function|var|let|const|return)\b")]
    private static partial Regex TechnicalLine();

    private static string? FromZip(string path, string entryName, Func<XDocument, string> read)
    {
        using var zip = ZipFile.OpenRead(path);
        if (zip.GetEntry(entryName) is not { } entry)
        {
            return null;
        }

        using var stream = entry.Open();
        var text = read(XDocument.Load(stream)).Trim();
        return text.Length > 0 ? text : null;
    }

    /// <summary>Word: one line per paragraph, headings as "#" lines, tabs and breaks kept.</summary>
    private static string Docx(XDocument xml)
    {
        XNamespace w = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
        var text = new StringBuilder();
        foreach (var paragraph in xml.Descendants(w + "p"))
        {
            var line = new StringBuilder();
            foreach (var node in paragraph.Descendants())
            {
                if (node.Name == w + "t")
                {
                    line.Append(node.Value);
                }
                else if (node.Name == w + "tab")
                {
                    line.Append('\t');
                }
                else if (node.Name == w + "br")
                {
                    line.Append('\n');
                }
            }

            var style = paragraph.Element(w + "pPr")?.Element(w + "pStyle")?.Attribute(w + "val")?.Value ?? "";
            var level = HeadingLevel().Match(style) is { Success: true } m ? int.Parse(m.Groups[1].Value) : 0;
            text.AppendLine(level > 0 && line.Length > 0 ? new string('#', Math.Min(level, 6)) + " " + line : line.ToString());
        }

        return text.ToString();
    }

    [GeneratedRegex(@"(?:Heading|Titolo)\s*(\d)", RegexOptions.IgnoreCase)]
    private static partial Regex HeadingLevel();

    /// <summary>OpenDocument: one line per paragraph or heading (headings as "#" lines).</summary>
    private static string Odt(XDocument xml)
    {
        XNamespace t = "urn:oasis:names:tc:opendocument:xmlns:text:1.0";
        var text = new StringBuilder();
        foreach (var block in xml.Descendants().Where(e => e.Name == t + "p" || e.Name == t + "h"))
        {
            if (block.Ancestors().Any(a => a.Name == t + "p" || a.Name == t + "h"))
            {
                continue; // a paragraph inside another (a note): its text is already in the outer one
            }

            var line = string.Concat(block.DescendantNodes().OfType<XText>().Select(n => n.Value));
            var level = block.Name == t + "h" && int.TryParse(block.Attribute(t + "outline-level")?.Value, out var l) ? l : 0;
            text.AppendLine(level > 0 ? new string('#', Math.Min(level, 6)) + " " + line : line);
        }

        return text.ToString();
    }

    /// <summary>PDF through pdftotext (poppler-utils on Linux; on Windows it comes with Git for Windows or poppler).</summary>
    private static string? Pdf(string path)
    {
        var start = new ProcessStartInfo("pdftotext")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
        };
        foreach (var argument in new[] { "-enc", "UTF-8", "-layout", path, "-" })
        {
            start.ArgumentList.Add(argument);
        }

        try
        {
            using var process = Process.Start(start);
            if (process is null)
            {
                return null;
            }

            var output = process.StandardOutput.ReadToEndAsync();
            _ = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(15_000))
            {
                process.Kill(entireProcessTree: true);
                return null;
            }

            var text = output.GetAwaiter().GetResult().Replace("\f", "\n").Trim();
            return process.ExitCode == 0 && text.Length > 0 ? text : null;
        }
        catch (Win32Exception)
        {
            return null; // pdftotext is not installed
        }
    }
}
