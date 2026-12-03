using System.Text.Json;
using Buddy.Core.Chat;
using Buddy.Core.Context;
using Buddy.Core.Vault;
using Microsoft.Extensions.Options;

namespace Buddy.Core.Tests;

/// <summary>The search behind /cerca and the local model's context: words, meaning, fusion, boosts, more sources.</summary>
public class HybridSearchTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 3, 10, 0, 0, TimeSpan.Zero);

    private string _root = "";

    [SetUp]
    public void SetUp() => _root = Directory.CreateTempSubdirectory("buddy-search-").FullName;

    [TearDown]
    public void TearDown() => Directory.Delete(_root, recursive: true);

    /// <summary>An embedding model that is not there (Ollama off).</summary>
    private static Task<IReadOnlyList<float[]>> NoModel(string model, IReadOnlyList<string> texts, CancellationToken cancellationToken) =>
        throw new HttpRequestException("Ollama non risponde");

    /// <summary>"Meaning" as two topics: data retention and login, with synonyms the words alone would miss.</summary>
    private static Task<IReadOnlyList<float[]>> Embed(string model, IReadOnlyList<string> texts, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<float[]>>(texts.Select(t => new[]
        {
            t.Contains("retention", StringComparison.OrdinalIgnoreCase) || t.Contains("conservazione", StringComparison.OrdinalIgnoreCase) ? 1f : 0f,
            t.Contains("login", StringComparison.OrdinalIgnoreCase) || t.Contains("accesso", StringComparison.OrdinalIgnoreCase) ? 1f : 0f,
            0.05f,
        }).ToList());

    private (SemanticIndex Index, VaultIndex Vault) Index(BuddySettings settings,
        Func<string, IReadOnlyList<string>, CancellationToken, Task<IReadOnlyList<float[]>>>? embed = null)
    {
        var options = Options.Create(settings);
        var vault = new VaultIndex(options);
        return (new SemanticIndex(vault, options, embed ?? NoModel) { CacheFile = null, Now = () => Now }, vault);
    }

    private string Vault(params (string Name, string Text)[] notes)
    {
        var path = Path.Combine(_root, "vault");
        Directory.CreateDirectory(path);
        foreach (var (name, text) in notes)
        {
            File.WriteAllText(Path.Combine(path, name), text);
            File.SetLastWriteTimeUtc(Path.Combine(path, name), Now.UtcDateTime.AddDays(-200)); // old: no recency boost
        }

        return path;
    }

    [Test]
    public void Words_match_without_accents_by_stem_and_by_the_parts_of_ids_and_names()
    {
        Assert.That(KeywordRanker.Terms("Le migrazioni del TaskExecutor per NUSR-2367"),
            Is.SupersetOf(new[] { "migrazion", "taskexecutor", "task", "executor", "nusr-2367", "2367" }));
        Assert.That(KeywordRanker.Terms("perché è così"), Is.Empty, "stop words and short words are not searched");
        Assert.That(KeywordRanker.Terms("Migrazione").Single(), Is.EqualTo(KeywordRanker.Terms("migrazioni").Single()));
        Assert.That(KeywordRanker.Terms("città").Single(), Is.EqualTo("citta"));
    }

    [Test]
    public void Rare_words_and_headings_rank_first_and_one_generic_word_is_not_enough()
    {
        var pieces = new List<(string, string)>
        {
            ("Note", "Il codice del progetto è in C#, il codice dei test pure."),
            ("Deploy", "Il deploy del TaskExecutor passa da Octopus, il codice va in staging prima."),
            ("TaskExecutor", "Gira ogni notte e si riavvia da solo."),
        };

        var ranked = KeywordRanker.Rank(pieces, "come riavvio il TaskExecutor");
        Assert.That(ranked.Select(r => r.Index).First(), Is.EqualTo(2), "the heading counts double");
        Assert.That(KeywordRanker.Rank(pieces, "codice dello staging di Octopus").Select(r => r.Index), Is.EqualTo(new[] { 1 }),
            "the piece with only the generic word does not cover half of the question");
    }

    [Test]
    public async Task Without_the_embedding_model_the_words_still_find_the_notes()
    {
        var vault = Vault(("Decisioni.md", "# Decisioni\n\n## NUSR-2367\n\nIl TaskExecutor si riavvia dal portale di Octopus, mai a mano.\n\n## Altro\n\nNiente da dire su questo argomento per ora, davvero.\n"));
        var (index, notes) = Index(new BuddySettings { ProjectPath = vault });
        using var _ = notes;

        var hits = await index.SearchAsync("riavvio del TaskExecutor");
        Assert.That(hits, Has.Count.EqualTo(1));
        Assert.That(hits[0].Heading, Is.EqualTo("NUSR-2367"));
        Assert.That(hits[0].Kind, Is.EqualTo(SearchSourceKind.Vault));
        Assert.That(hits[0].Link, Does.StartWith("obsidian://"));
        Assert.That(await index.SearchAsync("2367", onlyIfReady: true), Is.Not.Empty, "an id by its number, also before any indexing");
    }

    [Test]
    public async Task A_piece_found_by_words_and_by_meaning_beats_one_found_only_by_meaning()
    {
        var vault = Vault(("Dati.md", "# Dati\n\n## Retention\n\nLa conservazione dei reclami dura cinque anni, poi si anonimizza tutto.\n\n"
                                      + "## Archivio\n\nLa retention dei documenti scansionati è gestita dal fornitore esterno.\n"));
        var (index, notes) = Index(new BuddySettings { ProjectPath = vault }, Embed);
        using var _ = notes;

        var hits = await index.SearchAsync("quanto dura la conservazione dei reclami?");
        Assert.That(hits.Select(h => h.Heading), Is.EqualTo(new[] { "Retention", "Archivio" }), "both by meaning, the first also by words");
        Assert.That(hits[0].Score, Is.GreaterThan(hits[1].Score));
    }

    [Test]
    public async Task Nothing_close_enough_in_meaning_and_no_words_in_common_finds_nothing()
    {
        var vault = Vault(("Dati.md", "# Dati\n\n## Retention\n\nLa conservazione dei reclami dura cinque anni, poi si anonimizza tutto.\n"));
        var (index, notes) = Index(new BuddySettings { ProjectPath = vault }, Embed);
        using var _ = notes;

        Assert.That(await index.SearchAsync("come faccio il login?"), Is.Empty);
    }

    [Test]
    public void Recent_notes_the_task_in_progress_and_votes_move_a_piece_a_little()
    {
        var none = new Dictionary<string, double>();
        var old = SemanticIndex.Boost(SearchSourceKind.Vault, "A.md", "testo", Now.AddDays(-365), Now, null, none);
        var fresh = SemanticIndex.Boost(SearchSourceKind.Vault, "A.md", "testo", Now, Now, null, none);
        var task = SemanticIndex.Boost(SearchSourceKind.Vault, "A.md", "riguarda NUSR-1 e basta", Now.AddDays(-365), Now, "NUSR-1", none);
        var voted = SemanticIndex.Boost(SearchSourceKind.Vault, "A.md", "testo", Now.AddDays(-365), Now, null,
            new Dictionary<string, double> { ["vault:A.md"] = 1.2 });

        Assert.That(old, Is.EqualTo(1).Within(0.001));
        Assert.That(fresh, Is.EqualTo(1.2).Within(0.001));
        Assert.That(task, Is.EqualTo(1.3).Within(0.001));
        Assert.That(voted, Is.EqualTo(1.2).Within(0.001));
    }

    [Test]
    public void Votes_are_capped_and_fade_with_time()
    {
        var votes = Enumerable.Range(0, 10).Select(_ => new SourceVote(Now, "q", ["vault:A.md"], 1))
            .Append(new SourceVote(Now.AddDays(-SourceFeedback.HalfLifeDays), "q", ["vault:B.md"], -1))
            .ToList();

        var factors = SourceFeedback.Factors(votes, Now);
        Assert.That(factors["vault:A.md"], Is.EqualTo(1 + SourceFeedback.MaxEffect).Within(0.001), "ten 👍 do not push past the cap");
        Assert.That(factors["vault:B.md"], Is.EqualTo(1 - (SourceFeedback.PerVote / 2)).Within(0.001), "a 👎 two months old counts half");
    }

    [Test]
    public async Task A_vote_down_lets_the_other_note_come_first()
    {
        var vault = Vault(("A.md", "# A\n\n## Octopus\n\nIl deploy passa da Octopus, con il rilascio del venerdì.\n"),
            ("B.md", "# B\n\n## Octopus\n\nIl deploy passa da Octopus, con il rilascio del venerdì sera.\n"));
        var feedback = new SourceFeedback(Path.Combine(_root, "feedback.jsonl"));
        var (index, notes) = Index(new BuddySettings { ProjectPath = vault });
        using var _ = notes;
        index.Feedback = feedback;

        var first = (await index.SearchAsync("deploy Octopus")).First().RelativePath;
        Assert.That(feedback.Record("deploy?", [SearchSources.Key(SearchSourceKind.Vault, first)], -1, Now), Is.True);
        Assert.That((await index.SearchAsync("deploy Octopus")).First().RelativePath, Is.Not.EqualTo(first));
        Assert.That(feedback.Votes().Single().Question, Is.EqualTo("deploy?"));
    }

    [Test]
    public async Task Shared_notes_the_journal_and_saved_conversations_are_searched_with_their_label_and_link()
    {
        var vault = Vault(("Nota.md", "# Nota\n\nNiente di interessante qui dentro, solo una nota vuota del progetto.\n"));
        var shared = Path.Combine(_root, "comune");
        var journal = Path.Combine(_root, "diario");
        var conversations = Path.Combine(_root, "conversations");
        Directory.CreateDirectory(shared);
        Directory.CreateDirectory(journal);
        File.WriteAllText(Path.Combine(shared, "Code review.md"), "# Code review\n\nNelle review chiedo sempre i test di regressione prima del merge.\n");
        File.WriteAllText(Path.Combine(journal, "Profilo.md"), "# Profilo\n\n## Obiettivi\n\nImparare bene il profiling con dotTrace entro marzo.\n");
        var archive = new ConversationArchive(conversations);
        archive.Save("20261201-101010-000", [new ChatEntry(Speaker.User, "come si fa il profiling con dotTrace?"),
            new ChatEntry(Speaker.Claude, "Si apre dotTrace, si sceglie il processo e si registra uno snapshot timeline.")], null);
        archive.SetAiTitle("20261201-101010-000", "Profiling");

        var settings = new BuddySettings { ProjectPath = vault, SharedNotesPath = shared };
        settings.Mentor.JournalPath = journal;
        var (index, notes) = Index(settings);
        using var _ = notes;
        index.ConversationsFolder = conversations;

        var hits = await index.SearchAsync("profiling dotTrace", max: 5);
        Assert.That(hits.Select(h => h.Kind), Is.EquivalentTo(new[] { SearchSourceKind.Journal, SearchSourceKind.Conversation }));
        var talk = hits.Single(h => h.Kind == SearchSourceKind.Conversation);
        Assert.That(talk.Title, Does.StartWith("conversazione del ").And.EndWith("· Profiling"));
        Assert.That(talk.Link, Is.EqualTo("buddy:riapri/20261201-101010-000"));
        Assert.That(talk.Text, Does.Contain("Io: come si fa").And.Contain("Claude: Si apre dotTrace"));
        Assert.That(hits.Single(h => h.Kind == SearchSourceKind.Journal).Title, Is.EqualTo("diario · Profilo"));

        var review = (await index.SearchAsync("test di regressione nelle review")).First();
        Assert.That(review.Kind, Is.EqualTo(SearchSourceKind.Shared));
        Assert.That(review.Title, Is.EqualTo("comune · Code review"));
        Assert.That(review.Key, Is.EqualTo("shared:Code review.md"));
    }

    [Test]
    public async Task A_journal_kept_inside_the_vault_is_not_read_twice()
    {
        var vault = Vault(("Nota.md", "# Nota\n\nIl rilascio di Octopus si fa il venerdì mattina presto.\n"));
        var settings = new BuddySettings { ProjectPath = vault };
        settings.Mentor.JournalPath = vault;
        var (index, notes) = Index(settings);
        using var _ = notes;

        Assert.That((await index.SearchAsync("rilascio Octopus")).Select(h => h.Kind), Is.EqualTo(new[] { SearchSourceKind.Vault }));
    }

    [Test]
    public void The_context_lists_the_hits_with_their_own_links_and_keys_for_the_votes()
    {
        var vault = Vault(("Nota.md", "# Nota\n"));
        var options = Options.Create(new BuddySettings { ProjectPath = vault });
        using var notes = new VaultIndex(options);
        var builder = new ContextBuilder(notes, options, TimeProvider.System);
        var hit = new SemanticHit("20261201-101010-000", "conversazione del 1 dic · Profiling", "Io: profiling?", 1)
        {
            Kind = SearchSourceKind.Conversation,
            Link = "buddy:riapri/20261201-101010-000",
            SourceTitle = "conversazione del 1 dic · Profiling",
        };

        var built = builder.Build("profiling?", related: [hit]);
        Assert.That(built.SourcesMarkdown(), Is.EqualTo("Fonti: [conversazione del 1 dic · Profiling](buddy:riapri/20261201-101010-000)"));
        Assert.That(built.VotableKeys(), Is.EqualTo(new[] { "conversation:20261201-101010-000" }));
        Assert.That(JsonSerializer.Serialize(built.Sources), Does.Contain("conversation:"));
    }
}
