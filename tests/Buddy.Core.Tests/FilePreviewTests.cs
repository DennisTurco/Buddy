using System.IO.Compression;
using Buddy.Core.Chat;

namespace Buddy.Core.Tests;

/// <summary>The files of the vault that are not notes, read in place: code, CSV, Word.</summary>
public class FilePreviewTests
{
    private string _root = "";

    [SetUp]
    public void SetUp() => _root = Directory.CreateTempSubdirectory("buddy-preview-").FullName;

    [TearDown]
    public void TearDown() => Directory.Delete(_root, recursive: true);

    private string Write(string name, string text)
    {
        var path = Path.Combine(_root, name);
        File.WriteAllText(path, text);
        return path;
    }

    [Test]
    public void Code_is_a_code_block_with_its_language_and_unknown_binaries_are_not_shown()
    {
        Assert.That(FilePreview.Markdown(Write("query.sql", "SELECT * FROM Utenti\nWHERE Id = 1;\n")),
            Is.EqualTo("```sql\nSELECT * FROM Utenti\nWHERE Id = 1;\n```"));
        Assert.That(FilePreview.Markdown(Write("note.cfg", "chiave = ```valore```")), Does.StartWith("~~~~\n"), "a fence inside the text");

        var binary = Path.Combine(_root, "dati.bin");
        File.WriteAllBytes(binary, [1, 0, 2, 0]);
        Assert.That(FilePreview.Markdown(binary), Is.Null);
    }

    [Test]
    public void A_big_file_is_shown_cut_and_a_one_line_json_laid_out()
    {
        var json = FilePreview.Markdown(Write("dashboard.json", "{\"title\":\"Stato\",\"panels\":[" + string.Join(",", Enumerable.Range(1, 3000).Select(i => $"{{\"id\":{i}}}")) + "]}"));
        var lines = json!.Split('\n');
        Assert.That(lines[1], Is.EqualTo("{"));
        Assert.That(lines[2], Does.Contain("\"title\": \"Stato\""));
        Assert.That(lines.Length, Is.LessThan(FilePreview.MaxCodeLines + 10));
        Assert.That(json, Does.Contain("apri il file per vederlo tutto"));

        var sql = FilePreview.Markdown(Write("lunga.sql", "SELECT " + new string('x', 5000)))!;
        Assert.That(sql.Split('\n')[1].Length, Is.LessThanOrEqualTo(FilePreview.MaxLineChars + 2), "one huge line would hang the layout");
    }

    [Test]
    public void A_csv_becomes_a_table()
    {
        var table = FilePreview.Markdown(Write("export.csv", "Nome;Città\n\"Rossi; Mario\";Roma\nBianchi\n"));
        Assert.That(table, Is.EqualTo("| Nome | Città |\n|---|---|\n| Rossi; Mario | Roma |\n| Bianchi |  |"));
    }

    [Test]
    public void A_word_document_keeps_headings_lists_bold_and_tables()
    {
        const string w = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
        var document = $"""
            <w:document xmlns:w="{w}"><w:body>
              <w:p><w:pPr><w:pStyle w:val="Heading1"/></w:pPr><w:r><w:t>Analisi</w:t></w:r></w:p>
              <w:p><w:r><w:t xml:space="preserve">Il login </w:t></w:r><w:r><w:rPr><w:b/></w:rPr><w:t>non</w:t></w:r><w:r><w:t xml:space="preserve"> funziona.</w:t></w:r></w:p>
              <w:p><w:pPr><w:numPr><w:ilvl w:val="0"/></w:numPr></w:pPr><w:r><w:t>primo</w:t></w:r></w:p>
              <w:p><w:pPr><w:numPr><w:ilvl w:val="1"/></w:numPr></w:pPr><w:r><w:t>sotto</w:t></w:r></w:p>
              <w:tbl>
                <w:tr><w:tc><w:p><w:r><w:t>Caso</w:t></w:r></w:p></w:tc><w:tc><w:p><w:r><w:t>Esito</w:t></w:r></w:p></w:tc></w:tr>
                <w:tr><w:tc><w:p><w:r><w:t>A</w:t></w:r></w:p></w:tc><w:tc><w:p><w:r><w:t>ok</w:t></w:r></w:p></w:tc></w:tr>
              </w:tbl>
            </w:body></w:document>
            """;
        var path = Path.Combine(_root, "Analisi.docx");
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
        using (var writer = new StreamWriter(zip.CreateEntry("word/document.xml").Open()))
        {
            writer.Write(document);
        }

        Assert.That(FilePreview.Markdown(path), Is.EqualTo(
            "# Analisi\n\nIl login **non** funziona.\n\n- primo\n  - sotto\n\n| Caso | Esito |\n|---|---|\n| A | ok |"));
    }
}
