using Buddy.Core.Vault;

namespace Buddy.Core.Tests;

public class PeopleCandidatesTests
{
    private static readonly IReadOnlySet<string> None = new HashSet<string>();

    private static SaidEntry Said(string who) =>
        new(new DateOnly(2026, 12, 1), who, SaidKind.Info, "qualcosa", null, null, false, "Registro.md", 3, "Registro");

    [Test]
    public void Names_the_flow_writes_as_people_are_proposed_with_why_and_where()
    {
        var notes = new[]
        {
            new VaultNote("To-Do.md", "- [ ] T-001 · Contratto [chi:: Alì]\n  - Assegnato da: Giulia Bianchi · Indicazioni da: Persona B\n"),
            new VaultNote("Decisioni.md", "- 2026-12-01 · Partiamo dal B2B, deciso con [[Marco]]\n"),
            new VaultNote("Persone.md", "## Luca\n- **Compito:** dev\n"),
        };
        var people = People.Parse(notes[2].Content);

        var found = PeopleCandidates.Find(notes, people, [Said("Sara"), Said("io"), Said("Luca")], "Dennis", None);

        Assert.That(found.Select(c => c.Name), Is.EquivalentTo(new[] { "Alì", "Giulia Bianchi", "Sara" }),
            "a single link is not enough, the template's Persona B and known people are not proposed");
        var ali = found.Single(c => c.Name == "Alì");
        Assert.That(ali.Reasons, Does.Contain("su una card"));
        Assert.That(ali.Notes, Is.EqualTo(new[] { "To-Do" }));
    }

    [Test]
    public void A_name_only_mentioned_needs_several_notes_and_hidden_names_stay_hidden()
    {
        var notes = Enumerable.Range(1, 4).Select(i => new VaultNote($"Nota {i}.md", "Ne ho parlato con Alì ieri.")).ToList();
        Assert.That(PeopleCandidates.Find(notes.Take(2).ToList(), [], [], "", None), Is.Empty, "two mentions are not enough");
        Assert.That(PeopleCandidates.Find(notes, [], [], "", None).Single().Name, Is.EqualTo("Alì"));
        Assert.That(PeopleCandidates.Find(notes, [], [], "", new HashSet<string> { "Alì" }), Is.Empty);
    }

    [Test]
    public void Only_name_shaped_words_are_names()
    {
        Assert.That(PeopleCandidates.LooksLikeName("Mario Rossi") && PeopleCandidates.LooksLikeName("D'Angelo"), Is.True);
        Assert.That(PeopleCandidates.LooksLikeName("API"), Is.False, "acronyms");
        Assert.That(PeopleCandidates.LooksLikeName("T-003"), Is.False);
        Assert.That(PeopleCandidates.LooksLikeName("mario"), Is.False);
    }
}
