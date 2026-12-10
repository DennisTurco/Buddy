using Buddy.Core.Chat;
using Buddy.Core.Claude;
using Buddy.Core.Mentor;
using Buddy.Core.Repo;
using Buddy.Core.Vault;
using Microsoft.Extensions.Options;

namespace Buddy.Core.Tests;

/// <summary>"Rapporto" and "Come comunicare" in the journal's private note instead of the (maybe shared) Persone note.</summary>
[NonParallelizable] // People.PrivatePath and AiChanges.Folder are static
public class PeoplePrivateTests
{
    private string _root = "";
    private string _people = "";
    private string _private = "";

    [SetUp]
    public void SetUp()
    {
        _root = Directory.CreateTempSubdirectory("buddy-people-private-").FullName;
        _people = Path.Combine(_root, "vault", "Persone.md");
        Directory.CreateDirectory(Path.GetDirectoryName(_people)!);
        _private = People.PrivatePathFor(Path.Combine(_root, "diario"))!;
        People.PrivatePath = _private;
    }

    [TearDown]
    public void TearDown()
    {
        People.PrivatePath = null;
        AiChanges.Folder = null;
        Directory.Delete(_root, recursive: true);
    }

    private const string Shared =
        "# Persone\n\n> ## Esempio\n> - **Rapporto:** buono\n\n## Mario Rossi\n\n- **Id:** mario-rossi\n- **Compito:** DBA\n- **Rapporto:** delicato\n"
        + "- **Come comunicare:**\n  - per iscritto\n  - con i dati\n- **Note:** non il venerdì\n\n## Zeno Verdi\n\n- **Compito:** PO\n- **Rapporto:** buono\n";

    [Test]
    public void Without_a_journal_the_fields_stay_in_Persone()
    {
        People.PrivatePath = null;
        Assert.That(People.PrivatePathFor(" "), Is.Null);
        File.WriteAllText(_people, "# Persone\n\n## Mario Rossi\n\n- **Id:** mario-rossi\n- **Compito:** DBA\n");
        var mario = People.Parse(File.ReadAllText(_people)).Single();

        People.Update(_people, "mario-rossi", mario.Fields with { Relationship = "buono", Communication = "per iscritto" });

        Assert.That(File.ReadAllText(_people), Does.Contain("- **Rapporto:** buono\n- **Come comunicare:** per iscritto"));
        Assert.That(File.Exists(_private), Is.False);
        Assert.That(People.FileFor(_people, "rapporto"), Is.EqualTo(_people));
    }

    [Test]
    public void Parse_takes_the_fields_from_the_private_note_by_id_and_falls_back_on_Persone()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_private)!);
        File.WriteAllText(_private, People.PrivateHeader + "\n## Mario (vecchio nome)\n\n- **Id:** mario-rossi\n- **Rapporto:** ottimo\n");

        var people = People.Parse(Shared);
        var mario = People.Find(people, "Mario Rossi")!;
        Assert.That(mario.Relationship, Is.EqualTo("ottimo"), "the private note wins, matched by id whatever the heading");
        Assert.That(mario.Communication, Is.EqualTo("- per iscritto\n- con i dati"), "not in the private note: Persone's value");
        Assert.That(People.Find(people, "Zeno Verdi")!.Relationship, Is.EqualTo("buono"));
        Assert.That(mario.Raw, Does.Contain("- **Compito:** DBA"), "Raw is still the section of Persone");
    }

    [Test]
    public void Editing_a_card_writes_the_private_fields_in_the_journal_only()
    {
        File.WriteAllText(_people, "# Persone\n\n## Mario Rossi\n\n- **Id:** mario-rossi\n- **Compito:** DBA\n- **Rapporto:** buono\n");
        var mario = People.Parse(File.ReadAllText(_people)).Single();

        People.Update(_people, "mario-rossi", mario.Fields with { Relationship = "delicato", Communication = "per iscritto\ncon i dati" }, expected: mario.Raw);

        var shared = File.ReadAllText(_people);
        Assert.That(shared, Does.Not.Contain("Rapporto").And.Not.Contain("Come comunicare"));
        Assert.That(shared, Does.Contain("- **Compito:** DBA"));
        Assert.That(File.ReadAllText(_private), Is.EqualTo(People.PrivateHeader
            + "\n## Mario Rossi\n\n- **Id:** mario-rossi\n- **Rapporto:** delicato\n- **Come comunicare:**\n  - per iscritto\n  - con i dati\n"));

        var read = People.Parse(shared).Single();
        Assert.That((read.Relationship, read.Communication), Is.EqualTo(("delicato", "- per iscritto\n- con i dati")));

        // Both emptied: the entry goes.
        People.Update(_people, "mario-rossi", read.Fields with { Relationship = "", Communication = "" });
        Assert.That(File.ReadAllText(_private), Does.Not.Contain("Mario"));
    }

    [Test]
    public void A_new_card_and_a_change_from_the_mentor_go_to_the_private_note()
    {
        People.Add(_people, People.Format(new PersonFields("Chiara Bianchi", "Chicca", "tester", "", "", "da costruire", "brevi", null)));
        Assert.That(File.ReadAllText(_people), Does.Contain("## Chiara Bianchi\n\n- **Id:** chiara-bianchi\n- **Soprannome:** Chicca").And.Not.Contain("Rapporto"));
        Assert.That(File.ReadAllText(_private), Does.Contain("## Chiara Bianchi\n\n- **Id:** chiara-bianchi\n- **Rapporto:** da costruire\n- **Come comunicare:** brevi"));

        Assert.That(People.FileFor(_people, "Come comunicare"), Is.EqualTo(_private));
        Assert.That(People.FileFor(_people, "note"), Is.EqualTo(_people));
        var before = File.ReadAllText(_people);
        var done = People.ApplyChange(_people, "Chicca", "come comunicare", "aggiungi", "con un esempio");
        Assert.That(done?.Before, Is.EqualTo("brevi"));
        Assert.That(File.ReadAllText(_people), Is.EqualTo(before), "Persone is not touched");
        Assert.That(People.Find(People.Parse(before), "Chicca")!.Communication, Is.EqualTo("- brevi\n- con un esempio"));
    }

    [Test]
    public void Merging_two_cards_joins_their_private_entries()
    {
        File.WriteAllText(_people, "# Persone\n\n## Mario Rossi\n\n- **Id:** mario-rossi\n- **Compito:** DBA\n\n## mrossi-dev\n\n- **Id:** mrossi-dev\n");
        Directory.CreateDirectory(Path.GetDirectoryName(_private)!);
        File.WriteAllText(_private, People.PrivateHeader + "\n## Mario Rossi\n\n- **Id:** mario-rossi\n- **Come comunicare:** per iscritto\n\n"
                                    + "## mrossi-dev\n\n- **Id:** mrossi-dev\n- **Rapporto:** buono\n- **Come comunicare:** con i dati\n");

        var merged = People.Merge(_people, "mario-rossi", "mrossi-dev");

        Assert.That((merged.Relationship, merged.Communication), Is.EqualTo(("buono", "- per iscritto\n- con i dati")));
        var entries = File.ReadAllText(_private);
        Assert.That(entries, Does.Contain("## Mario Rossi\n\n- **Id:** mario-rossi, mrossi-dev\n- **Rapporto:** buono"));
        Assert.That(entries, Does.Not.Contain("## mrossi-dev"), "the duplicate's entry is gone");
        Assert.That(File.ReadAllText(_people), Does.Not.Contain("Rapporto"));
    }

    [Test]
    public void The_move_copies_the_fields_to_the_journal_then_takes_them_out_of_Persone()
    {
        File.WriteAllText(_people, Shared.Replace("\n", "\r\n"));
        var before = People.Parse(File.ReadAllText(_people));
        Assert.That(People.HasSharedPrivateFields(Shared), Is.True);

        Assert.That(People.CopyToPrivate(_people), Is.EqualTo(new[] { "Mario Rossi", "Zeno Verdi" }));
        Assert.That(File.ReadAllText(_people), Is.EqualTo(Shared.Replace("\n", "\r\n")), "the first step only writes the private note");
        Assert.That(People.StripPrivateFields(_people), Is.True);

        var shared = File.ReadAllText(_people);
        Assert.That(shared, Is.EqualTo(("# Persone\n\n> ## Esempio\n> - **Rapporto:** buono\n\n## Mario Rossi\n\n- **Id:** mario-rossi\n- **Compito:** DBA\n"
                                        + "- **Note:** non il venerdì\n\n## Zeno Verdi\n\n- **Id:** zeno-verdi\n- **Compito:** PO\n").Replace("\n", "\r\n")),
            "only the two fields go (the quoted example stays), and Zeno gets the id his entry is tied to");
        Assert.That(People.HasSharedPrivateFields(shared), Is.False);
        Assert.That(People.StripPrivateFields(_people), Is.False, "nothing left");

        var after = People.Parse(shared);
        Assert.That(after.Select(p => (p.Name, p.Relationship, p.Communication)), Is.EqualTo(before.Select(p => (p.Name, p.Relationship, p.Communication))),
            "every reader sees the same cards");
    }

    [Test]
    public void A_value_already_in_the_private_note_wins_in_the_move()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_private)!);
        File.WriteAllText(_private, People.PrivateHeader + "\n## Mario Rossi\n\n- **Id:** mario-rossi\n- **Rapporto:** ottimo\n");
        File.WriteAllText(_people, Shared);

        People.CopyToPrivate(_people);

        var mario = People.Find(People.Parse(File.ReadAllText(_people)), "mario-rossi")!;
        Assert.That((mario.Relationship, mario.Communication), Is.EqualTo(("ottimo", "- per iscritto\n- con i dati")));
        Assert.That(File.ReadAllText(_private).Split("## Mario Rossi").Length, Is.EqualTo(2), "one entry each");
    }

    [Test]
    public void The_mentor_offers_the_move_and_its_button_can_be_undone()
    {
        AiChanges.Folder = Path.Combine(_root, "ai-changes");
        var settings = new BuddySettings
        {
            ProjectPath = Path.GetDirectoryName(_people)!,
            Ollama = { BaseUrl = "http://127.0.0.1:1" },
            Mentor = { Enabled = true, JournalPath = Path.Combine(_root, "diario"), CheckInTime = "", CheckOutTime = "", RetroTime = "" },
        };
        File.WriteAllText(_people, Shared);
        var conversation = ModelCommandTests.Create(settings);
        var options = Options.Create(settings);
        using var vault = new VaultIndex(options);
        using var mentor = new MentorService(conversation, new ClaudeOneShot(options), vault, new GitRepo(options, TimeProvider.System),
            new IdleActivity(), new StoppedClock(new DateTime(2026, 11, 2, 10, 0, 0)), options, statePath: Path.Combine(_root, "mentor-state.json"));
        string Last() => conversation.Entries.Concat(conversation.SideEntries).Last(e => e.Speaker == Speaker.Mentor).Text;
        ChatEntry LastEntry() => conversation.Entries.Concat(conversation.SideEntries).Last(e => e.Speaker == Speaker.Mentor);

        mentor.OfferPrivatePeople();
        var offer = conversation.Entries.Concat(conversation.SideEntries).Last(e => e.Speaker == Speaker.System);
        Assert.That(offer.Text, Does.Contain("Persone (privato)"));
        Assert.That(offer.Actions.Select(a => a.Command), Is.EqualTo(new[] { MentorService.MovePrivatePeopleCommand }));
        Assert.That(File.ReadAllText(_people), Is.EqualTo(Shared), "nothing moves without the click");
        var offers = conversation.Entries.Concat(conversation.SideEntries).Count();
        mentor.OfferPrivatePeople();
        Assert.That(conversation.Entries.Concat(conversation.SideEntries).Count(), Is.EqualTo(offers), "once a week");

        mentor.MovePrivatePeople();
        Assert.That(Last(), Does.Contain("Spostati rapporto e come comunicare di Mario Rossi, Zeno Verdi"));
        Assert.That(People.HasSharedPrivateFields(File.ReadAllText(_people)), Is.False);
        Assert.That(File.ReadAllText(_private), Does.Contain("- **Rapporto:** delicato"));

        var undo = LastEntry().Actions.Single();
        Assert.That(undo.Command.Split(' '), Has.Length.EqualTo(3), "one button for both notes");
        foreach (var id in undo.Command.Split(' ').Skip(1).Reverse())
        {
            Assert.That(AiChanges.Undo(id).Ok, Is.True);
        }

        Assert.That(File.ReadAllText(_people), Is.EqualTo(Shared));
        Assert.That(File.Exists(_private), Is.False, "the private note did not exist before");
    }
}
