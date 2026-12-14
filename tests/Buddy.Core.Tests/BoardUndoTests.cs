using Buddy.Core.Vault;
using Microsoft.Extensions.Options;

namespace Buddy.Core.Tests;

public class BoardUndoTests
{
    private string _root = "";

    [SetUp]
    public void SetUp() => _root = Directory.CreateTempSubdirectory("buddy-undo-").FullName;

    [TearDown]
    public void TearDown() => Directory.Delete(_root, recursive: true);

    private static readonly string Pattern = new BuddySettings().TaskIdPattern;

    private (BoardColumn Todo, BoardColumn Review, VaultIndex Vault) Board()
    {
        File.WriteAllText(Path.Combine(_root, "To-Do.md"), "# To-Do\n\n## Task\n\n- [ ] T-6 · Titolo\n- [ ] T-7 · Altro\n");
        File.WriteAllText(Path.Combine(_root, "Da controllare.md"), "# Da controllare\n\n## Voci\n\n- [ ] T-1 · Già lì\n");
        var vault = new VaultIndex(Options.Create(new BuddySettings { ProjectPath = _root }));
        var board = ProjectBoard.Load(vault, Pattern);
        return (board.Columns.Single(c => c.Key == "todo"), board.Columns.Single(c => c.Key == "controllare"), vault);
    }

    [Test]
    public void A_move_is_undone_exactly()
    {
        var (todo, review, vault) = Board();
        using var _ = vault;
        var before = (File.ReadAllText(Path.Combine(_root, "To-Do.md")), File.ReadAllText(Path.Combine(_root, "Da controllare.md")));

        var undo = BoardMoves.MoveWithUndo(_root, todo, todo.Items.Single(i => i.Id == "T-7"), review);
        Assert.That(undo.Description, Is.EqualTo("T-7 → Da controllare"));
        Assert.That(File.ReadAllText(Path.Combine(_root, "To-Do.md")), Does.Not.Contain("T-7"));

        Assert.That(undo.Undo(), Is.Null);
        Assert.That((File.ReadAllText(Path.Combine(_root, "To-Do.md")), File.ReadAllText(Path.Combine(_root, "Da controllare.md"))),
            Is.EqualTo(before));
    }

    [Test]
    public void A_note_changed_after_the_move_is_never_overwritten()
    {
        var (todo, review, vault) = Board();
        using var _ = vault;
        var undo = BoardMoves.MoveWithUndo(_root, todo, todo.Items.Single(i => i.Id == "T-6"), review);
        File.AppendAllText(Path.Combine(_root, "Da controllare.md"), "- [ ] T-9 · Scritta da Claude nel frattempo\n");
        var changed = File.ReadAllText(Path.Combine(_root, "Da controllare.md"));

        Assert.That(undo.Undo(), Does.Contain("Da controllare"));
        Assert.That(File.ReadAllText(Path.Combine(_root, "Da controllare.md")), Is.EqualTo(changed));
        Assert.That(File.ReadAllText(Path.Combine(_root, "To-Do.md")), Does.Not.Contain("T-6"), "nothing written at all");
    }

    [Test]
    public void An_edit_and_several_changes_together_are_taken_back_as_one()
    {
        var path = Path.Combine(_root, "To-Do.md");
        File.WriteAllText(path, "- [ ] T-1 · Uno\n- [ ] T-2 · Due\n");
        var original = File.ReadAllText(path);
        var first = MoveUndo.Edit(path, "a", () => VaultWriter.ReplaceBlock(path, "- [ ] T-1 · Uno", "- [ ] T-1 · Uno [priorita:: P1]"));
        var second = MoveUndo.Edit(path, "b", () => VaultWriter.ReplaceBlock(path, "- [ ] T-2 · Due", "- [ ] T-2 · Due [priorita:: P1]"));
        Assert.That(first.Message, Is.EqualTo("a"));

        var both = MoveUndo.Combine("Priorità P1 a 2 card", [first, second]);
        Assert.That(both.Message, Is.EqualTo("Priorità P1 a 2 card"));
        Assert.That(both.Undo(), Is.Null);
        Assert.That(File.ReadAllText(path), Is.EqualTo(original), "back to before the first change, not between the two");
    }

    [Test]
    public void A_quick_note_reads_its_tag_priority_and_person()
    {
        var line = QuickNotes.Line("Export lento #bug p1 @Gino", new DateOnly(2026, 12, 14));
        Assert.That(line, Does.StartWith("- 2026-12-14 · Export lento"));
        Assert.That(line, Does.Contain("[tag:: bug]").And.Contain("[priorita:: P1]").And.Contain("[chi:: Gino]"));
        Assert.That(QuickNotes.Parse("Issue #123 da guardare").Tags, Is.Empty, "a number is not a tag");
        Assert.That(QuickNotes.Parse("scrivere a mario@example.com").Person, Is.Empty, "an e-mail is not a person");
    }

    [Test]
    public void A_task_that_does_not_change_for_days_is_said_to_be_stalled()
    {
        File.WriteAllText(Path.Combine(_root, "To-Do.md"), "# To-Do\n\n## Task\n\n- [ ] T-6 · Titolo [scadenza:: 2026-12-20]\n");
        using var vault = new VaultIndex(Options.Create(new BuddySettings { ProjectPath = _root }));
        var board = ProjectBoard.Load(vault, Pattern);
        Assert.That(board.Columns.Single(c => c.Key == "todo").Items.Single().Deadline, Is.EqualTo(new DateOnly(2026, 12, 20)));

        var file = Path.Combine(_root, "activity.json");
        CardActivity.Reset();
        var day = new DateOnly(2026, 12, 1);
        CardActivity.Update(board, day, file);
        CardActivity.Reset(); // read back from the file
        var since = CardActivity.Update(board, day.AddDays(6), file)["T-6"];
        Assert.That(since, Is.EqualTo(day));
        Assert.That(CardActivity.Label(since, day.AddDays(6)), Is.EqualTo("ferma da 6 giorni"));
        Assert.That(CardActivity.Label(since, day.AddDays(2)), Is.Null);
        CardActivity.Reset();
    }

    [Test]
    public void A_repeating_task_comes_back_with_its_next_deadline_and_the_timer_adds_up()
    {
        Assert.That(Recurrence.Next("settimana", new DateOnly(2026, 12, 14)), Is.EqualTo(new DateOnly(2026, 12, 21)));
        Assert.That(Recurrence.Next("ogni 2 settimane", new DateOnly(2026, 12, 14)), Is.EqualTo(new DateOnly(2026, 12, 28)));
        Assert.That(Recurrence.Next("mese", new DateOnly(2026, 12, 14)), Is.EqualTo(new DateOnly(2027, 1, 14)));
        Assert.That(Recurrence.Next("quando capita", new DateOnly(2026, 12, 14)), Is.Null);

        File.WriteAllText(Path.Combine(_root, "To-Do.md"), "# To-Do\n\n## Task\n\n- [ ] T-9 · 2026-12-10 · Altro\n");
        File.WriteAllText(Path.Combine(_root, "To-Do Fatti.md"),
            "# To-Do Fatti\n\n## Fatti\n\n- [x] T-5 · 2026-12-12 · Backup del database [ripeti:: settimana] [priorita:: P2] [tempo:: 1h]\n  - PR #4\n"
            + "- [x] T-6 · 2026-12-12 · Report [stima:: 1h] [tempo:: 1h30]\n- [x] T-7 · 2026-12-12 · Altro report [stima:: 2h] [tempo:: 2h]\n");
        using var vault = new VaultIndex(Options.Create(new BuddySettings { ProjectPath = _root }));
        var board = ProjectBoard.Load(vault, Pattern);
        var due = Recurrence.Due(board).Single();
        Assert.That(Recurrence.NewTask(due, "T-10", new DateOnly(2026, 12, 14)),
            Is.EqualTo("- [ ] T-10 · 2026-12-14 · Backup del database [priorita:: P2] [ripeti:: settimana] [scadenza:: 2026-12-19]"));

        Assert.That(WorkTimer.Format(TimeSpan.FromMinutes(80)), Is.EqualTo("1h20"));
        Assert.That(WorkTimer.Add("1h20", TimeSpan.FromMinutes(40)), Is.EqualTo("2h"));
        Assert.That(WorkTimer.Over("3h", "2h") && !WorkTimer.Over("2h", "2h"), Is.True);
        var folder = Path.Combine(_root, "data");
        WorkTimer.Start("T-9", new DateTime(2026, 12, 14, 9, 0, 0), folder);
        Assert.That(WorkTimer.Stop("T-9", new DateTime(2026, 12, 14, 10, 15, 0), folder), Is.EqualTo(TimeSpan.FromMinutes(75)));
        Assert.That(WorkTimer.Running(folder), Is.Empty);
        Assert.That(WorkTimer.Precision(board), Is.Null, "only two closed tasks have both estimate and time");
    }

    [Test]
    public void The_day_plan_and_the_report_pick_what_matters()
    {
        File.WriteAllText(Path.Combine(_root, "To-Do.md"),
            "# To-Do\n\n## Task\n\n- [ ] T-1 · 2026-12-01 · Vecchio [priorita:: P3]\n- [ ] T-2 · 2026-12-02 · Urgente [priorita:: P1]\n"
            + "- [ ] T-3 · 2026-12-03 · Con scadenza [scadenza:: 2026-12-16]\n- [ ] T-4 · ▶ 2026-12-04 · In mano [priorita:: P3]\n"
            + "- [ ] T-5 · 2026-12-05 · Bloccato [dopo:: T-2]\n");
        using var vault = new VaultIndex(Options.Create(new BuddySettings { ProjectPath = _root }));
        var board = ProjectBoard.Load(vault, Pattern);
        var today = new DateOnly(2026, 12, 14);
        Assert.That(DayPlan.Suggest(board, today).Select(i => i.Id), Is.EqualTo(new[] { "T-4", "T-3", "T-2" }));

        var report = BoardReport.Build(board, today, new Dictionary<string, DateOnly>());
        Assert.That(report.Select(s => s.Title), Does.Contain("In scadenza (14 giorni)").And.Contain("Bloccati o fermi"));
        Assert.That(report.Single(s => s.Title == "Bloccati o fermi").Lines, Is.EqualTo(new[] { "T-5 · Bloccato — dopo T-2" }));
        Assert.That(BoardReport.Markdown("Shard", today, report), Does.StartWith("# Shard — stato al 14 dicembre 2026"));
        var docx = Path.Combine(_root, "stato.docx");
        BoardReport.Word(docx, "Shard", today, report);
        Assert.That(new FileInfo(docx).Length, Is.GreaterThan(500));
    }

    [Test]
    public void The_day_ends_with_what_was_done_and_deadlines_are_said_the_day_before()
    {
        Assert.That(CardNotes.Add("- [ ] T-1 · Uno\n  - Contesto: x", "sentito Gino", new DateOnly(2026, 12, 15)),
            Is.EqualTo("- [ ] T-1 · Uno\n  - Contesto: x\n  - 2026-12-15: sentito Gino"));

        File.WriteAllText(Path.Combine(_root, "To-Do.md"),
            "# To-Do\n\n## Task\n\n- [ ] T-2 · 2026-12-01 · Domani [scadenza:: 2026-12-16]\n- [ ] T-3 · 2026-12-01 · Libero [dopo:: T-1]\n"
            + "- [ ] T-4 · 2026-12-01 · Lontano [scadenza:: 2027-01-30]\n");
        File.WriteAllText(Path.Combine(_root, "To-Do Fatti.md"), "# To-Do Fatti\n\n## Fatti\n\n- [x] T-1 · 2026-12-15 · Base\n");
        using var vault = new VaultIndex(Options.Create(new BuddySettings { ProjectPath = _root }));
        var board = ProjectBoard.Load(vault, Pattern);
        var today = new DateOnly(2026, 12, 15);

        var said = Deadlines.Message(board, today)!.Value;
        Assert.That(said.Ids, Is.EqualTo(new[] { "T-2", "T-3" }));
        Assert.That(said.Text, Does.Contain("scade domani").And.Contain("T-1 è chiuso: puoi iniziarlo"));

        var review = DayReview.Build(board, today, ["T-1", "T-2"], [("T-3", "corso")],
            [new WorkTimer.Session("T-2", today, 50, ["bug"]), new WorkTimer.Session("T-3", today, 30, [])]);
        Assert.That(review.Left, Is.EqualTo(new[] { "T-2" }));
        Assert.That(review.Text, Does.Contain("Chiusi oggi: T-1 · Base").And.Contain("Tempo misurato: 1h20"));
        Assert.That(WorkTimer.ByTag([new WorkTimer.Session("T-2", today, 50, ["bug", "ui"]), new WorkTimer.Session("T-3", today, 30, [])]),
            Is.EqualTo(new[] { ("bug", 50), ("ui", 50), ("senza tag", 30) }));
    }
}
