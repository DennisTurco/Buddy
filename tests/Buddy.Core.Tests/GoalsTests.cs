using System.Text.RegularExpressions;
using Buddy.Core.Vault;
using Microsoft.Extensions.Options;

namespace Buddy.Core.Tests;

public class GoalsTests
{
    private string _root = "";

    [SetUp]
    public void SetUp() => _root = Directory.CreateTempSubdirectory("buddy-goals-").FullName;

    [TearDown]
    public void TearDown() => Directory.Delete(_root, recursive: true);

    private ProjectBoard Board()
    {
        using var vault = new VaultIndex(Options.Create(new BuddySettings { ProjectPath = _root }));
        return ProjectBoard.Load(vault, @"T-\d+");
    }

    [Test]
    public void Goals_are_read_from_the_note_with_or_without_bold_and_description()
    {
        var goals = Goals.Parse("# Obiettivi\n\nTesto.\n\n- **Primi 10 clienti** — validare il prezzo\n- Sito pubblico: per farsi trovare\n  - un dettaglio\n- Primi 10 clienti\n");
        Assert.That(goals.Select(g => g.Name), Is.EqualTo(new[] { "Primi 10 clienti", "Sito pubblico" }), "nested lines and repeats are not goals");
        Assert.That(goals[0].Description, Is.EqualTo("validare il prezzo"));
        Assert.That(goals[1].Description, Is.EqualTo("per farsi trovare"));
    }

    [Test]
    public void Cards_are_grouped_by_goal_and_open_work_without_one_comes_last()
    {
        File.WriteAllText(Path.Combine(_root, "To-Do.md"),
            "# To-Do\n\n- [ ] T-001 · Landing page [obiettivo:: Sito pubblico]\n- [ ] T-002 · ⏸ Dominio — In attesa di: DNS [obiettivo:: sito pubblico]\n- [ ] T-003 · Refactoring\n");
        File.WriteAllText(Path.Combine(_root, "To-Do Fatti.md"), "# Fatti\n\n- [x] T-000 · Logo [obiettivo:: Sito pubblico]\n");
        File.WriteAllText(Path.Combine(_root, "To-do Appunti.md"), "# Appunti\n\n- 2026-12-01 · Blog [obiettivo:: Contenuti]\n");

        var progress = Goals.Group(Board(), [new Goal("Sito pubblico", ""), new Goal("Primi clienti", "")]);

        Assert.That(progress.Select(p => p.Goal.Name), Is.EqualTo(new[] { "Sito pubblico", "Primi clienti", "Contenuti", Goals.NoGoal }),
            "the note's goals, then those only on cards, then the loose work");
        var site = progress[0];
        Assert.That((site.Done.Count, site.Open.Count, site.Waiting.Count(), site.Percent), Is.EqualTo((1, 2, 1, 33)), "names match ignoring case");
        Assert.That(progress[1].Percent, Is.Null);
        Assert.That(progress[2].Ideas, Has.Count.EqualTo(1));
        Assert.That(progress[3].Open.Single().Item.Id, Is.EqualTo("T-003"));
    }

    [Test]
    public void The_form_writes_and_changes_the_goal_of_a_task()
    {
        var entry = new NewEntry { Title = "Landing page", Goal = "Sito pubblico" };
        Assert.That(BoardEntries.Task(entry, "T-001", new DateOnly(2026, 12, 11)), Does.Contain("[obiettivo:: Sito pubblico]"));

        File.WriteAllText(Path.Combine(_root, "To-Do.md"), "# To-Do\n\n- [ ] T-001 · Landing page [priorita:: P2] [obiettivo:: Sito pubblico]\n");
        var item = Board().Columns.Single(c => c.Key == "todo").Items.Single();
        var before = BoardEdits.ToEntry(item, "todo");
        Assert.That(before.Goal, Is.EqualTo("Sito pubblico"));

        var changed = BoardEdits.Apply(item, "todo", before, before with { Goal = "Primi clienti" });
        Assert.That(changed, Does.Contain("[obiettivo:: Primi clienti]").And.Not.Contain("Sito pubblico"));
        var cleared = BoardEdits.Apply(item, "todo", before, before with { Goal = "" });
        Assert.That(Regex.IsMatch(cleared, "obiettivo"), Is.False);
    }
}
