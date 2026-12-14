using Buddy.Core.Claude;
using Buddy.Core.Vault;
using Microsoft.Extensions.Options;

namespace Buddy.Core.Tests;

public class SharedNotesTests
{
    private string _root = "";
    private string _project = "";
    private string _shared = "";

    [SetUp]
    public void SetUp()
    {
        _root = Directory.CreateTempSubdirectory("buddy-shared-notes-").FullName;
        _project = Directory.CreateDirectory(Path.Combine(_root, "Shard", "GestioPro")).FullName;
        _shared = Directory.CreateDirectory(Path.Combine(_root, "Shard", "Comune")).FullName;
        File.WriteAllText(Path.Combine(_shared, "Decisioni.md"),
            $"# Decisioni\n\n## {Decisions.Section}\n\n- 2026-12-01 · Niente registrazione pubblica dei clienti — perché: li crea il professionista\n");
    }

    [TearDown]
    public void TearDown() => Directory.Delete(_root, recursive: true);

    private IReadOnlyList<VaultNote> Notes() =>
        Directory.GetFiles(_project, "*.md").Select(f => new VaultNote(Path.GetFileName(f), File.ReadAllText(f))).ToList();

    [Test]
    public void Claude_can_read_the_shared_notes()
    {
        var settings = new BuddySettings { ProjectPath = _project, SharedNotesPath = _shared };

        var args = new ClaudeSession(Options.Create(settings), _ => Task.FromResult(PermissionDecision.Allowed)).BuildArguments(null).ToList();

        Assert.That(Enumerable.Range(0, args.Count - 1).Where(i => args[i] == "--add-dir").Select(i => args[i + 1]),
            Is.EquivalentTo(new[] { _project, _shared }));
    }

    [Test]
    public void The_session_summary_has_the_company_decisions_and_where_its_notes_are()
    {
        File.WriteAllText(Path.Combine(_project, "Decisioni.md"), $"# Decisioni\n\n## {Decisions.Section}\n\n- 2026-12-05 · Usiamo Postgres\n");

        var digest = Memory.Digest(Notes(), sharedFolder: _shared, projectPath: _project)!;

        Assert.That(digest, Does.Contain("Usiamo Postgres"));
        Assert.That(digest, Does.Contain("Decisioni dell'azienda").And.Contain("Niente registrazione pubblica"));
        Assert.That(digest, Does.EndWith($"{_shared}. Leggile quando servono."));
        Assert.That(Memory.Digest(Notes()), Does.Not.Contain("azienda"), "without a shared folder, as before");
    }

    [Test]
    public void A_decision_or_a_term_can_be_saved_for_the_whole_company()
    {
        const string source = "conversazione del 14 dic";

        var (line, _) = Memory.Save(new MemoryItem("glossario", "il gestionale degli studi", "GestioPro"), _project, Notes(), new DateOnly(2026, 12, 14),
            source, null, _shared, shared: true);
        Memory.Save(new MemoryItem("decisione", "Password generate dal sistema", "app non bancaria"), _project, Notes(), new DateOnly(2026, 12, 14),
            source, null, _shared, shared: true);
        Memory.Save(new MemoryItem("decisione", "Solo per questo progetto"), _project, Notes(), new DateOnly(2026, 12, 14), source, null, _shared);

        Assert.That(line, Does.Contain("(comune)"));
        Assert.That(Glossary.Parse(File.ReadAllText(Path.Combine(_shared, "Glossario.md"))).Single().Term, Is.EqualTo("GestioPro"));
        Assert.That(File.ReadAllText(Path.Combine(_shared, "Decisioni.md")), Does.Contain("Password generate dal sistema"));
        Assert.That(File.ReadAllText(Path.Combine(_project, "Decisioni.md")), Does.Contain("Solo per questo progetto").And.Not.Contain("Password"));
        Assert.That(File.Exists(Path.Combine(_project, "Glossario.md")), Is.False);
    }

    [Test]
    public void A_shared_folder_that_is_the_project_is_not_shared()
    {
        Assert.That(SharedNotes.Read(_project, Decisions.Note, _project), Is.Null);
        Assert.That(SharedNotes.Has(_project, _project), Is.False);
        Assert.That(SharedNotes.Read(_shared, Decisions.Note, _project)?.RelativePath, Is.EqualTo("Decisioni.md"));
    }

    [Test]
    public void A_decision_a_term_and_a_person_move_from_the_project_to_the_company()
    {
        var decisions = Path.Combine(_project, "Decisioni.md");
        File.WriteAllText(decisions, $"# Decisioni\n\n## {Decisions.Section}\n\n- 2026-12-10 · Prezzi uguali per tutti i prodotti — Perché: semplice\n- 2026-12-09 · Solo GestioPro — Perché: no\n");
        var raw = Decisions.Parse(File.ReadAllText(decisions), "T-\\d+")[0].Raw;
        SharedNotes.MoveDecision(decisions, _shared, raw);
        Assert.That(File.ReadAllText(decisions), Does.Not.Contain("Prezzi uguali").And.Contain("Solo GestioPro"));
        Assert.That(Decisions.Parse(File.ReadAllText(Path.Combine(_shared, "Decisioni.md")), "T-\\d+").Select(d => d.What),
            Does.Contain("Prezzi uguali per tutti i prodotti").And.Contain("Niente registrazione pubblica dei clienti"));

        var glossary = Path.Combine(_project, "Glossario.md");
        File.WriteAllText(glossary, Glossary.Template + "- **Canone** — quota mensile\n- **Tenant** — uno studio\n");
        Assert.That(SharedNotes.MoveTerm(glossary, _shared, "canone"), Is.True);
        Assert.That(Glossary.Parse(File.ReadAllText(glossary)).Select(t => t.Term), Is.EqualTo(new[] { "Tenant" }));
        Assert.That(Glossary.Parse(File.ReadAllText(Path.Combine(_shared, "Glossario.md"))).Single().Meaning, Is.EqualTo("quota mensile"));
        File.AppendAllText(glossary, "- **Canone** — altro significato\n");
        Assert.That(SharedNotes.MoveTerm(glossary, _shared, "Canone"), Is.False, "the company's meaning stays");
        Assert.That(Glossary.Parse(File.ReadAllText(Path.Combine(_shared, "Glossario.md"))).Single().Meaning, Is.EqualTo("quota mensile"));

        var people = Path.Combine(_project, "Persone.md");
        File.WriteAllText(people, People.Header + "\n## Fra\n\n- **Ruolo:** commerciale\n\n## Marco\n\n- **Ruolo:** sviluppatore\n");
        var sharedPeople = Path.Combine(_shared, "Persone.md");
        People.Move(people, sharedPeople, "fra");
        Assert.That(People.Parse(File.ReadAllText(people)).Select(p => p.Name), Is.EqualTo(new[] { "Marco" }));
        Assert.That(People.Parse(File.ReadAllText(sharedPeople)).Single().Role, Is.EqualTo("commerciale"));
        File.AppendAllText(people, "\n## Fra\n\n- **Ruolo:** altro\n");
        Assert.Throws<IOException>(() => People.Move(people, sharedPeople, "Fra"), "already in the company's: merge by hand");
    }
}
