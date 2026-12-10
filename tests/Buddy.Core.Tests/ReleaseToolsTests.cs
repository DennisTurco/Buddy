using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using Buddy.Core.Vault;
using Microsoft.Extensions.Options;

namespace Buddy.Core.Tests;

/// <summary>Backups with a password and their restore, the bug report's scrubbing, the release check, the vault index.</summary>
public class ReleaseToolsTests
{
    private string _root = "";

    [SetUp]
    public void SetUp() => _root = Directory.CreateTempSubdirectory("buddy-release-tools-").FullName;

    [TearDown]
    public void TearDown()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
            // the vault watcher may hold the folder for a moment
        }
    }

    [Test]
    public void A_locked_backup_opens_only_with_its_password()
    {
        var zip = Path.Combine(_root, "b.zip");
        using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
        {
            using var writer = new StreamWriter(archive.CreateEntry("diario/Profilo.md").Open());
            writer.Write("lite con Mario");
        }

        var locked = Path.Combine(_root, "b" + BackupCrypto.Extension);
        BackupCrypto.Encrypt(zip, locked, "cavallo batteria");

        Assert.That(BackupCrypto.IsEncrypted(locked), Is.True);
        Assert.That(BackupCrypto.IsEncrypted(zip), Is.False);
        Assert.That(File.ReadAllText(locked), Does.Not.Contain("Mario"));
        Assert.That(BackupCrypto.Decrypt(locked, "cavallo batteria"), Is.EqualTo(File.ReadAllBytes(zip)));
        Assert.Throws(Is.InstanceOf<CryptographicException>(), () => BackupCrypto.Decrypt(locked, "sbagliata"));
    }

    [Test]
    public void A_restore_waits_for_the_next_start_and_keeps_the_data_it_replaces()
    {
        var data = Path.Combine(_root, "data");
        var journal = Path.Combine(_root, "diario");
        Directory.CreateDirectory(data);
        Directory.CreateDirectory(journal);
        var settings = JsonSerializer.Serialize(new { Buddy = new { Mentor = new { JournalPath = journal } } });
        File.WriteAllText(Path.Combine(data, "appsettings.json"), settings);
        File.WriteAllText(Path.Combine(data, "usage.json"), "nuovo");
        File.WriteAllText(Path.Combine(journal, "Profilo.md"), "salvato");

        var backup = Path.Combine(_root, "backup.zip");
        Backup.Create(data, journal, backup);
        var locked = Path.Combine(_root, "backup" + BackupCrypto.Extension);
        BackupCrypto.Encrypt(backup, locked, "pw");

        File.WriteAllText(Path.Combine(data, "usage.json"), "cambiato dopo");
        File.WriteAllText(Path.Combine(journal, "Profilo.md"), "cambiato dopo");

        Assert.Throws(Is.InstanceOf<CryptographicException>(), () => Backup.StageRestore(locked, "no", data));
        Assert.That(Backup.StageRestore(locked, "pw", data), Is.EqualTo(3));
        Assert.That(File.ReadAllText(Path.Combine(data, "usage.json")), Is.EqualTo("cambiato dopo"), "nothing changes before the restart");

        var said = Backup.ApplyPendingRestore(data, new DateTime(2026, 12, 10, 9, 0, 0));
        Assert.That(said, Does.StartWith("Ripristinati 3 file"));
        Assert.That(File.ReadAllText(Path.Combine(data, "usage.json")), Is.EqualTo("nuovo"));
        Assert.That(File.ReadAllText(Path.Combine(journal, "Profilo.md")), Is.EqualTo("salvato"));
        Assert.That(File.Exists(Path.Combine(data, "prima-del-ripristino-2026-12-10-0900.zip")), Is.True);
        Assert.That(Directory.Exists(Path.Combine(data, Backup.PendingFolder)), Is.False);
        Assert.That(Backup.ApplyPendingRestore(data, DateTime.Now), Is.Null, "only once");

        var other = Path.Combine(_root, "other.zip");
        using (var archive = ZipFile.Open(other, ZipArchiveMode.Create))
        {
            archive.CreateEntry("x.txt");
        }

        Assert.Throws<InvalidDataException>(() => Backup.StageRestore(other, null, data));
    }

    [Test]
    public void The_bug_report_leaves_out_paths_names_emails_and_keys()
    {
        var settings = new BuddySettings
        {
            ProjectPath = @"C:\Users\mrossi\Vault\Progetti\Portale",
            Mentor = { UserName = "Mario", JournalPath = "/home/mrossi/Diario" },
        };
        var log = new[]
        {
            "10:00:01 INF partito",
            @"10:00:02 WRN nota non letta C:\Users\mrossi\Vault\Progetti\Portale\To-Do.md",
            "10:00:03 ERR token sk-ant-api03-abcdefghijklmnopqrstuvwxyz0123456789 rifiutato per mario.rossi@acme.it",
            "10:00:04 ERR /home/mrossi/Diario/Profilo.md: Mario non trovato",
        };

        var report = IssueReport.Build(settings, "Mario: crash aprendo la bacheca", log, "1.4.0");

        Assert.That(report, Does.Contain("<progetto>").And.Contain("<diario>").And.Contain("<email>").And.Contain("<chiave>").And.Contain("<utente>"));
        Assert.That(report, Does.Not.Contain("mrossi").And.Not.Contain("acme").And.Not.Contain("abcdefghijklmnop").And.Not.Contain("Mario"));
        Assert.That(report, Does.Not.Contain("partito"), "only warnings and errors");
        Assert.That(report, Does.Contain("Buddy 1.4.0"));
    }

    [TestCase("v1.5.0", false, "1.5.0")]
    [TestCase("v1.4.0", false, null)]
    [TestCase("v1.3.9", false, null)]
    [TestCase("v2.0.0", true, null)]
    [TestCase("nightly", false, null)]
    public void Only_a_newer_final_release_is_announced(string tag, bool prerelease, string? expected)
    {
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(new { tag_name = tag, prerelease, draft = false, html_url = "https://github.com/o/r/releases/tag/" + tag }));
        var release = ReleaseCheck.Parse(json.RootElement, new Version(1, 4, 0, 0));
        Assert.That(release?.Version.ToString(3), Is.EqualTo(expected));
    }

    [Test]
    public async Task The_vault_index_reads_again_only_the_note_that_changed()
    {
        var vault = Path.Combine(_root, "vault");
        Directory.CreateDirectory(Path.Combine(vault, "sub"));
        File.WriteAllText(Path.Combine(vault, "a.md"), "uno");
        File.WriteAllText(Path.Combine(vault, "sub", "b.md"), "due");
        using var index = new VaultIndex(Options.Create(new BuddySettings { ProjectPath = vault }));
        var before = index.Notes;
        var b = before.Single(n => n.Title == "b");

        File.WriteAllText(Path.Combine(vault, "a.md"), "uno, cambiato");
        File.WriteAllText(Path.Combine(vault, "c.md"), "tre");
        var after = await UntilAsync(() => index.Notes, notes => notes.Count == 3 && notes.Any(n => n.Content == "uno, cambiato"));

        Assert.That(after.Single(n => n.Title == "a").Content, Is.EqualTo("uno, cambiato"));
        Assert.That(after.Single(n => n.Title == "b"), Is.SameAs(b), "an unchanged note is not read again");

        File.Delete(Path.Combine(vault, "c.md"));
        await UntilAsync(() => index.Notes, notes => notes.Count == 2);

        Directory.Move(Path.Combine(vault, "sub"), Path.Combine(vault, "altro"));
        index.Refresh(); // a renamed folder: everything again (the watcher filters notes, not folders)
        Assert.That(index.Notes.Single(n => n.Title == "b").RelativePath, Is.EqualTo(Path.Combine("altro", "b.md")));
    }

    private static async Task<T> UntilAsync<T>(Func<T> read, Func<T, bool> done)
    {
        var until = DateTime.UtcNow.AddSeconds(5);
        var value = read();
        while (!done(value) && DateTime.UtcNow < until)
        {
            await Task.Delay(50);
            value = read();
        }

        Assert.That(done(value), Is.True, "the watcher did not report the change in time");
        return value;
    }
}
