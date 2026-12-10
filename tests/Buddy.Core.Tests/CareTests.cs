using Buddy.Core.Chat;
using Buddy.Core.Claude;
using Buddy.Core.Mentor;
using Buddy.Core.Vault;

namespace Buddy.Core.Tests;

/// <summary>Privacy of the notes about people, the mentor's limits and ratings, feature usage and costs per feature.</summary>
public class CareTests
{
    private string _root = "";

    [SetUp]
    public void SetUp() => _root = Directory.CreateTempSubdirectory("buddy-care-").FullName;

    [TearDown]
    public void TearDown()
    {
        // Git writes its objects read-only, and Directory.Delete refuses those on Windows.
        foreach (var file in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories))
        {
            File.SetAttributes(file, FileAttributes.Normal);
        }

        Directory.Delete(_root, recursive: true);
    }

    [TestCase("Episodi.md", true)]
    [TestCase("vault/Persone.md", true)]
    [TestCase("notes/Trascrizioni/2026-11-24 Rilascio.md", true)]
    [TestCase("Diario/2026-12-10.md", true)]
    [TestCase("src/People.cs", false)]
    [TestCase("docs/Episodi-del-progetto.md", false)]
    public void Private_notes_are_never_committed(string path, bool excluded) =>
        Assert.That(PrivateNotes.CommitRules.Any(rule => AssistantCommands.MatchesRule(path, rule)), Is.EqualTo(excluded));

    [Test]
    public void A_vault_inside_the_repository_and_episodes_without_a_journal_are_warned_about()
    {
        var repo = Path.Combine(_root, "repo");
        var vault = Path.Combine(repo, "docs", "vault");
        Directory.CreateDirectory(vault);
        File.WriteAllText(Path.Combine(vault, Episodes.FileName), Episodes.Header);
        var settings = new BuddySettings { ProjectPath = vault };

        var warnings = PrivateNotes.Warnings(settings, repo);

        Assert.That(warnings, Has.Count.EqualTo(2));
        Assert.That(warnings[0], Does.Contain("cartella del diario"));
        Assert.That(warnings[1], Does.Contain("dentro il repository"));
    }

    [Test]
    public void A_synced_folder_is_recognised()
    {
        Assert.That(PrivateNotes.SyncFolder(@"C:\Users\me\OneDrive - Azienda\Buddy"), Is.EqualTo("OneDrive"));
        Assert.That(PrivateNotes.SyncFolder("/home/me/Dropbox/diario"), Is.EqualTo("Dropbox"));
        Assert.That(PrivateNotes.SyncFolder("/home/me/Documenti/diario"), Is.Null);
    }

    [Test]
    public void Old_episodes_are_removed_and_the_recent_ones_kept()
    {
        var path = Path.Combine(_root, Episodes.FileName);
        Episodes.Add(path, new Episode(new DateOnly(2024, 3, 1), "Vecchio", ["Mario"], "fatti", "", "", "", [], ""));
        Episodes.Add(path, new Episode(new DateOnly(2026, 11, 20), "Recente", ["Anna"], "fatti", "", "", "", [], ""));

        var removed = Episodes.RemoveOlderThan(path, new DateOnly(2025, 12, 10));

        Assert.That(removed, Is.EqualTo(1));
        var left = Episodes.Read(path);
        Assert.That(left.Select(e => e.Title), Is.EqualTo(new[] { "Recente" }));
        Assert.That(File.ReadAllText(path), Does.StartWith("# Episodi"));
    }

    [Test]
    public void The_tip_of_the_day_is_a_feature_never_used_and_simple_mode_skips_the_advanced_ones()
    {
        var usage = new FeatureUsage(null);
        var day = new DateOnly(2026, 12, 10);
        foreach (var feature in FeatureCatalog.All.Where(f => !f.Advanced).Skip(1))
        {
            usage.Record(feature.Keys[0], day);
        }

        var left = FeatureCatalog.All.First(f => !f.Advanced);
        Assert.That(usage.TipFor(day, [], simpleMode: true), Is.EqualTo(left));
        Assert.That(usage.TipFor(day, [left.Id], simpleMode: true), Is.Null);
        Assert.That(usage.TipFor(day, [left.Id], simpleMode: false)!.Advanced, Is.True);
    }

    [Test]
    public void The_usage_report_separates_used_stale_and_never_tried()
    {
        var usage = new FeatureUsage(Path.Combine(_root, "usage.json"));
        usage.Record("/focus", new DateOnly(2026, 12, 9));
        usage.Record("/uso", new DateOnly(2026, 6, 1));

        var report = new FeatureUsage(Path.Combine(_root, "usage.json")).Report(new DateOnly(2026, 12, 10));

        Assert.That(report, Does.Contain("Blocco di focus: 1 volta"));
        Assert.That(report, Does.Contain("Non le usi da più di 60 giorni"));
        Assert.That(report, Does.Contain("Mai provate"));
    }

    [Test]
    public void The_daily_limit_leaves_out_check_in_check_out_and_retro()
    {
        Assert.That(MentorService.IsInterruption(MentorEvent.CheckIn), Is.False);
        Assert.That(MentorService.IsInterruption(MentorEvent.Retro), Is.False);
        Assert.That(MentorService.IsInterruption(MentorEvent.Pill), Is.True);
        Assert.That(MentorService.IsInterruption(MentorEvent.Break), Is.True);
    }

    [Test]
    public void A_kind_is_unwelcome_only_with_clearly_more_thumbs_down()
    {
        Assert.That(new MentorFeedback { Up = 0, Down = 2 }.Unwelcome, Is.False);
        Assert.That(new MentorFeedback { Up = 1, Down = 3 }.Unwelcome, Is.True);
        Assert.That(new MentorFeedback { Up = 2, Down = 4 }.Unwelcome, Is.False);
    }

    [Test]
    public void The_one_shot_json_gives_answer_and_cost_and_plain_text_still_works()
    {
        var (text, cost, isError) = ClaudeOneShot.ParseOutput("""{"type":"result","is_error":false,"result":"Fatto.","total_cost_usd":0.0123}""");
        Assert.That((text, cost, isError), Is.EqualTo(("Fatto.", 0.0123m, false)));

        Assert.That(ClaudeOneShot.ParseOutput("solo testo"), Is.EqualTo(("solo testo", (decimal?)null, false)));
        Assert.That(ClaudeOneShot.ParseOutput("""{"is_error":true,"result":"Errore"}""").IsError, Is.True);
    }

    [Test]
    public void Spending_is_counted_per_feature_with_background_calls_apart_from_chat_turns()
    {
        var usage = new ClaudeUsage();
        usage.AddTurn(0.30m, "opus", Request("/lavora NUSR-1"));
        usage.AddTurn(0.10m, "opus", Request("spiegami questo errore"));
        usage.AddBackground(0.05m, "trascrizioni");

        var features = usage.FeaturesIn(DateOnly.FromDateTime(DateTime.Now)).ToDictionary(f => f.Feature, f => f.Stat.Cost);
        Assert.That(features, Is.EqualTo(new Dictionary<string, decimal> { ["/lavora"] = 0.30m, ["chat"] = 0.10m, ["trascrizioni"] = 0.05m }));
        Assert.That(usage.TodayCost, Is.EqualTo(0.45m));
        Assert.That(usage.TodayTurns, Is.EqualTo(2));
        Assert.That(usage.Describe(), Does.Contain("Questo mese per funzione"));
    }

    [Test]
    public async Task The_commit_diff_leaves_the_private_notes_out()
    {
        var repoPath = Path.Combine(_root, "repo");
        Directory.CreateDirectory(repoPath);
        void Git(params string[] args)
        {
            var start = new System.Diagnostics.ProcessStartInfo("git") { WorkingDirectory = repoPath, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var a in args)
            {
                start.ArgumentList.Add(a);
            }

            using var p = System.Diagnostics.Process.Start(start)!;
            p.WaitForExit();
        }

        Git("init", "-q");
        Git("config", "user.email", "test@example.com");
        Git("config", "user.name", "Test");
        File.WriteAllText(Path.Combine(repoPath, "a.cs"), "class A {}\n");
        File.WriteAllText(Path.Combine(repoPath, Episodes.FileName), "# Episodi\n");
        Git("add", ".");
        Git("commit", "-q", "-m", "inizio");
        File.WriteAllText(Path.Combine(repoPath, "a.cs"), "class A { int B; }\n");
        File.WriteAllText(Path.Combine(repoPath, Episodes.FileName), "# Episodi\n\nlite con Mario\n");
        File.WriteAllText(Path.Combine(repoPath, "Profilo.md"), "segreto\n");

        var settings = new BuddySettings { Repo = { Path = repoPath } };
        var commands = new AssistantCommands(new VaultIndex(Microsoft.Extensions.Options.Options.Create(settings)),
            new Repo.GitRepo(Microsoft.Extensions.Options.Options.Create(settings), TimeProvider.System), Microsoft.Extensions.Options.Options.Create(settings));
        var (prompt, _) = await commands.CommitPromptAsync(null);

        Assert.That(prompt, Does.Contain("int B"));
        Assert.That(prompt, Does.Not.Contain("lite con Mario"));
        Assert.That(prompt, Does.Not.Contain("Profilo.md"));
    }

    [Test]
    public void The_backup_zips_the_journal_and_keeps_the_last_ones()
    {
        var journal = Path.Combine(_root, "diario");
        Directory.CreateDirectory(Path.Combine(journal, "Diario"));
        File.WriteAllText(Path.Combine(journal, "Profilo.md"), "profilo");
        File.WriteAllText(Path.Combine(journal, "Diario", "2026-12-10.md"), "oggi");
        var settings = new BuddySettings { ProjectPath = Path.Combine(_root, "vault"), Mentor = { JournalPath = journal } };
        var backups = Path.Combine(_root, "backups");

        for (var i = 0; i < JournalBackup.Kept + 2; i++)
        {
            JournalBackup.Create(settings, backups, new DateTime(2026, 12, 1).AddHours(i));
        }

        var (zip, files) = JournalBackup.Create(settings, backups, new DateTime(2026, 12, 10, 14, 30, 0));
        Assert.That(files, Is.EqualTo(2));
        using var archive = System.IO.Compression.ZipFile.OpenRead(zip);
        Assert.That(archive.Entries.Select(e => e.FullName).Order(), Is.EqualTo(new[] { "diario/Diario/2026-12-10.md", "diario/Profilo.md" }));
        Assert.That(Directory.GetFiles(backups, "*.zip"), Has.Length.EqualTo(JournalBackup.Kept));
    }

    [Test]
    public void The_example_project_fills_the_board_and_never_touches_a_folder_in_use()
    {
        var folder = Path.Combine(_root, "Progetti", ExampleProject.Name);
        ExampleProject.Create(folder, new DateOnly(2026, 12, 10));

        var settings = new BuddySettings { ProjectPath = folder };
        var vault = new VaultIndex(Microsoft.Extensions.Options.Options.Create(settings));
        var board = ProjectBoard.Load(vault, settings.TaskIdPattern);
        var ids = board.Columns.SelectMany(c => c.Items).Select(i => i.Id).Where(i => i is not null).ToList();
        Assert.That(ids, Is.SupersetOf(new[] { "T-001", "T-002", "T-003", "T-004" }));

        var people = People.Parse(File.ReadAllText(Directory.GetFiles(folder, "Persone.md", SearchOption.AllDirectories)[0]));
        Assert.That(people.Select(p => p.Name), Is.EquivalentTo(new[] { "Giulia Verdi", "Marco Neri" }));

        Assert.Throws<IOException>(() => ExampleProject.Create(folder, new DateOnly(2026, 12, 10)));
    }

    private static RequestRecord Request(string text) =>
        new(DateTimeOffset.Now, RequestRecord.Shorten(text), "opus", 0, 1, 1, 0, 0, 0, 0, TokenSplit.Empty);
}
