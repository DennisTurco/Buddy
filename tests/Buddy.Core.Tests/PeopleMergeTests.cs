using Buddy.Core.Vault;

namespace Buddy.Core.Tests;

public class PeopleMergeTests
{
    private string _root = "";

    [SetUp]
    public void SetUp() => _root = Directory.CreateTempSubdirectory("buddy-people-").FullName;

    [TearDown]
    public void TearDown() => Directory.Delete(_root, recursive: true);

    private string Write(string text)
    {
        var path = Path.Combine(_root, "Persone.md");
        File.WriteAllText(path, text);
        return path;
    }

    [Test]
    public void Merging_makes_the_duplicate_an_alias_and_joins_the_fields()
    {
        var path = Write("# Persone\r\n\r\n## Mario Rossi\r\n\r\n- **Compito:** DBA\r\n- **Note:** Non il venerdì.\r\n- **Sentita:** 2026-11-10\r\n\r\n"
                         + "## mrossi-dev\r\n\r\n- **Soprannome:** Rox\r\n- **Descrizione:** le migrazioni\r\n- **Rapporto:** buono\r\n"
                         + "- **Note:** Non il venerdì.\r\n- **Sentita:** 2026-11-20\r\n\r\n## Zeno Verdi\r\n\r\n- **Compito:** PO\r\n");

        People.EnsureIds(path);
        var merged = People.Merge(path, "Mario Rossi", "mrossi-dev");
        Assert.That(merged.Ids, Is.EqualTo(new[] { "mario-rossi", "mrossi-dev" }), "the duplicate's id follows the kept card");

        Assert.That(merged.Nicknames, Is.EqualTo(new[] { "mrossi-dev", "Rox" }));
        Assert.That(merged.Role, Is.EqualTo("DBA"));
        Assert.That(merged.Description, Is.EqualTo("le migrazioni"));
        Assert.That(merged.Relationship, Is.EqualTo("buono"));
        Assert.That(merged.Notes, Is.EqualTo("Non il venerdì."));
        Assert.That(merged.LastContact, Is.EqualTo(new DateOnly(2026, 11, 20)));

        var text = File.ReadAllText(path);
        Assert.That(text, Does.Not.Contain("## mrossi-dev"));
        Assert.That(text, Does.Contain("\r\n\r\n## Zeno Verdi\r\n"), "the rest of the note and its line endings stay");
        var people = People.Parse(text);
        Assert.That(people.Select(p => p.Name), Is.EqualTo(new[] { "Mario Rossi", "Zeno Verdi" }));
        Assert.That(People.Find(people, "mrossi-dev")?.Name, Is.EqualTo("Mario Rossi"), "the old name now finds the kept card");
        Assert.That(People.EnsureExists(path, "mrossi-dev", "dal task X-1", new DateOnly(2026, 12, 1)), Is.Null, "and it is not added again");
    }

    [Test]
    public void Merging_into_the_last_section_and_different_notes_become_a_list()
    {
        var path = Write("# Persone\n\n## dturco\n\n- **Note:** usa GitHub\n\n## Dennis Turco\n\n- **Note:** preferisce Teams\n");

        People.Merge(path, "Dennis Turco", "dturco");

        var text = File.ReadAllText(path);
        Assert.That(text, Is.EqualTo("# Persone\n\n## Dennis Turco\n\n- **Id:** dennis-turco\n- **Soprannome:** dturco\n- **Note:**\n  - preferisce Teams\n  - usa GitHub\n"));
        Assert.Throws<IOException>(() => People.Merge(path, "Dennis Turco", "dturco"), "the duplicate is an alias now: the same person");
        Assert.Throws<IOException>(() => People.Merge(path, "Dennis Turco", "Nessuno"));
    }

    [Test]
    public void Aliases_are_added_once_and_refused_when_they_belong_to_someone_else()
    {
        var path = Write("# Persone\n\n## Mario Rossi\n\n- **Soprannome:** Rox\n\n## Zeno Verdi\n\n- **Compito:** PO\n");

        var person = People.AddAliases(path, "Rox", "mrossi-dev, rox, Mario Rossi, MR");

        Assert.That(person!.Nicknames, Is.EqualTo(new[] { "Rox", "mrossi-dev", "MR" }));
        Assert.Throws<IOException>(() => People.AddAliases(path, "Mario Rossi", "Zeno Verdi"));
        Assert.That(People.AddAliases(path, "Nessuno", "x"), Is.Null);
        Assert.That(People.Parse("## Anna\n\n- **Alias:** annab, Annina\n")[0].Nicknames, Is.EqualTo(new[] { "annab", "Annina" }));
    }

    [Test]
    public void Everyone_gets_a_unique_id_that_survives_a_rename()
    {
        var path = Write("# Persone\n\n> ## Esempio\n\n## Mario Rossi\n- **Compito:** DBA\n\n## Mário Rossi\n\n## Zeno\n");

        Assert.That(People.EnsureIds(path), Is.True);
        Assert.That(People.EnsureIds(path), Is.False, "only once");
        var text = File.ReadAllText(path);
        Assert.That(text, Is.EqualTo("# Persone\n\n> ## Esempio\n\n## Mario Rossi\n\n- **Id:** mario-rossi\n- **Compito:** DBA\n\n"
                                     + "## Mário Rossi\n\n- **Id:** mario-rossi-2\n\n## Zeno\n\n- **Id:** zeno\n"));

        var mario = People.Find(People.Parse(text), "mario-rossi")!;
        People.Update(path, mario.Id, mario.Fields with { Name = "Mario Rossi Jr" }, expected: mario.Raw);
        var people = People.Parse(File.ReadAllText(path));
        var renamed = People.Find(people, "mario-rossi")!;
        Assert.That(renamed.Name, Is.EqualTo("Mario Rossi Jr"));
        Assert.That(renamed.Nicknames, Does.Contain("Mario Rossi"), "the old name still finds them");
        Assert.That(People.Find(people, "Mário Rossi")?.Id, Is.EqualTo("mario-rossi-2"), "the namesake is not touched");
    }

    [Test]
    public void An_edit_based_on_an_old_version_of_the_card_is_refused()
    {
        var path = Write("# Persone\n\n## Mario Rossi\n\n- **Id:** mario-rossi\n- **Compito:** DBA\n");
        var opened = People.Parse(File.ReadAllText(path))[0];

        People.ApplyChange(path, "Mario Rossi", "note", "aggiungi", "preferisce Teams"); // the mentor, while the form is open

        Assert.Throws<VaultConflictException>(() => People.Update(path, opened.Id, opened.Fields with { Role = "PO" }, expected: opened.Raw));
        Assert.That(People.Parse(File.ReadAllText(path))[0].Notes, Is.EqualTo("preferisce Teams"), "nothing lost");
    }

    [Test]
    public void Two_cards_with_the_same_heading_and_no_id_are_not_guessed()
    {
        var path = Write("# Persone\n\n## Anna\n\n- **Compito:** QA\n\n## Anna\n\n- **Compito:** PO\n");
        var text = File.ReadAllText(path);

        Assert.Throws<IOException>(() => People.MarkContacted(path, "Anna", new DateOnly(2026, 12, 1)));
        Assert.That(File.ReadAllText(path), Is.EqualTo(text));
    }

    [Test]
    public void Likely_duplicates_are_found_by_alias_or_squeezed_name()
    {
        var people = People.Parse("## Mario Rossi\n\n## mario.rossi\n\n## Chiara\n\n## Chiara Bianchi\n\n## Mario Bianchi\n\n## Zeno\n\n- **Soprannome:** zv\n\n## zv\n");

        var pairs = People.LikelyDuplicates(people).Select(d => $"{d.First.Name}|{d.Second.Name}").ToList();

        Assert.That(pairs, Is.EquivalentTo(new[] { "Chiara|Chiara Bianchi", "Mario Rossi|mario.rossi", "Zeno|zv" }));
    }
}
