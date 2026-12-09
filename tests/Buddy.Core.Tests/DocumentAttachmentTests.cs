using System.IO.Compression;
using Buddy.Core.Chat;
using Buddy.Core.Llm;
using Microsoft.Extensions.Options;

namespace Buddy.Core.Tests;

public class DocumentAttachmentTests
{
    private string _root = "";

    [SetUp]
    public void SetUp() => _root = Directory.CreateTempSubdirectory("buddy-docs-").FullName;

    [TearDown]
    public void TearDown() => Directory.Delete(_root, recursive: true);

    private const string Prose = """
        # Requisiti del portale clienti

        Il portale deve permettere ai clienti di vedere le proprie fatture degli ultimi due anni.
        Abbiamo deciso con il commerciale che l'accesso avviene solo con SPID o CIE, niente password.
        Resta da capire chi approva le richieste di rimborso sopra i mille euro.
        La prima versione va in produzione entro la fine di marzo.
        """;

    private const string Log = """
        2026-12-08 10:15:02 INFO  Avvio servizio
        2026-12-08 10:15:03 ERROR Connessione al database fallita
        System.InvalidOperationException: timeout
           at Data.Repository.Open() in Repository.cs:line 42
           at Program.Main()
        """;

    [Test]
    public void Prose_and_logs_are_told_apart()
    {
        Assert.That(DocumentText.LooksLikeProse(Prose), Is.True);
        Assert.That(DocumentText.LooksLikeProse(Log), Is.False);
        Assert.That(DocumentText.LooksLikeProse("public class Foo {\n    private int x;\n    return x;\n}"), Is.False);
        Assert.That(DocumentText.IsDocument("note.md", Log), Is.True, "a document's extension wins");
    }

    [Test]
    public void A_word_document_is_read_with_its_headings()
    {
        var path = Path.Combine(_root, "spec.docx");
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
        using (var writer = new StreamWriter(zip.CreateEntry("word/document.xml").Open()))
        {
            writer.Write("""
                <w:document xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main"><w:body>
                <w:p><w:pPr><w:pStyle w:val="Heading1"/></w:pPr><w:r><w:t>Portale</w:t></w:r></w:p>
                <w:p><w:r><w:t xml:space="preserve">Accesso solo con </w:t></w:r><w:r><w:t>SPID.</w:t></w:r></w:p>
                </w:body></w:document>
                """);
        }

        Assert.That(DocumentText.Read(path), Is.EqualTo("# Portale\nAccesso solo con SPID.").Using<string>((a, b) =>
            string.Compare(a.ReplaceLineEndings("\n"), b, StringComparison.Ordinal)));

        var attachment = Attachment.FromFiles([path], maxChars: 1000);
        Assert.That(attachment.ToPromptText(1000), Does.Contain("Accesso solo con SPID."));
        Assert.That(attachment.IsDocument, Is.True);
    }

    [Test]
    public void A_damaged_document_is_listed_by_path_for_claude_to_open()
    {
        var path = Path.Combine(_root, "rotto.docx");
        File.WriteAllText(path, "non è uno zip");

        var attachment = Attachment.FromFiles([path], maxChars: 1000);

        Assert.That(attachment.InlinedFiles, Is.Empty);
        Assert.That(attachment.ToPromptText(1000), Does.Contain(path).And.Contain("aprilo tu"));
    }

    [Test]
    public void Long_documents_go_to_claude_by_path_and_long_logs_stay_inlined()
    {
        var doc = Path.Combine(_root, "analisi.md");
        var log = Path.Combine(_root, "server.log");
        File.WriteAllText(doc, string.Concat(Enumerable.Repeat(Prose, 20)));
        File.WriteAllText(log, string.Concat(Enumerable.Repeat(Log, 20)));

        var forClaude = Attachment.FromFiles([doc, log], maxChars: 100_000).ForClaude(aboveChars: 1000);

        Assert.That(forClaude.InlinedFiles.Select(f => f.Path), Is.EqualTo(new[] { log }));
        Assert.That(forClaude.ToPromptText(100_000), Does.Contain("analisi.md non è qui sotto"));

        var shortDoc = Attachment.FromFiles([doc], maxChars: 100_000).ForClaude(aboveChars: 1_000_000);
        Assert.That(shortDoc.InlinedFiles, Has.Count.EqualTo(1), "a short document is still pasted");
    }

    [Test]
    public async Task Documents_are_condensed_with_their_own_prompt()
    {
        var systems = new List<string>();
        Task<string> Complete(IReadOnlyList<LlmMessage> messages, bool json, CancellationToken token)
        {
            systems.Add(messages[0].Content);
            return Task.FromResult("# Portale\n- accesso solo SPID o CIE\n- in produzione entro marzo");
        }

        var ai = new LocalAi(Complete, Options.Create(new BuddySettings { LocalAi = { CondenseAboveChars = 100 } }));
        var text = string.Concat(Enumerable.Repeat(Prose, 10));

        await ai.CondenseAsync(text, document: true);
        await ai.CondenseAsync(text, document: false);

        Assert.That(systems[0], Does.Contain("documento"));
        Assert.That(systems[1], Does.Contain("log"));
    }
}
