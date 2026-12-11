using System.Globalization;
using System.Text.RegularExpressions;

namespace Buddy.Core.Vault;

/// <summary>
/// A person of the Persone note: one "## Nome" section with "- **Compito:** …", "- **Descrizione:** …" and
/// "- **Note:** …" lines, "- **Soprannome:** …" (one or more, comma separated) and "- **Sentita:** 2026-11-16" (the
/// last time you talked to them, written by /sentita); "- **Rapporto:** buono" (see <see cref="People.Relationships"/>) and
/// "- **Come comunicare:** …" (what works with them: the buddy and Claude adapt suggestions and drafts to it); any
/// other line joins the notes. "- **Id:** mario-rossi" is the person's stable key, written by Buddy: it never changes
/// on a rename, and after a merge the ids of the cards joined in follow it ("- **Id:** mario-rossi, mrossi-dev").
/// With a journal, "Rapporto" and "Come comunicare" are kept in its private note instead (<see cref="People.PrivatePath"/>).
/// </summary>
public sealed record Person(string Name, IReadOnlyList<string> Nicknames, string Role, string Description, string Notes, string Raw,
    DateOnly? LastContact = null, string Relationship = "", string Communication = "", IReadOnlyList<string>? Ids = null)
{
    /// <summary>The stable key ("mario-rossi"); empty until Buddy writes it in the note.</summary>
    public string Id => Ids is { Count: > 0 } ids ? ids[0] : "";

    /// <summary>"Delicato" or "da costruire": a relationship to look after (the mentor asks how it went).</summary>
    public bool NeedsCare => Relationship is "delicato" or "da costruire" or "critico";

    /// <summary>The fields as the add/edit form shows them.</summary>
    public PersonFields Fields => new(Name, string.Join(", ", Nicknames), Role, Description, Notes, Relationship, Communication, LastContact, Ids);

    /// <summary>"sentita oggi", "sentita ieri", "sentita 5 giorni fa", "mai sentita".</summary>
    public string LastContactLabel(DateOnly today) => LastContact is not { } day ? "mai sentita"
        : (today.DayNumber - day.DayNumber) switch
        {
            <= 0 => "sentita oggi",
            1 => "sentita ieri",
            var n => $"sentita {n} giorni fa",
        };

    /// <summary>The name with the nicknames: "Mario Rossi (Rox)".</summary>
    public string Display => Nicknames.Count == 0 ? Name : $"{Name} ({string.Join(", ", Nicknames)})";

    /// <summary>The ways the person is called in notes and questions: full name, first or last name, nicknames.</summary>
    public IEnumerable<string> Aliases =>
        Name.Split(' ', StringSplitOptions.RemoveEmptyEntries).Prepend(Name).Concat(Nicknames)
            .Where(a => a.Length > 1).Distinct(StringComparer.CurrentCultureIgnoreCase);
}

/// <summary>What the add/edit form of a person holds (nicknames comma separated).</summary>
public sealed record PersonFields(
    string Name, string Nicknames, string Role, string Description, string Notes, string Relationship, string Communication, DateOnly? LastContact,
    IReadOnlyList<string>? Ids = null);

/// <summary>A board card naming the person it depends on ([chi:: …]), with that person's card in the Persone note if any.</summary>
public sealed record PersonOnCard(BoardItem Item, BoardColumn Column, string Name, Person? Person);
