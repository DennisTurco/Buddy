using Buddy.Core.Chat;
using Buddy.Core.Vault;

namespace Buddy.Core.Tests;

/// <summary>Risks, choices to make, Claude's proposals, the project's health, the status report and the files to tidy up.</summary>
public class StrategyManagementTests
{
    private static readonly DateOnly Today = new(2026, 12, 15);

    private string _root = "";

    [SetUp]
    public void SetUp() => _root = Directory.CreateTempSubdirectory("buddy-strategy-").FullName;

    [TearDown]
    public void TearDown()
    {
        StaleNotes.Path = null;
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
            // still held for a moment
        }
    }

    [Test]
    public void A_risk_is_written_read_back_and_weighed()
    {
        var line = Risks.Format(Today, "Il fornitore [API] ritarda", 3, 3, "Marco", "nessuna risposta in 2 giorni", null, review: Today.AddDays(-1), link: "T-004");
        var low = Risks.Format(Today, "Manca un tester", 1, 2, null, null, "chiedere a QA");
        var closed = Risks.Format(Today, "Vecchio rischio", 3, 3, null, null, null, Risks.Closed);
        var risks = Risks.Parse($"# Rischi\n\n## Voci\n\n{low}\n{line}\n{closed}\n");

        Assert.That(risks, Has.Count.EqualTo(3));
        var high = risks.Single(r => r.Title.StartsWith("Il fornitore"));
        Assert.Multiple(() =>
        {
            Assert.That(high.Title, Is.EqualTo("Il fornitore (API) ritarda"), "brackets would break the fields");
            Assert.That(high.Score, Is.EqualTo(9));
            Assert.That(high.Level, Is.EqualTo(RiskLevel.High));
            Assert.That(high.Owner, Is.EqualTo("Marco"));
            Assert.That(high.Link, Is.EqualTo("T-004"));
            Assert.That(high.IsDue(Today), Is.True);
            Assert.That(Risks.Ranked(risks).First(), Is.EqualTo(high), "the open, heaviest first");
            Assert.That(Risks.Ranked(risks).Select(r => r.Title), Does.Not.Contain("Vecchio rischio"), "closed ones are not ranked");
            Assert.That(Risks.Parse(Risks.Format(high, Risks.Mitigated)).Single().State, Is.EqualTo(Risks.Mitigated));
        });
    }

    [Test]
    public void A_choice_to_make_keeps_who_decides_by_when_and_what_it_costs()
    {
        var later = PendingDecisions.Format(Today, "Quale database?", null, null, null, "Postgres / SQLite", null);
        var soon = PendingDecisions.Format(Today, "Rilasciare venerdì?", "Giulia", Today.AddDays(-1), "si slitta di un mese", null, "T-010");
        var list = PendingDecisions.Parse($"## Voci\n\n{later}\n{soon}\n");

        Assert.Multiple(() =>
        {
            Assert.That(list[0].Question, Is.EqualTo("Rilasciare venerdì?"), "the soonest first");
            Assert.That(list[0].Who, Is.EqualTo("Giulia"));
            Assert.That(list[0].IfNot, Is.EqualTo("si slitta di un mese"));
            Assert.That(list[0].IsLate(Today), Is.True);
            Assert.That(list[1].Options, Is.EqualTo("Postgres / SQLite"));
            Assert.That(list[1].IsDueWithin(Today, 3), Is.False);
        });
    }

    [Test]
    public void Claudes_proposals_become_buttons_and_leave_the_answer()
    {
        var answer = "Ecco cosa ne penso.\n\nRISCHIO: Il fornitore ritarda | alta | alto | nessuna risposta | un piano B\n"
                     + "DA DECIDERE: Rilasciare venerdì? | Giulia | 2026-12-18 | si slitta\nDecisione: in minuscolo resta testo\n";
        var (text, actions) = StrategyProposals.Extract(answer);

        Assert.Multiple(() =>
        {
            Assert.That(text, Does.Not.Contain("RISCHIO:"));
            Assert.That(text, Does.Contain("Ecco cosa ne penso."));
            Assert.That(text, Does.Contain("Decisione: in minuscolo"), "only the uppercase lines are proposals");
            Assert.That(actions.Select(a => a.Label), Is.EqualTo(new[] { "⚠ Rischio: Il fornitore ritarda", "❓ Da decidere: Rilasciare venerdì?" }));
            Assert.That(actions[0].Command, Does.StartWith("/rischio Il fornitore ritarda | alta"));
            Assert.That(StrategyProposals.Parts("a | b", 4), Is.EqualTo(new[] { "a", "b", "", "" }));
            Assert.That(StrategyProposals.Extract("niente da proporre").Actions, Is.Empty);
        });
    }

    [Test]
    public void The_health_is_red_with_a_risk_that_happened_and_lists_what_to_check()
    {
        var risks = Risks.Parse(Risks.Format(Today, "Server giù", 2, 3, null, null, "failover", Risks.Happened));
        SaidEntry Commitment(string who, string text, DateOnly due) => new(Today.AddDays(-5), who, SaidKind.Impegno, text, null, due, false, "Registro.md", 1);
        var commitments = new[] { Commitment("Marco", "manda le specifiche", Today.AddDays(1)) }
            .Concat(Enumerable.Range(1, 4).Select(i => Commitment("Luca", $"cosa {i}", Today.AddDays(10)))).ToList();
        var signals = ProjectHealth.Signals(new HealthInputs(risks, [], commitments, "Dennis", 0, 3, 0, 0,
            new CapacityCheck(80, 60, 2, 3)), Today);

        Assert.Multiple(() =>
        {
            Assert.That(ProjectHealth.Level(signals), Is.EqualTo(ProjectHealthLevel.Red));
            Assert.That(signals.Select(s => s.Group), Does.Contain(ProjectHealth.RisksGroup).And.Contain(ProjectHealth.DelegationGroup).And.Contain(ProjectHealth.LoadGroup));
            Assert.That(signals.Any(s => s.Title.StartsWith("Marco:") && s.Meta.Contains("senti come va")), Is.True, "a colleague's commitment due tomorrow");
            Assert.That(signals.Any(s => s.Title.StartsWith("Luca ha 4 impegni")), Is.True, "a bottleneck");
            Assert.That(signals.Any(s => s.Title.Contains("80") && s.Severe), Is.True, "more hours promised than there are");
            Assert.That(signals.Any(s => s.Title.Contains("3 task in corso")), Is.True, "over the limit of 2");
            Assert.That(ProjectHealth.Level([]), Is.EqualTo(ProjectHealthLevel.Green));
        });
    }

    [Test]
    public void The_status_report_has_the_sections_a_manager_reads()
    {
        var project = Path.Combine(_root, "Demo");
        FlowTemplate.CreateProject(project, "Demo");
        var board = ProjectBoard.LoadFolder(project, new BuddySettings().TaskIdPattern);
        var risks = Risks.Parse(Risks.Format(Today, "Server giù", 3, 3, "Marco", null, null));
        var pending = PendingDecisions.Parse(PendingDecisions.Format(Today, "Rilasciare venerdì?", "Giulia", Today.AddDays(2), null, null, null));
        var health = ProjectHealth.Signals(new HealthInputs(risks, pending, [], "Dennis", 0, 0, 0, 0, null), Today);
        var report = StatusReport.Build(board, Today, health, [("2026-W49", ProjectHealthLevel.Yellow), ("2026-W50", ProjectHealthLevel.Red)], risks, pending, [], "Dennis");

        Assert.That(report.Select(s => s.Title), Is.EqualTo(new[] { "Sintesi", "Rischi principali", "Decisioni che servono" }), "empty sections are left out");
        Assert.Multiple(() =>
        {
            Assert.That(report[0].Lines[0], Does.StartWith("Stato: ROSSO").And.Contain("→"));
            Assert.That(report.Single(s => s.Title == "Rischi principali").Lines.Single(), Does.Contain("Server giù").And.Contain("segue Marco"));
            Assert.That(report.Single(s => s.Title == "Decisioni che servono").Lines.Single(), Does.Contain("decide Giulia"));
        });
    }

    [Test]
    public void Only_your_old_notes_and_claudes_files_are_offered_for_deletion_and_kept_ones_wait_three_months()
    {
        var project = Path.Combine(_root, "Demo");
        FlowTemplate.CreateProject(project, "Demo");
        StaleNotes.Path = Path.Combine(_root, "stale-notes.json");
        var old = DateTime.Today.AddDays(-StaleNotes.Days - 10);
        string Write(string relative, string text = "x")
        {
            var full = Path.Combine(project, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, text);
            File.SetLastWriteTime(full, old);
            return relative;
        }

        var mine = Write("Appunti vecchi.md");
        var claude = Write(Path.Combine("Analisi", "Bozza.md"), "vedi ![[schema.png]]");
        var used = Write(Path.Combine("Analisi", "schema.png"));
        var unused = Write(Path.Combine("Analisi", "vecchio.pdf"));
        Write(Path.Combine(CallTranscripts.Folder, "Call.md"));
        Write("Rischi.md");
        Write(Path.Combine(".obsidian", "app.json"));
        foreach (var flow in Directory.EnumerateFiles(project, "*.md"))
        {
            File.SetLastWriteTime(flow, old); // the flow's notes too: still never offered
        }

        Write(Path.Combine("Analisi", "Nuova.md"));
        File.SetLastWriteTime(Path.Combine(project, "Analisi", "Nuova.md"), DateTime.Today);
        var notes = new[] { new VaultNote(claude, "vedi ![[schema.png]]") };

        var stale = StaleNotes.Find(project, notes, Today).Select(s => s.RelativePath).ToList();
        Assert.That(stale, Is.EquivalentTo(new[] { mine, claude, unused }), "not the transcripts, the flow, Rischi, hidden files, an image in use or a recent note");
        Assert.That(used, Is.Not.AnyOf(stale.ToArray()));

        StaleNotes.Keep(project, mine, Today);
        Assert.Multiple(() =>
        {
            Assert.That(StaleNotes.Find(project, notes, Today).Select(s => s.RelativePath), Does.Not.Contain(mine));
            Assert.That(StaleNotes.Find(project, notes, Today.AddDays(StaleNotes.Days)).Select(s => s.RelativePath), Does.Contain(mine), "asked again three months later");
        });
    }

    [Test]
    public void The_list_of_no_keeps_why_and_claude_proposals_add_to_it()
    {
        var line = NotDoing.Format(Today, "App mobile [nativa]", "il budget va sul web", "Giulia", Today.AddDays(-1));
        var item = NotDoing.Parse($"## Voci\n\n{NotDoing.Format(Today, "Supporto IE", null, null, null)}\n{line}\n")[0];
        var (_, actions) = StrategyProposals.Extract("Va bene così.\n\nNON FACCIAMO: Login social | non serve ai clienti\n");

        Assert.Multiple(() =>
        {
            Assert.That(item.What, Is.EqualTo("App mobile (nativa)"), "the one to reconsider first");
            Assert.That(item.Why, Is.EqualTo("il budget va sul web"));
            Assert.That(item.Who, Is.EqualTo("Giulia"));
            Assert.That(item.IsDue(Today), Is.True);
            Assert.That(actions.Single().Label, Is.EqualTo("🚫 Non facciamo: Login social"));
            Assert.That(actions.Single().Command, Is.EqualTo("/non-facciamo Login social | non serve ai clienti"));
        });
    }

    [Test]
    public void The_friday_ritual_sums_up_the_week_and_keeps_the_three_priorities()
    {
        var friday = new DateOnly(2026, 12, 18);
        Assert.Multiple(() =>
        {
            Assert.That(WeeklyReview.TargetWeek(friday), Is.EqualTo("2026-W52"), "from Thursday, next week");
            Assert.That(WeeklyReview.TargetWeek(new DateOnly(2026, 12, 15)), Is.EqualTo("2026-W51"));
            Assert.That(WeeklyReview.ParseReply("1. Chiudere il login\n2) Sentire Marco\n- Rilascio | beta\n4. troppo"),
                Is.EqualTo(new[] { "Chiudere il login", "Sentire Marco", "Rilascio | beta" }));
            Assert.That(WeeklyReview.ParseReply("a uno; b due"), Is.EqualTo(new[] { "a uno", "b due" }));
        });

        var note = WeeklyReview.Template + WeeklyReview.Format("2026-W51", ["Chiudere il login", "Rilascio | beta"]) + "\n";
        var last = WeeklyReview.Parse(note).Single();
        Assert.That(last.Items, Is.EqualTo(new[] { "Chiudere il login", "Rilascio / beta" }));

        var risks = Risks.Parse(Risks.Format(friday, "Server giù", 2, 3, null, null, null, Risks.Happened));
        var pending = PendingDecisions.Parse(PendingDecisions.Format(friday, "Rilasciare venerdì?", "Giulia", friday.AddDays(3), null, null, null));
        var commitments = new[] { new SaidEntry(friday.AddDays(-3), "Marco", SaidKind.Impegno, "manda le specifiche", null, friday.AddDays(-1), false, "Registro.md", 1) };
        var health = ProjectHealth.Signals(new HealthInputs(risks, pending, commitments, "Dennis", 0, 0, 0, 0, null), friday);
        var text = WeeklyReview.Build(friday, health, [("2026-W50", ProjectHealthLevel.Yellow), ("2026-W51", ProjectHealthLevel.Red)], last, risks, pending, [],
            commitments, "Dennis", new CapacityCheck(70, 60, 1, 3));

        Assert.That(text, Does.Contain("stato **rosso**").And.Contain("giallo → rosso")
            .And.Contain("1. Chiudere il login").And.Contain("Server giù — è successo, senza mitigazione")
            .And.Contain("Rilasciare venerdì? — decide Giulia").And.Contain("Marco: manda le specifiche — scaduto il")
            .And.Contain("70 ore promesse").And.Contain("3 priorità della prossima settimana"));
    }
}