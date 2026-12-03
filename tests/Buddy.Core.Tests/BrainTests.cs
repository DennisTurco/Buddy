using Buddy.Core.Context;
using Buddy.Core.Llm;
using Buddy.Core.Vault;
using Microsoft.Extensions.Options;

namespace Buddy.Core.Tests;

/// <summary>
/// The local "brain": how well the search finds the right note (recall@3 on a small fixed vault), the router's rules,
/// examples and corrections, the check of what a local answer cites, the context window and the memory proposals.
/// </summary>
public class BrainTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 3, 10, 0, 0, TimeSpan.Zero);

    private string _root = "";

    [SetUp]
    public void SetUp() => _root = Directory.CreateTempSubdirectory("buddy-brain-").FullName;

    [TearDown]
    public void TearDown() => Directory.Delete(_root, recursive: true);

    // ---- Search quality ---------------------------------------------------------------------------------------

    /// <summary>A small project vault: each question below has one note that answers it.</summary>
    private static readonly (string Name, string Text)[] Notes =
    [
        ("Decisioni.md", "# Decisioni\n\n## Retention dei log\n\nI log applicativi si tengono 90 giorni, poi si cancellano: lo chiede il GDPR.\n\n## Database\n\nUsiamo PostgreSQL 16 e non SQL Server, per i costi di licenza.\n"),
        ("Glossario.md", "# Glossario\n\n## SLA\n\nService Level Agreement: tempo massimo di risposta ai ticket P1, 4 ore lavorative.\n\n## Octopus\n\nIl server di rilascio che porta le build in staging e in produzione.\n"),
        ("Persone.md", "# Persone\n\n## Chiara Bianchi\n\nSi occupa di: permessi del database e accessi in produzione.\n\n## Marco Rossi\n\nSi occupa di: frontend Angular e design system.\n"),
        ("To-Do.md", "# To-Do\n\n## Task\n\n- [ ] NUSR-2700 · Report reclami mensile in PDF, assegnato a Marco\n- [ ] NUSR-2711 · Login con SSO aziendale (Azure AD)\n"),
        ("Stato attuale.md", "# Stato attuale\n\n## Rilascio\n\nIl rilascio 4.2 è previsto per il 15 dicembre; manca il collaudo del modulo pagamenti.\n"),
        ("Mappa codice.md", "# Mappa codice\n\n## Pagamenti\n\nIl modulo pagamenti è in src/Payments, con l'integrazione Stripe in StripeGateway.cs.\n\n## Notifiche\n\nLe email partono da NotificationService con i template Razor.\n"),
        ("Configurazione.md", "# Configurazione\n\n## Ambiente locale\n\nPer avviare in locale serve docker compose up e la variabile ASPNETCORE_ENVIRONMENT=Development.\n"),
        ("Riunioni.md", "# Riunioni\n\n## 2026-11-20 retrospettiva\n\nTroppi bug in produzione sul modulo notifiche: più test di integrazione.\n"),
    ];

    private static readonly (string Question, string Expected)[] Questions =
    [
        ("quanto teniamo i log?", "Decisioni.md"),
        ("che database usiamo e perché?", "Decisioni.md"),
        ("cosa vuol dire SLA?", "Glossario.md"),
        ("cos'è Octopus?", "Glossario.md"),
        ("chi gestisce i permessi del database?", "Persone.md"),
        ("chi lavora sul frontend?", "Persone.md"),
        ("chi ha il report reclami?", "To-Do.md"),
        ("a che punto è il login SSO?", "To-Do.md"),
        ("quando esce il rilascio 4.2?", "Stato attuale.md"),
        ("dove sta l'integrazione con Stripe?", "Mappa codice.md"),
        ("come avvio il progetto in locale?", "Configurazione.md"),
        ("cosa è emerso nella retrospettiva sulle notifiche?", "Riunioni.md"),
    ];

    /// <summary>Recall@3: share of the questions whose note is among the first three pieces found.</summary>
    [Test]
    public async Task The_search_finds_the_right_note_in_the_first_three()
    {
        var path = Path.Combine(_root, "vault");
        Directory.CreateDirectory(path);
        foreach (var (name, text) in Notes)
        {
            File.WriteAllText(Path.Combine(path, name), text);
        }

        var options = Options.Create(new BuddySettings { ProjectPath = path, LocalAi = { SemanticSearch = false } });
        var index = new SemanticIndex(new VaultIndex(options), options, (_, _, _) => throw new HttpRequestException("off")) { CacheFile = null, Now = () => Now };

        var missed = new List<string>();
        foreach (var (question, expected) in Questions)
        {
            var hits = await index.SearchAsync(question, max: 3);
            if (!hits.Any(h => h.RelativePath == expected))
            {
                missed.Add($"{question} → {string.Join(", ", hits.Select(h => h.RelativePath))}");
            }
        }

        var recall = 1.0 - ((double)missed.Count / Questions.Length);
        TestContext.Out.WriteLine($"recall@3 (solo parole) = {recall:P0}");
        Assert.That(recall, Is.GreaterThanOrEqualTo(0.8), "Mancate:\n" + string.Join('\n', missed));
    }

    [Test]
    public async Task One_note_does_not_fill_all_the_results()
    {
        var path = Path.Combine(_root, "vault");
        Directory.CreateDirectory(path);
        File.WriteAllText(Path.Combine(path, "Log.md"),
            "# Log\n\n## Uno\n\nIl rilascio in staging passa da Octopus, la prima volta.\n\n## Due\n\nIl rilascio in staging passa da Octopus, la seconda volta.\n\n"
            + "## Tre\n\nIl rilascio in staging passa da Octopus, la terza volta.\n");
        File.WriteAllText(Path.Combine(path, "Altro.md"), "# Altro\n\n## Rilascio\n\nIl rilascio passa sempre da staging prima della produzione.\n");
        var options = Options.Create(new BuddySettings { ProjectPath = path, LocalAi = { SemanticSearch = false } });
        var index = new SemanticIndex(new VaultIndex(options), options, (_, _, _) => throw new HttpRequestException("off")) { CacheFile = null, Now = () => Now };

        var hits = await index.SearchAsync("rilascio staging", max: 3);

        Assert.That(hits.Count(h => h.RelativePath == "Log.md"), Is.EqualTo(SemanticIndex.MaxPerNote));
        Assert.That(hits.Select(h => h.RelativePath), Does.Contain("Altro.md"));
    }

    [Test]
    public void A_short_question_after_another_is_searched_with_it()
    {
        var history = new[] { LlmMessage.User("cosa abbiamo deciso sui log?"), LlmMessage.Assistant("Si tengono 90 giorni.") };

        Assert.That(LocalAssistant.FollowUpQuery("e chi l'ha deciso?", history), Is.EqualTo("cosa abbiamo deciso sui log? e chi l'ha deciso?"));
        Assert.That(LocalAssistant.FollowUpQuery("e chi l'ha deciso?", []), Is.Null);
        Assert.That(LocalAssistant.FollowUpQuery("spiegami per bene come funziona tutto il processo di rilascio del modulo pagamenti", history), Is.Null);
    }

    // ---- Router -----------------------------------------------------------------------------------------------

    [TestCase("segnami che domani devo sentire Chiara", RouteKind.Action, "appunto", "Domani devo sentire Chiara")]
    [TestCase("annota: comprare il cavo HDMI", RouteKind.Action, "appunto", "Comprare il cavo HDMI")]
    [TestCase("a che punto è NUSR-2700?", RouteKind.Action, "stato", "NUSR-2700")]
    [TestCase("cosa c'è da fare oggi?", RouteKind.Action, "oggi", "")]
    [TestCase("quali file ho modificato?", RouteKind.Action, "modifiche", "")]
    [TestCase("dove abbiamo scritto della retention dei dati?", RouteKind.Action, "cerca", "Retention dei dati")]
    [TestCase("perché fallisce?\n```\nSystem.NullReferenceException\n   at Foo.Bar()\n```", RouteKind.Claude, null, "")]
    public void Plain_messages_are_routed_by_rules_without_the_model(string message, RouteKind kind, string? action, string text)
    {
        var decision = RouteShortcuts.Match(message, @"\b[A-Z]{1,10}-\d+\b");

        Assert.That(decision, Is.Not.Null);
        Assert.That((decision!.Kind, decision.Action, decision.Text, decision.Source), Is.EqualTo((kind, action, text, RouteSource.Rule)));
    }

    [TestCase("chi si occupa dei permessi?")]
    [TestCase("ricordami cosa abbiamo deciso sui log")]
    [TestCase("come sta andando il progetto")]
    public void Unclear_messages_are_left_to_the_examples_and_the_model(string message) =>
        Assert.That(RouteShortcuts.Match(message), Is.Null);

    /// <summary>Two-topic "meaning": code work versus questions about people and notes.</summary>
    private static Task<IReadOnlyList<float[]>> Topics(string model, IReadOnlyList<string> texts, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<float[]>>(texts.Select(t =>
        {
            var code = new[] { "test", "codice", "bug", "rifattorizza", "debug", "campo", "build", "correggi", "analizza", "spiegami" }.Any(w => t.Contains(w, StringComparison.OrdinalIgnoreCase));
            return code ? new[] { 1f, 0f } : new[] { 0f, 1f };
        }).ToList());

    [Test]
    public async Task A_message_close_to_examples_that_agree_is_routed_in_no_time()
    {
        var memory = new RouteMemory(Topics, Options.Create(new BuddySettings()), file: null);

        var decision = await memory.ClassifyAsync("correggi il test del carrello");

        Assert.That(decision?.Kind, Is.EqualTo(RouteKind.Claude));
        Assert.That(decision?.Source, Is.EqualTo(RouteSource.Examples));
    }

    [Test]
    public async Task A_correction_is_kept_on_disk_and_wins_next_time()
    {
        var file = Path.Combine(_root, "routes.jsonl");
        var options = Options.Create(new BuddySettings());
        var memory = new RouteMemory(Topics, options, file);

        Assert.That(memory.Record("spiegami il glossario", RouteKind.Local), Is.True);

        var again = new RouteMemory(Topics, options, file);
        Assert.That(again.Learned.Single().Kind, Is.EqualTo(RouteKind.Local));
        Assert.That((await again.ClassifyAsync("Spiegami il glossario?"))?.Kind, Is.EqualTo(RouteKind.Local), "the same message: no embedding needed");
        Assert.That(again.Corrections(5), Does.Contain("spiegami il glossario").And.Contain("locale"));
    }

    [Test]
    public async Task Without_the_embedding_model_the_examples_decide_nothing()
    {
        var memory = new RouteMemory((_, _, _) => throw new HttpRequestException("off"), Options.Create(new BuddySettings()), file: null);

        Assert.That(await memory.ClassifyAsync("correggi il test"), Is.Null);
    }

    // ---- Grounding ----------------------------------------------------------------------------------------------

    [Test]
    public void Ids_dates_and_files_not_in_the_notes_are_pointed_out()
    {
        const string context = "Oggi: 2026-12-03\n- NUSR-2700 · Report reclami, scadenza 2026-12-15, in ReportService.cs";
        const string answer = "Il task NUSR-2700 scade il 15/12/2026 (vedi ReportService.cs); collegato a NUSR-9999 e a PdfExport.cs, dal 2026-11-01.";

        var unsupported = Grounding.Unsupported(answer, context, "a che punto è il report?", @"\b[A-Z]{1,10}-\d+\b");

        Assert.That(unsupported, Is.EquivalentTo(new[] { "NUSR-9999", "PdfExport.cs", "2026-11-01" }));
        Assert.That(Grounding.Warning(unsupported), Does.Contain("`NUSR-9999`"));
        Assert.That(Grounding.Warning([]), Is.Null);
    }

    // ---- Context window ------------------------------------------------------------------------------------------

    [Test]
    public void Long_texts_are_cut_in_pieces_at_line_ends()
    {
        var text = string.Join('\n', Enumerable.Range(1, 400).Select(i => $"riga {i:D3} del log con un po' di testo"));

        var pieces = LocalAi.Pieces(text, 2000);

        Assert.That(string.Concat(pieces), Is.EqualTo(text), "nothing lost or doubled");
        Assert.That(pieces, Has.All.Length.LessThanOrEqualTo(2000));
        Assert.That(pieces.SkipLast(1), Has.All.EndsWith("\n"), "cut at a line end");
    }

    [Test]
    public async Task A_very_long_attachment_is_condensed_in_pieces_keeping_the_end()
    {
        var calls = new List<string>();
        var settings = new BuddySettings { Ollama = { ContextTokens = 4096 } };
        var ai = new LocalAi((messages, _, _) =>
        {
            calls.Add(messages[^1].Content);
            return Task.FromResult("riassunto del pezzo con l'errore principale");
        }, Options.Create(settings));
        var text = string.Join('\n', Enumerable.Range(1, 6000).Select(i => $"riga {i} del log applicativo")) + "\nFATAL: connessione rifiutata";

        var condensed = await ai.CondenseAsync(text);

        Assert.That(calls, Has.Count.EqualTo(LocalAi.MaxCondensePieces));
        Assert.That(calls, Has.All.Length.LessThan(TokenBudget.Chars(4096, 0)), "each piece fits the window");
        Assert.That(calls[^1], Does.Contain("FATAL"), "the end, where errors are, is always read");
        Assert.That(condensed, Does.Contain("parti centrali non riassunte"));
    }

    // ---- Memory ------------------------------------------------------------------------------------------------

    [Test]
    public void A_proposal_the_vault_already_says_in_other_words_is_dropped()
    {
        const string known = "- 2026-11-02 · I log applicativi si conservano per 90 giorni, poi vengono cancellati.";
        const string answer = """
            {"elementi": [
              {"tipo": "appreso", "testo": "Conserviamo i log applicativi 90 giorni e poi li cancelliamo"},
              {"tipo": "appreso", "testo": "Il deploy in staging passa da Octopus ogni notte"}
            ]}
            """;

        var items = Memory.Parse(answer, [], known);

        Assert.That(items!.Select(i => i.Text), Is.EqualTo(new[] { "Il deploy in staging passa da Octopus ogni notte" }));
    }
}
