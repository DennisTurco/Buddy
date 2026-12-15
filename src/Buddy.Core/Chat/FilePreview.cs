using System.IO.Compression;
using System.Text;
using System.Xml.Linq;

namespace Buddy.Core.Chat;

/// <summary>
/// A vault file that is not a note, as markdown to read in place: code and text (SQL, JSON, scripts, logs…) in a code
/// block with its language, CSV as a table, Word with its headings, lists, bold and tables, OpenDocument and PDF as
/// their text. Null when it is not something to read (binary, too big, unreadable).
/// </summary>
public static class FilePreview
{
    /// <summary>Above this the file is shown cut, with a note.</summary>
    public const int MaxChars = 120_000;

    private static readonly Dictionary<string, string> CodeLanguages = new(StringComparer.OrdinalIgnoreCase)
    {
        [".sql"] = "sql", [".json"] = "json", [".xml"] = "xml", [".config"] = "xml", [".csproj"] = "xml", [".sqlproj"] = "xml", [".vbproj"] = "xml",
        [".cs"] = "csharp", [".vb"] = "vb", [".ts"] = "typescript", [".js"] = "javascript", [".html"] = "html", [".htm"] = "html", [".css"] = "css",
        [".scss"] = "scss", [".less"] = "less", [".yml"] = "yaml", [".yaml"] = "yaml", [".ps1"] = "powershell", [".psm1"] = "powershell",
        [".sh"] = "bash", [".bat"] = "bat", [".cmd"] = "bat", [".py"] = "python", [".java"] = "java", [".kt"] = "kotlin", [".go"] = "go",
        [".rs"] = "rust", [".php"] = "php", [".rb"] = "ruby", [".ini"] = "ini", [".toml"] = "toml", [".cshtml"] = "html", [".razor"] = "html",
        [".aspx"] = "html", [".ascx"] = "html", [".graphql"] = "graphql", [".proto"] = "protobuf", [".dockerfile"] = "dockerfile",
        [".txt"] = "", [".log"] = "", [".env"] = "", [".gitignore"] = "", [".http"] = "http",
    };

    /// <summary>The file as markdown, or null when there is nothing to read in it.</summary>
    public static string? Markdown(string path)
    {
        try
        {
            var extension = Path.GetExtension(path).ToLowerInvariant();
            return extension switch
            {
                ".docx" => Docx(path),
                ".odt" or ".pdf" => DocumentText.Read(path) is { Length: > 0 } text ? Paragraphs(text) : null,
                ".csv" or ".tsv" => ReadText(path) is { } csv ? Table(csv) : null,
                _ when CodeLanguages.TryGetValue(extension, out var language) => (language == "json" && new FileInfo(path).Length < 4_000_000 ? File.ReadAllText(path) : ReadText(path)) is { } code ? Code(code, language) : null,
                _ => LooksLikeText(path) && ReadText(path) is { } other ? Code(other, "") : null,
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Xml.XmlException)
        {
            return null;
        }
    }

    private static string? ReadText(string path)
    {
        if (new FileInfo(path).Length > MaxChars * 4L)
        {
            using var reader = new StreamReader(path, detectEncodingFromByteOrderMarks: true);
            var buffer = new char[MaxChars];
            var read = reader.ReadBlock(buffer, 0, buffer.Length);
            return new string(buffer, 0, read) + "\n[…il file continua: aprilo per vederlo tutto]";
        }

        var text = File.ReadAllText(path);
        return text.Length > MaxChars ? text[..MaxChars] + "\n[…il file continua: aprilo per vederlo tutto]" : text;
    }

    /// <summary>An unknown extension is text when its first bytes hold no NUL and it is not huge.</summary>
    private static bool LooksLikeText(string path)
    {
        var info = new FileInfo(path);
        if (info.Length == 0 || info.Length > 2_000_000)
        {
            return false;
        }

        using var stream = File.OpenRead(path);
        var head = new byte[Math.Min(8192, (int)info.Length)];
        var read = stream.Read(head, 0, head.Length);
        return !head.AsSpan(0, read).Contains((byte)0);
    }

    /// <summary>Lines of code shown: past these the page gets slow to draw (each token is coloured).</summary>
    public const int MaxCodeLines = 300;

    /// <summary>A longer line is cut: one huge line (minified JSON, a long query) would hang the text layout.</summary>
    public const int MaxLineChars = 300;

    internal static string Code(string text, string language)
    {
        if (language == "json")
        {
            text = Indented(text);
        }

        var lines = text.Replace("\r\n", "\n").TrimEnd().Split('\n');
        var cut = lines.Length > MaxCodeLines;
        var shown = lines.Take(MaxCodeLines).Select(l => l.Length > MaxLineChars ? l[..MaxLineChars] + " …" : l);
        var body = string.Join("\n", shown);
        var fence = body.Contains("```", StringComparison.Ordinal) ? "~~~~" : "```";
        var note = cut ? $"\n\n*…mostrate le prime {MaxCodeLines} righe di {lines.Length}: apri il file per vederlo tutto.*" : "";
        return $"{fence}{language}\n{body}\n{fence}{note}";
    }

    /// <summary>JSON written on few lines (exported dashboards) laid out one value per line, to be readable.</summary>
    private static string Indented(string json)
    {
        if (json.Count(c => c == '\n') > json.Length / 200)
        {
            return json;
        }

        try
        {
            using var document = System.Text.Json.JsonDocument.Parse(json);
            return System.Text.Json.JsonSerializer.Serialize(document.RootElement,
                new System.Text.Json.JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        }
        catch (System.Text.Json.JsonException)
        {
            return json;
        }
    }

    private static string Paragraphs(string text) =>
        string.Join("\n\n", text.Replace("\r\n", "\n").Split('\n').Select(l => l.TrimEnd()).Where(l => l.Trim().Length > 0));

    /// <summary>CSV or TSV as a markdown table (the separator guessed from the first line), the first 200 rows.</summary>
    internal static string Table(string text)
    {
        var lines = text.Replace("\r\n", "\n").Split('\n').Where(l => l.Trim().Length > 0).ToList();
        if (lines.Count == 0)
        {
            return "";
        }

        var first = lines[0];
        var separator = new[] { '\t', ';', ',', '|' }.MaxBy(c => first.Count(x => x == c));
        string[] Cells(string line) => SplitCsv(line, separator).Select(c => c.Replace("|", "\\|").Trim()).ToArray();
        var header = Cells(first);
        var table = new StringBuilder();
        table.Append("| " + string.Join(" | ", header) + " |\n");
        table.Append("|" + string.Concat(header.Select(_ => "---|")) + "\n");
        foreach (var line in lines.Skip(1).Take(200))
        {
            var cells = Cells(line);
            table.Append("| " + string.Join(" | ", cells.Concat(Enumerable.Repeat("", Math.Max(0, header.Length - cells.Length))).Take(Math.Max(header.Length, cells.Length))) + " |\n");
        }

        if (lines.Count > 201)
        {
            table.Append($"\n*…altre {lines.Count - 201} righe: apri il file per vederle tutte.*\n");
        }

        return table.ToString().TrimEnd();
    }

    /// <summary>One CSV line in its cells, quotes ("a;b") kept together.</summary>
    private static IEnumerable<string> SplitCsv(string line, char separator)
    {
        var cell = new StringBuilder();
        var quoted = false;
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (c == '"')
            {
                if (quoted && i + 1 < line.Length && line[i + 1] == '"')
                {
                    cell.Append('"');
                    i++;
                }
                else
                {
                    quoted = !quoted;
                }
            }
            else if (c == separator && !quoted)
            {
                yield return cell.ToString();
                cell.Clear();
            }
            else
            {
                cell.Append(c);
            }
        }

        yield return cell.ToString();
    }

    /// <summary>Word as markdown: headings, bullet and numbered lists, bold and italic, tables, in document order.</summary>
    internal static string? Docx(string path)
    {
        using var zip = ZipFile.OpenRead(path);
        if (zip.GetEntry("word/document.xml") is not { } entry)
        {
            return null;
        }

        XDocument xml;
        using (var stream = entry.Open())
        {
            xml = XDocument.Load(stream);
        }

        XNamespace w = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
        var body = xml.Root?.Element(w + "body");
        if (body is null)
        {
            return null;
        }

        string Runs(XElement paragraph)
        {
            var text = new StringBuilder();
            foreach (var run in paragraph.Descendants(w + "r"))
            {
                var part = new StringBuilder();
                foreach (var node in run.Elements())
                {
                    if (node.Name == w + "t")
                    {
                        part.Append(node.Value);
                    }
                    else if (node.Name == w + "tab")
                    {
                        part.Append(' ');
                    }
                    else if (node.Name == w + "br")
                    {
                        part.Append("  \n");
                    }
                }

                var value = part.ToString();
                if (value.Trim().Length == 0)
                {
                    text.Append(value);
                    continue;
                }

                var props = run.Element(w + "rPr");
                bool On(string name) => props?.Element(w + name) is { } e && e.Attribute(w + "val")?.Value is null or "1" or "true" or "on";
                var (lead, core, trail) = (value[..(value.Length - value.TrimStart().Length)], value.Trim(), value[value.TrimEnd().Length..]);
                var marked = On("b") ? $"**{core}**" : core;
                marked = On("i") ? $"*{marked}*" : marked;
                text.Append(lead).Append(marked).Append(trail);
            }

            return text.ToString().Replace("****", "");
        }

        string Paragraph(XElement paragraph)
        {
            var text = Runs(paragraph).Trim();
            if (text.Length == 0)
            {
                return "";
            }

            var pPr = paragraph.Element(w + "pPr");
            var style = pPr?.Element(w + "pStyle")?.Attribute(w + "val")?.Value ?? "";
            if (System.Text.RegularExpressions.Regex.Match(style, @"(?:Heading|Titolo)\s*(\d)", System.Text.RegularExpressions.RegexOptions.IgnoreCase) is { Success: true } heading)
            {
                return new string('#', Math.Clamp(int.Parse(heading.Groups[1].Value), 1, 6)) + " " + text.Replace("**", "");
            }

            if (style.Equals("Title", StringComparison.OrdinalIgnoreCase) || style.Equals("Titolo", StringComparison.OrdinalIgnoreCase))
            {
                return "# " + text.Replace("**", "");
            }

            if (pPr?.Element(w + "numPr") is { } numbering)
            {
                var level = int.TryParse(numbering.Element(w + "ilvl")?.Attribute(w + "val")?.Value, out var l) ? l : 0;
                return new string(' ', level * 2) + "- " + text;
            }

            return text;
        }

        var blocks = new List<string>();
        foreach (var element in body.Elements())
        {
            if (element.Name == w + "p")
            {
                var paragraph = Paragraph(element);
                if (paragraph.Length > 0)
                {
                    // List items stay together; everything else is its own paragraph.
                    if (paragraph.TrimStart().StartsWith("- ", StringComparison.Ordinal) && blocks.Count > 0 && blocks[^1].TrimStart().StartsWith("- ", StringComparison.Ordinal))
                    {
                        blocks[^1] += "\n" + paragraph;
                    }
                    else
                    {
                        blocks.Add(paragraph);
                    }
                }
            }
            else if (element.Name == w + "tbl")
            {
                var rows = element.Elements(w + "tr")
                    .Select(r => r.Elements(w + "tc").Select(c => string.Join(" ", c.Elements(w + "p").Select(Runs).Where(t => t.Trim().Length > 0))
                        .Replace("|", "\\|").Replace("  \n", " ").Trim()).ToList())
                    .Where(r => r.Count > 0).ToList();
                if (rows.Count > 0)
                {
                    var columns = rows.Max(r => r.Count);
                    string Row(List<string> cells) => "| " + string.Join(" | ", cells.Concat(Enumerable.Repeat("", columns - cells.Count))) + " |";
                    blocks.Add(string.Join("\n", new[] { Row(rows[0]), "|" + string.Concat(Enumerable.Repeat("---|", columns)) }.Concat(rows.Skip(1).Select(Row))));
                }
            }
        }

        var markdown = string.Join("\n\n", blocks);
        return markdown.Length > MaxChars ? markdown[..MaxChars] + "\n\n*…il documento continua: aprilo per vederlo tutto.*" : markdown;
    }
}
