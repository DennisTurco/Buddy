using System.IO.Compression;

namespace Buddy.Core.Tests;

/// <summary>"Esporta backup…": the data folder and the journal in a zip, without secrets, models, caches and logs.</summary>
public class BackupTests
{
    private string _root = "";

    [SetUp]
    public void SetUp() => _root = Directory.CreateTempSubdirectory("buddy-backup-").FullName;

    [TearDown]
    public void TearDown() => Directory.Delete(_root, recursive: true);

    private string Write(string relative, string text = "x")
    {
        var path = Path.Combine(_root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    [Test]
    public void The_data_and_the_journal_go_in_the_zip_without_secrets_models_and_caches()
    {
        Write("data/appsettings.json", "{}");
        Write("data/conversations/2026-12-03.json", "{}");
        Write("data/routes.jsonl");
        Write("data/jira-token", "segreto");
        Write("data/azure-devops-token", "segreto");
        Write("data/models/ggml-small.bin", new string('0', 1000));
        Write("data/logs/buddy.log");
        Write("data/embeddings.json");
        Write("data/state.json.tmp");
        Write("journal/2026-12-03.md", "# diario");
        Write("journal/.obsidian/app.json");
        var zip = Path.Combine(_root, "out", "backup.zip");
        Directory.CreateDirectory(Path.GetDirectoryName(zip)!);

        var result = Backup.Create(Path.Combine(_root, "data"), Path.Combine(_root, "journal"), zip);

        using var archive = ZipFile.OpenRead(zip);
        var names = archive.Entries.Select(e => e.FullName).Order().ToList();
        Assert.That(names, Is.EqualTo(new[]
        {
            "dati/appsettings.json", "dati/conversations/2026-12-03.json", "dati/routes.jsonl", "diario/2026-12-03.md", "LEGGIMI.txt",
        }.Order()));
        Assert.That(result.Files, Is.EqualTo(4));
        Assert.That(File.Exists(zip + ".tmp"), Is.False);
    }

    [Test]
    public void A_journal_inside_the_data_folder_is_not_copied_twice_and_a_missing_one_is_skipped()
    {
        Write("data/journal/note.md");

        var inside = Backup.Create(Path.Combine(_root, "data"), Path.Combine(_root, "data", "journal"), Path.Combine(_root, "a.zip"));
        var missing = Backup.Create(Path.Combine(_root, "data"), Path.Combine(_root, "nowhere"), Path.Combine(_root, "b.zip"));

        Assert.That(inside.Files, Is.EqualTo(1));
        Assert.That(missing.Sources, Has.Count.EqualTo(1));
        Assert.That(Backup.FileName(new DateTime(2026, 12, 3)), Is.EqualTo("buddy-backup-2026-12-03.zip"));
    }
}
