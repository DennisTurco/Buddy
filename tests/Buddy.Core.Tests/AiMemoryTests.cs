using Buddy.Core.Vault;

namespace Buddy.Core.Tests;

/// <summary>The log of the AI's writes and its undo, dated facts, the memory read from conversations, the fact check.</summary>
[NonParallelizable] // AiChanges.Folder is static
public class AiMemoryTests
{
    private string _root = "";
    private static readonly DateOnly Today = new(2026, 12, 3);

    [SetUp]
    public void SetUp()
    {
        _root = Directory.CreateTempSubdirectory("buddy-aimemory-").FullName;
        AiChanges.Folder = Path.Combine(_root, "ai-changes");
    }

    [TearDown]
    public void TearDown()
    {
        AiChanges.Folder = null;
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
            // still held for a moment
        }
    }

    private string Note(string name, string content)
    {
        var path = Path.Combine(_root, name + ".md");
        File.WriteAllText(path, content);
        return path;
    }

    private IReadOnlyList<VaultNote> Notes() =>
        Directory.GetFiles(_root, "*.md").Select(f => new VaultNote(Path.GetFileName(f), File.ReadAllText(f))).ToList();

    // ---- Log and undo ---------------------------------------------------------------------------------------

    [Test]
    public void A_write_is_logged_and_undone_when_the_note_did_not_change_since()
    {
        var path = Note("Appreso", "# Appreso\n\n## Voci\n\n- vecchia\n");
        var change = AiChanges.Write(path, "call «Sync»", "aggiunta una voce", () => Memory.Add(path, "- nuova"));

        Assert.That(change, Is.Not.Null);
        Assert.That(File.ReadAllText(path), Does.Contain("- nuova"));
        Assert.That(AiChanges.List().Single().Source, Is.EqualTo("call «Sync»"));
        Assert.That(change!.Diff.Added, Does.Contain("- nuova"));

        var undo = AiChanges.Undo(change.Id);
        Assert.That(undo.Ok, Is.True, undo.Message);
        Assert.That(File.ReadAllText(path), Is.EqualTo("# Appreso\n\n## Voci\n\n- vecchia\n"));
        Assert.That(AiChanges.Find(change.Id)!.Undone, Is.Not.Null);
        Assert.That(AiChanges.Undo(change.Id).Ok, Is.False, "an undone change is not undone twice");
    }

    [Test]
    public void A_write_that_changes_nothing_is_not_logged()
    {
        var path = Note("Appreso", "x\n");
        Assert.That(AiChanges.Write(path, "s", "niente", () => { }), Is.Null);
        Assert.That(AiChanges.List(), Is.Empty);
    }

    [Test]
    public void Only_the_ai_block_is_undone_when_the_note_changed_elsewhere()
    {
        var path = Note("Appreso", "# Appreso\n\n## Voci\n\n- uno\n- due\n\n## Altro\n\nfine\n");
        var change = AiChanges.Write(path, "s", "x", () => Memory.Add(path, "- dall'AI"))!;
        File.WriteAllText(path, File.ReadAllText(path).Replace("fine", "fine, scritto a mano"));

        var undo = AiChanges.Undo(change.Id);
        Assert.That(undo.Ok, Is.True, undo.Message);
        Assert.That(File.ReadAllText(path), Is.EqualTo("# Appreso\n\n## Voci\n\n- uno\n- due\n\n## Altro\n\nfine, scritto a mano\n"));
    }

    [Test]
    public void An_undo_is_refused_when_the_ai_lines_were_changed_after()
    {
        var path = Note("Appreso", "# Appreso\n\n## Voci\n\n- uno\n");
        var change = AiChanges.Write(path, "s", "x", () => Memory.Add(path, "- dall'AI"))!;
        var edited = File.ReadAllText(path).Replace("- dall'AI", "- dall'AI, corretto a mano");
        File.WriteAllText(path, edited);

        var undo = AiChanges.Undo(change.Id);
        Assert.That(undo.Ok, Is.False);
        Assert.That(undo.Message, Does.Contain("a mano"));
        Assert.That(File.ReadAllText(path), Is.EqualTo(edited), "nothing is touched");
        Assert.That(AiChanges.Find(change.Id)!.Undone, Is.Null);
    }

    [Test]
    public void A_note_created_by_the_ai_is_deleted_on_undo()
    {
        var path = Path.Combine(_root, "Appreso.md");
        var change = AiChanges.Write(path, "s", "x", () => Memory.Add(path, "- prima voce"))!;
        Assert.That(change.Created, Is.True);
        Assert.That(AiChanges.Undo(change.Id).Ok, Is.True);
        Assert.That(File.Exists(path), Is.False);
    }

    [Test]
    public void Without_a_folder_nothing_is_logged()
    {
        AiChanges.Folder = null;
        var path = Note("Appreso", "x\n");
        Assert.That(AiChanges.Write(path, "s", "x", () => File.WriteAllText(path, "y\n")), Is.Null);
        Assert.That(File.ReadAllText(path), Is.EqualTo("y\n"), "the write still happens");
    }

    // ---- Dated facts ----------------------------------------------------------------------------------------

    [Test]
    public void Facts_are_stamped_with_source_and_date()
    {
        var line = DatedFacts.Stamp("preferisce Teams", "call", new DateOnly(2026, 11, 20));
        Assert.That(line, Is.EqualTo("preferisce Teams _(call 2026-11-20)_"));
        Assert.That(DatedFacts.Strip(line), Is.EqualTo("preferisce Teams"));
        Assert.That(DatedFacts.Of(line), Is.EqualTo(("call", new DateOnly(2026, 11, 20))));
        Assert.That(DatedFacts.Of("preferisce Teams"), Is.Null);
        Assert.That(DatedFacts.Stamp(line, "corretta", Today), Is.EqualTo("preferisce Teams _(corretta 2026-12-03)_"), "an old stamp is replaced");
        Assert.That(DatedFacts.Refresh("- " + line, Today), Is.EqualTo("- preferisce Teams _(call 2026-12-03)_"));
        Assert.That(DatedFacts.Refresh("- usa Jira", Today), Is.EqualTo("- usa Jira _(confermato 2026-12-03)_"));
    }

    [Test]
    public void Old_facts_are_found_as_stale()
    {
        Note("Persone", "# Persone\n\n## Mario\n\n- **Note:**\n  - preferisce Teams _(call 2026-01-10)_\n  - usa Jira _(call 2026-11-01)_\n");
        Note("Appreso", "# Appreso\n\n## Voci\n\n- il deploy è il martedì _(conversazione 2025-12-01)_\n");
        Note("Altro", "- non conta _(call 2020-01-01)_\n");

        var stale = DatedFacts.Stale(Notes(), Today, 180);
        Assert.That(stale.Select(f => f.Text), Is.EqualTo(new[] { "il deploy è il martedì", "preferisce Teams" }));
        Assert.That(stale[1].Section, Is.EqualTo("Mario"));
        Assert.That(stale[1].Note, Is.EqualTo("Persone.md"));
        Assert.That(DatedFacts.Stale(Notes(), Today, 0), Is.Empty, "0 days turns the check off");
    }

    [Test]
    public void A_stamped_value_is_not_added_twice_to_a_card()
    {
        var path = Note("Persone", "# Persone\n\n## Mario Rossi\n\n- **Note:** preferisce Teams _(call 2026-01-10)_\n");
        Assert.That(People.ApplyChange(path, "Mario Rossi", "note", "aggiungi", DatedFacts.Stamp("preferisce Teams", "conversazione", Today)), Is.Null);
        Assert.That(People.Parse(File.ReadAllText(path))[0].Notes, Does.Contain("preferisce Teams"));
    }

    // ---- Memory from conversations --------------------------------------------------------------------------

    private static readonly IReadOnlyList<Person> Team = People.Parse("# Persone\n\n## Mario Rossi\n\n- **Compito:** DBA\n");

    [Test]
    public void The_extracted_items_are_parsed_without_what_the_vault_already_says()
    {
        const string answer = """
            Ecco: {"elementi": [
              {"tipo": "decisione", "cosa": "Usiamo Postgres", "perche": "serve JSONB"},
              {"tipo": "glossario", "termine": "SLA", "significato": "tempo di risposta promesso"},
              {"tipo": "glossario", "termine": "TaskExecutor", "significato": "già noto"},
              {"tipo": "appreso", "testo": "Il deploy si fa il martedì"},
              {"tipo": "appreso", "testo": "Il deploy si fa il martedì!"},
              {"tipo": "persona", "persona": "Mario", "campo": "come comunicare", "valore": "meglio Teams"},
              {"tipo": "persona", "persona": "Sconosciuto", "campo": "note", "valore": "x"},
              {"tipo": "appreso", "testo": "La CI gira su GitHub"}
            ]}
            """;
        const string known = "# Glossario\n\n## Termini\n\n- **TaskExecutor** — esegue i task\n\n- La CI gira su GitHub _(call 2026-01-01)_\n";

        var items = Memory.Parse(answer, Team, known)!;
        Assert.That(items.Select(i => i.Kind), Is.EqualTo(new[] { "decisione", "glossario", "appreso", "persona" }));
        Assert.That(items[0].Extra, Is.EqualTo("serve JSONB"));
        Assert.That(items[1].Extra, Is.EqualTo("SLA"));
        Assert.That(items[3], Is.EqualTo(new MemoryItem("persona", "meglio Teams", "Mario Rossi", "come comunicare")));
        Assert.That(Memory.Parse("non è json", Team), Is.Null);
        Assert.That(Memory.Parse("{\"altro\": 1}", Team), Is.Null);
    }

    [Test]
    public void Each_kind_is_saved_where_it_belongs_and_logged()
    {
        Note("Persone", "# Persone\n\n## Mario Rossi\n\n- **Compito:** DBA\n");
        const string source = "conversazione del 3 dic «Prova»";

        var (_, appreso) = Memory.Save(new MemoryItem("appreso", "Il deploy si fa il martedì"), _root, Notes(), Today, source, "abc");
        var (_, decision) = Memory.Save(new MemoryItem("decisione", "Usiamo Postgres", "serve JSONB"), _root, Notes(), Today, source, "abc");
        var (_, term) = Memory.Save(new MemoryItem("glossario", "tempo di risposta promesso", "SLA"), _root, Notes(), Today, source, null);
        var (_, person) = Memory.Save(new MemoryItem("persona", "meglio Teams", "Mario Rossi", "come comunicare"), _root, Notes(), Today, source, null);

        Assert.That(File.ReadAllText(Path.Combine(_root, "Appreso.md")), Does.Contain("- Il deploy si fa il martedì · `/riapri abc` _(conversazione 2026-12-03)_"));
        var decisions = File.ReadAllText(Path.Combine(_root, "Decisioni.md"));
        Assert.That(decisions, Does.Contain("Usiamo Postgres").And.Contain("serve JSONB").And.Contain(source));
        Assert.That(Glossary.Parse(File.ReadAllText(Path.Combine(_root, "Glossario.md"))).Single().Term, Is.EqualTo("SLA"));
        Assert.That(People.Parse(File.ReadAllText(Path.Combine(_root, "Persone.md")))[0].Communication, Does.Contain("meglio Teams"));

        Assert.That(new[] { appreso, decision, term, person }, Has.All.Not.Null);
        Assert.That(AiChanges.List().Select(c => c.Source), Has.All.EqualTo(source));
        Assert.That(appreso!.Created, Is.True);
    }

    [Test]
    public void A_person_is_not_saved_without_the_people_note()
    {
        var (line, change) = Memory.Save(new MemoryItem("persona", "meglio Teams", "Mario Rossi", "note"), _root, [], Today, "s", null);
        Assert.That(change, Is.Null);
        Assert.That(line, Does.Contain("non c'è"));
    }

    // ---- Fact check -----------------------------------------------------------------------------------------

    [Test]
    public void The_fact_check_keeps_only_real_lines_and_applies_the_answer_through_the_log()
    {
        var path = Note("Appreso", "# Appreso\n\n## Voci\n\n- il deploy è il martedì _(conversazione 2025-12-01)_\n- usa Jira\n");
        const string answer = """
            {"problemi": [
              {"nota": "Appreso", "riga": "il deploy è il martedì _(conversazione 2025-12-01)_", "tipo": "vecchia", "perche": "un anno fa", "proposta": "il deploy è il giovedì"},
              {"nota": "Appreso", "riga": "una riga che non c'è", "tipo": "contraddizione", "perche": "x", "proposta": ""},
              {"nota": "Appreso", "riga": "- usa Jira", "tipo": "contraddizione", "perche": "ora è Linear", "proposta": ""}
            ]}
            """;

        var problems = FactCheck.Parse(answer, Notes())!;
        Assert.That(problems.Select(p => p.Line), Is.EqualTo(new[] { "- il deploy è il martedì _(conversazione 2025-12-01)_", "- usa Jira" }));
        Assert.That(problems[1].Kind, Is.EqualTo("contraddizione"));
        Assert.That(FactCheck.Parse("niente", Notes()), Is.Null);

        var (_, fixedChange) = FactCheck.Apply(path, problems[0], "correggi", Today);
        Assert.That(File.ReadAllText(path), Does.Contain("- il deploy è il giovedì _(corretta 2026-12-03)_"));
        var (_, removed) = FactCheck.Apply(path, problems[1], "togli", Today);
        Assert.That(File.ReadAllText(path), Does.Not.Contain("usa Jira"));
        Assert.That(fixedChange!.Source, Is.EqualTo("controllo dei fatti"));

        Assert.That(AiChanges.Undo(removed!.Id).Ok, Is.True);
        Assert.That(File.ReadAllText(path), Does.Contain("- usa Jira"));
    }

    [Test]
    public void Confirming_a_fact_refreshes_its_date()
    {
        var path = Note("Appreso", "# Appreso\n\n## Voci\n\n- il deploy è il martedì _(conversazione 2025-12-01)_\n");
        var problem = new FactProblem("Appreso.md", "Appreso", "- il deploy è il martedì _(conversazione 2025-12-01)_", "vecchia", "", "");
        FactCheck.Apply(path, problem, "conferma", Today);
        Assert.That(File.ReadAllText(path), Does.Contain("- il deploy è il martedì _(conversazione 2026-12-03)_"));
    }
}
