using Buddy.Core.Vault;

namespace Buddy.Core.Tests;

public class PeopleBookTests
{
    private string _root = "";
    private string _vault = "";
    private string _shared = "";

    [SetUp]
    public void SetUp()
    {
        _root = Directory.CreateTempSubdirectory("buddy-people-").FullName;
        _vault = Directory.CreateDirectory(Path.Combine(_root, "Shard", "GestioPro")).FullName;
        _shared = Directory.CreateDirectory(Path.Combine(_root, "Shard", "Comune")).FullName;
    }

    [TearDown]
    public void TearDown() => Directory.Delete(_root, recursive: true);

    private PeopleBook Load() =>
        PeopleBook.Load(Directory.EnumerateFiles(_vault, "*.md", SearchOption.AllDirectories)
            .Select(f => new VaultNote(Path.GetRelativePath(_vault, f), File.ReadAllText(f))), _vault, _shared);

    [Test]
    public void Project_and_shared_people_are_one_list_and_the_project_wins()
    {
        File.WriteAllText(Path.Combine(_vault, "Persone.md"), "# Persone\n\n## Mario Rossi\n- **Compito:** DBA del progetto\n");
        File.WriteAllText(Path.Combine(_shared, "Persone.md"), "# Persone\n\n## Simone Bianchi\n- **Compito:** CEO\n\n## Mario Rossi\n- **Compito:** DBA\n");

        var book = Load();

        Assert.That(book.All.Select(p => p.Name), Is.EqualTo(new[] { "Mario Rossi", "Simone Bianchi" }));
        Assert.That(book.Find("Mario Rossi")!.Role, Is.EqualTo("DBA del progetto"));
        Assert.That(book.IsShared(book.Find("Simone Bianchi")!), Is.True);
        Assert.That(book.IsShared(book.Find("Mario Rossi")!), Is.False);
        Assert.That(book.FileOf("Simone"), Is.EqualTo(Path.Combine(_shared, "Persone.md")), "a change goes where the person is written");
        Assert.That(book.FileOf("Mario Rossi"), Is.EqualTo(Path.Combine(_vault, "Persone.md")));
        Assert.That(book.NewPersonFile, Is.EqualTo(Path.Combine(_vault, "Persone.md")));
    }

    [Test]
    public void Without_a_project_note_new_people_go_to_the_shared_one()
    {
        File.WriteAllText(Path.Combine(_shared, "Persone.md"), "# Persone\n\n## Simone Bianchi\n- **Compito:** CEO\n");

        var book = Load();

        Assert.That(book.Exists, Is.True);
        Assert.That(book.ProjectFile, Is.Null);
        Assert.That(book.NewPersonFile, Is.EqualTo(Path.Combine(_shared, "Persone.md")));

        People.Add(book.NewPersonFile, People.Format("Chicca", "", "tester", "", ""));
        Assert.That(Load().All.Select(p => p.Name), Is.EquivalentTo(new[] { "Chicca", "Simone Bianchi" }));
        Assert.That(People.MarkContacted(Load().FileOf("Simone")!, "Simone", new DateOnly(2026, 12, 14))?.LastContact,
            Is.EqualTo(new DateOnly(2026, 12, 14)));
    }

    [Test]
    public void Without_any_note_a_new_one_is_made_in_the_project()
    {
        var book = PeopleBook.Load([], _vault, null);

        Assert.That(book.Exists, Is.False);
        Assert.That(book.All, Is.Empty);
        Assert.That(book.NewPersonFile, Is.EqualTo(Path.Combine(_vault, "Persone.md")));
    }

    [Test]
    public void A_shared_folder_that_is_the_vault_is_not_read_twice()
    {
        File.WriteAllText(Path.Combine(_vault, "Persone.md"), "# Persone\n\n## Mario Rossi\n");

        var book = PeopleBook.Load([new VaultNote("Persone.md", File.ReadAllText(Path.Combine(_vault, "Persone.md")))], _vault, _vault);

        Assert.That(book.SharedFile, Is.Null);
        Assert.That(book.All, Has.Count.EqualTo(1));
    }
}
