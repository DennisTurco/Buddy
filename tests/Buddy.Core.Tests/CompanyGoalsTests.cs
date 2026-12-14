using Buddy.Core.Vault;

namespace Buddy.Core.Tests;

public class CompanyGoalsTests
{
    private const string Note = """
        # Obiettivi 2027 — Shard

        ## Punto di partenza

        - **Siti venduti:** 2 in 18 mesi.

        ## Obiettivi

        | # | Obiettivo | Chi | Traguardi intermedi |
        |---|---|---|---|
        | 1 | **Sito di Shard online** entro il 15/01/2027 | Pit | Se al 31/01 non è online, lo rifà qualcun altro |
        | 2 | **3 proposte al mese** (36 nell'anno) | Fra | Gennaio: i 3 locali |

        Come sono stati stimati: una riga di testo.

        ## In euro (stima)

        - **Entrate:** 10.000 €
        """;

    [Test]
    public void Only_the_goals_section_is_read_and_the_table_gives_who_and_milestones()
    {
        var goals = CompanyGoals.Parse(Note);

        Assert.That(goals.Select(g => g.Name), Is.EqualTo(new[] { "Sito di Shard online", "3 proposte al mese" }));
        Assert.That(goals[0].Description, Is.EqualTo("entro il 15/01/2027"));
        Assert.That(goals[0].Who, Is.EqualTo("Pit"));
        Assert.That(goals[0].Milestones, Is.EqualTo("Se al 31/01 non è online, lo rifà qualcun altro"));
    }

    [Test]
    public void A_list_of_goals_is_read_too()
    {
        var goals = CompanyGoals.Parse("# Obiettivi\n\n- **Primi 10 clienti** — entro giugno\n- Sito nuovo\n");

        Assert.That(goals.Select(g => g.Name), Is.EqualTo(new[] { "Primi 10 clienti", "Sito nuovo" }));
    }

    [Test]
    public void Progress_counts_the_tasks_of_every_company_project()
    {
        var root = Directory.CreateTempSubdirectory("buddy-company-goals-").FullName;
        try
        {
            var shared = Directory.CreateDirectory(Path.Combine(root, "Shard", "Comune")).FullName;
            var gestio = Directory.CreateDirectory(Path.Combine(root, "Shard", "GestioPro")).FullName;
            var site = Directory.CreateDirectory(Path.Combine(root, "Shard", "shard.it")).FullName;
            File.WriteAllText(Path.Combine(shared, "Obiettivi 2026.md"), "# Obiettivi\n\n- **Vecchio**\n");
            File.WriteAllText(Path.Combine(shared, "Obiettivi 2027.md"), Note);
            File.WriteAllText(Path.Combine(site, "To-Do.md"), "# To-Do\n\n- [ ] T-001 · 2026-12-14 · Pagina contatti [obiettivo:: Sito di Shard online]\n");
            File.WriteAllText(Path.Combine(site, "To-Do Fatti.md"), "# Fatti\n\n- [x] T-000 · 2026-12-10 · Dominio rinnovato [obiettivo:: Sito di Shard online]\n");
            var settings = new BuddySettings
            {
                ProjectPath = gestio,
                SharedNotesPath = shared,
                ActivePreset = "GestioPro",
                Presets = [new ProjectPreset { Name = "shard.it", ProjectPath = site, SharedNotesPath = shared }],
            };
            var active = ProjectBoard.Load([new VaultNote("To-Do.md", "# To-Do\n\n- [ ] T-009 · 2026-12-14 · Logo nel gestionale [obiettivo:: sito di shard online]\n")], settings.TaskIdPattern);

            var progress = CompanyGoals.Load(settings, active, "GestioPro");

            Assert.That(progress.Select(p => p.Goal.Name), Is.EqualTo(new[] { "Sito di Shard online", "3 proposte al mese" }), "the latest year's note");
            var site2027 = progress[0];
            Assert.That(site2027.Done.Select(i => (i.Item.Id, i.Project)), Is.EqualTo(new[] { ("T-000", "shard.it") }));
            Assert.That(site2027.Open.Select(i => (i.Item.Id, i.Project)), Is.EquivalentTo(new[] { ("T-009", "GestioPro"), ("T-001", "shard.it") }));
            Assert.That(site2027.Percent, Is.EqualTo(33));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}

public class CompanyNudgesTests
{
    [Test]
    public void The_user_s_late_and_close_commitments_are_recalled_with_their_project()
    {
        var today = new DateOnly(2026, 12, 14);
        SaidEntry Entry(string who, string text, DateOnly? due, string? project = null, bool done = false) =>
            new(today.AddDays(-5), who, SaidKind.Impegno, text, null, due, done, "Registro.md", 1) { Project = project };
        var said = new[]
        {
            Entry("Dennis", "preventivo Rossi", today.AddDays(1), "comune"),
            Entry("io", "demo GestioPro", today.AddDays(-2)),
            Entry("Dennis", "fattura", today.AddDays(5)),
            Entry("Pit", "sito online", today),
            Entry("Dennis", "già fatto", today, done: true),
        };

        Assert.That(Buddy.Core.Mentor.CompanyNudges.Commitments(said, "Dennis", today),
            Is.EqualTo(new[] { "scaduto: demo GestioPro", "domani: preventivo Rossi (comune)" }));
    }

    [Test]
    public void The_goals_without_work_are_recalled_on_mondays_only()
    {
        var idle = new GoalProgress(new Goal("Sito di Shard online", "") { Who = "Pit" }, [], [], []);
        Assert.That(Buddy.Core.Mentor.CompanyNudges.GoalsWithoutWork([idle], new DateOnly(2026, 12, 14)), Is.EqualTo(new[] { "Sito di Shard online (lo segue Pit)" }));
        Assert.That(Buddy.Core.Mentor.CompanyNudges.GoalsWithoutWork([idle], new DateOnly(2026, 12, 15)), Is.Empty);
    }
}

public class GoalDeadlinesTests
{
    private static GoalProgress Progress(string name, int done, int open)
    {
        var column = new BoardColumn("todo", "Da fare", "", "To-Do.md", []);
        GoalItem Item(int i) => new(new BoardItem($"T-{i}", null, $"task {i}", null, [], [], false, false, false, null, null, 0), column);
        return new GoalProgress(new Goal(name, ""), Enumerable.Range(0, done).Select(Item).ToList(), Enumerable.Range(100, open).Select(Item).ToList(), []);
    }

    [TestCase("Sito di Shard online entro il 15/01/2027", "2027-01-15")]
    [TestCase("Contratto firmato entro 2027-03-31", "2027-03-31")]
    [TestCase("Primi clienti entro fine marzo 2027", "2027-03-31")]
    [TestCase("1 progetto venduto nel 2027", "2027-12-31")]
    [TestCase("Sito nuovo", null)]
    [TestCase("12 licenze Backup Manager (nel 2026 erano 4)", null)]
    public void The_date_is_read_from_how_the_goal_is_written(string text, string? expected) =>
        Assert.That(GoalDeadlines.Parse(text)?.ToString("yyyy-MM-dd"), Is.EqualTo(expected));

    [Test]
    public void A_goal_is_at_risk_when_its_date_is_close_and_the_work_is_not()
    {
        var today = new DateOnly(2026, 12, 14);
        Assert.That(GoalDeadlines.Pace(Progress("Sito entro il 15/01/2027", 1, 3), today), Is.EqualTo(GoalPace.AtRisk));
        Assert.That(GoalDeadlines.Pace(Progress("Sito entro il 15/01/2027", 3, 1), today), Is.EqualTo(GoalPace.OnTrack));
        Assert.That(GoalDeadlines.Pace(Progress("Vendite entro il 15/02/2027", 0, 0), today), Is.EqualTo(GoalPace.AtRisk), "a quarter away and nothing planned");
        Assert.That(GoalDeadlines.Pace(Progress("Vendite nel 2027", 0, 0), today), Is.EqualTo(GoalPace.OnTrack));
        Assert.That(GoalDeadlines.Pace(Progress("Logo entro il 01/12/2026", 1, 1), today), Is.EqualTo(GoalPace.Late));
        Assert.That(GoalDeadlines.Pace(Progress("Logo entro il 01/12/2026", 2, 0), today), Is.EqualTo(GoalPace.Reached));
        Assert.That(GoalDeadlines.Label(Progress("Sito entro il 15/01/2027", 1, 3), today), Is.EqualTo("entro 15 gen 2027 · a rischio (32 giorni)"));
    }

    [Test]
    public void The_history_shows_a_goal_that_moves_and_one_that_stalls()
    {
        var file = Path.Combine(Directory.CreateTempSubdirectory("buddy-goal-history-").FullName, "goal-history.json");
        try
        {
            var monday = new DateOnly(2026, 11, 16);
            foreach (var (week, site, sales) in new[] { (0, 10, 20), (1, 25, 20), (2, 40, 20), (3, 50, 20), (4, 60, 20) })
            {
                GoalHistory.Record("Shard", [Progress("Sito", site / 10, 10 - site / 10), Progress("Vendite", 2, 8)], monday.AddDays(7 * week), file);
            }

            var today = monday.AddDays(28);
            var site4 = GoalHistory.Trend("Shard", "Sito", today, path: file);
            Assert.That(GoalHistory.Label(site4, 60), Is.EqualTo("+50% in 4 settimane"));
            Assert.That(GoalHistory.Label(GoalHistory.Trend("Shard", "Vendite", today, path: file), 20), Is.EqualTo("fermo da 4 settimane"));
            Assert.That(GoalHistory.Trend("Altra", "Sito", today, path: file).Change, Is.Null);
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(file)!, recursive: true);
        }
    }

    [Test]
    public void The_meeting_request_has_the_company_state()
    {
        var today = new DateOnly(2026, 12, 14);
        var settings = new BuddySettings { SharedNotesPath = "/x/Shard/Comune" };
        var said = new[] { new SaidEntry(today.AddDays(-9), "Pit", SaidKind.Impegno, "sito online", null, today.AddDays(-4), false, "Registro.md", 1) };
        var prompt = CompanyMeeting.Prompt(settings, [Progress("Sito entro il 15/01/2027", 1, 3)], said, [], [], [], today);

        Assert.That(prompt, Does.Contain("riunione di Shard").And.Contain("Sito entro il 15/01/2027").And.Contain("a rischio")
            .And.Contain("SCADUTO · Pit: sito online").And.Contain("Nessuna call dell'azienda"));
    }
}
