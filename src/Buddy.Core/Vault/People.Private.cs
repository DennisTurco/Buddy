namespace Buddy.Core.Vault;

/// <summary>
/// "Rapporto" and "Come comunicare" are judgements about colleagues: with a journal folder they live in a private note
/// there ("Persone (privato).md", same "## Nome" sections, tied to the cards of Persone by "- **Id:**"), not in the
/// project vault, which may be shared. Every reader still gets them on the <see cref="Person"/>: <see cref="People.Parse"/>
/// adds them, and the writers put them in the private note. Without a journal nothing changes.
/// </summary>
public static partial class People
{
    public const string PrivateNote = "Persone (privato)";

    public const string PrivateHeader =
        "# Persone (privato)\n\nRapporto e come comunicare con le persone dei progetti: solo per te, fuori dal vault condiviso. "
        + "Ogni scheda si lega a quella della nota «Persone» per l'Id.\n";

    /// <summary>The fields kept in the private note (as <see cref="ChangeableFields"/> names them).</summary>
    public static readonly string[] PrivateFields = ["rapporto", "come comunicare"];

    /// <summary>
    /// The private note (&lt;journal&gt;/Persone (privato).md), set by the app from the journal folder; null keeps the
    /// two fields in the Persone note, as without a journal.
    /// </summary>
    public static string? PrivatePath { get; set; }

    /// <summary>The private note's path in <paramref name="journal"/>; null when no journal folder is set.</summary>
    public static string? PrivatePathFor(string? journal) =>
        string.IsNullOrWhiteSpace(journal) ? null : Path.Combine(journal.Trim(), PrivateNote + ".md");

    /// <summary>
    /// The file a change to <paramref name="field"/> of a card is written in: the private note for the private fields
    /// (when there is one), otherwise the Persone note at <paramref name="path"/>. What <see cref="AiChanges.Write"/> logs.
    /// </summary>
    public static string FileFor(string path, string field) =>
        PrivatePath is { } p && PrivateFields.Contains(field.Trim().ToLowerInvariant()) ? p : path;

    /// <summary>The people with the private fields of the private note on them: its value wins, the Persone note's is the fallback.</summary>
    private static IReadOnlyList<Person> WithPrivate(IReadOnlyList<Person> people)
    {
        if (PrivatePath is not { } path || people.Count == 0 || ReadPrivate(path) is not { Count: > 0 } entries)
        {
            return people;
        }

        return people.Select(p => PrivateEntryOf(entries, p) is { } entry
            ? p with
            {
                Relationship = entry.Relationship.Length > 0 ? entry.Relationship : p.Relationship,
                Communication = entry.Communication.Length > 0 ? entry.Communication : p.Communication,
            }
            : p).ToList();
    }

    private static IReadOnlyList<Person>? ReadPrivate(string path)
    {
        try
        {
            return File.Exists(path) ? ParseShared(File.ReadAllText(path)) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null; // the cards are still shown, without the private fields
        }
    }

    /// <summary>The private entry of a person: the one sharing an id, else (entries without an id) the one with the same name.</summary>
    private static Person? PrivateEntryOf(IReadOnlyList<Person> entries, Person person) =>
        entries.FirstOrDefault(e => e.Ids is { Count: > 0 } ids && person.Ids is { Count: > 0 } mine && ids.Intersect(mine, StringComparer.OrdinalIgnoreCase).Any())
        ?? entries.FirstOrDefault(e => e.Ids is not { Count: > 0 } && e.Name.Equals(person.Name, StringComparison.CurrentCultureIgnoreCase));

    private static bool HasPrivateValues(PersonFields person) =>
        person.Relationship.Trim().Length > 0 || person.Communication.Trim().Length > 0;

    /// <summary>The section written in the Persone note: without the private fields when they live in the private note.</summary>
    private static string FormatShared(PersonFields person) =>
        Format(PrivatePath is null ? person : person with { Relationship = "", Communication = "" });

    /// <summary>Writes the private fields of <paramref name="person"/> in the private note (removes its entry when both are empty).</summary>
    private static void SavePrivate(PersonFields person) => SavePrivate([person]);

    private static void SavePrivate(IEnumerable<PersonFields> people)
    {
        if (PrivatePath is not { } path)
        {
            return;
        }

        var exists = File.Exists(path);
        var (text, newline) = exists ? ReadNote(path) : (PrivateHeader, "\n");
        var updated = people.Aggregate(text, WithPrivateEntry);
        if (updated == text || (!exists && !ParseShared(updated).Any()))
        {
            return;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        WriteNote(path, updated, newline);
    }

    /// <summary>
    /// The private note with the entry of <paramref name="person"/> written in place of the ones with its ids (or its name,
    /// when they have no id): where the first of them was, otherwise at the end. Removed when both fields are empty.
    /// </summary>
    internal static string WithPrivateEntry(string text, PersonFields person)
    {
        text = text.ReplaceLineEndings("\n");
        var ids = person.Ids ?? [];
        var stale = Sections(text).Where(s => ParseShared(text[s.Start..s.End]).FirstOrDefault() is { } entry
                && (entry.Ids is { Count: > 0 } theirs
                    ? theirs.Intersect(ids, StringComparer.OrdinalIgnoreCase).Any()
                    : entry.Name.Equals(person.Name.Trim(), StringComparison.CurrentCultureIgnoreCase)))
            .ToList();

        var entryText = HasPrivateValues(person)
            ? Format(new PersonFields(person.Name, "", "", "", "", person.Relationship, person.Communication, null, person.Ids))
            : "";
        var at = stale.Count > 0 ? stale[0].Start : -1;

        // From the last back, so the positions before stay right.
        foreach (var section in Enumerable.Reverse(stale))
        {
            text = text[..section.Start] + text[section.End..];
        }

        if (entryText.Length == 0)
        {
            return text.TrimEnd('\n') + "\n";
        }

        return at >= 0 && at < text.Length
            ? text[..at] + entryText + "\n" + text[at..]
            : text.TrimEnd('\n') + "\n\n" + entryText;
    }

    // ---- Moving the fields out of a shared Persone note (the mentor's button) -------------------------------------

    /// <summary>True when the Persone note still holds "Rapporto" or "Come comunicare" lines of some card.</summary>
    public static bool HasSharedPrivateFields(string content) =>
        ParseShared(content).Any(p => p.Relationship.Length > 0 || p.Communication.Length > 0);

    /// <summary>
    /// First step of the move: copies the private fields still in the Persone note at <paramref name="path"/> into the
    /// private note (a value already there wins). The note itself is not touched (<see cref="StripPrivateFields"/> next):
    /// the entries carry the ids the cards will have once the missing ones are written. Returns the people copied.
    /// </summary>
    public static IReadOnlyList<string> CopyToPrivate(string path)
    {
        if (PrivatePath is not { } privatePath || !File.Exists(path))
        {
            return [];
        }

        var shared = ParseShared(WithIds(ReadNote(path).Text)).Where(p => p.Relationship.Length > 0 || p.Communication.Length > 0).ToList();
        var entries = ReadPrivate(privatePath) ?? [];
        var fields = shared.Select(p => PrivateEntryOf(entries, p) is { } entry
                ? p.Fields with
                {
                    Relationship = entry.Relationship.Length > 0 ? entry.Relationship : p.Relationship,
                    Communication = entry.Communication.Length > 0 ? entry.Communication : p.Communication,
                }
                : p.Fields)
            .ToList();
        SavePrivate(fields);
        return shared.Select(p => p.Name).ToList();
    }

    /// <summary>
    /// Second step of the move: takes the "Rapporto" and "Come comunicare" lines (and the list items under them) out of
    /// the cards of the Persone note, and writes the missing ids. Nothing else changes. True when something was written.
    /// </summary>
    public static bool StripPrivateFields(string path)
    {
        if (!File.Exists(path))
        {
            return false;
        }

        var (text, newline) = ReadNote(path);
        var stripped = WithIds(WithoutPrivateLines(text));
        if (stripped == text)
        {
            return false;
        }

        WriteNote(path, stripped, newline);
        return true;
    }

    /// <summary>The note ("\n" text) without the private fields' lines in the cards; the header and the quoted examples stay.</summary>
    internal static string WithoutPrivateLines(string text)
    {
        var sections = Sections(text);
        if (sections.Count == 0)
        {
            return text;
        }

        var kept = new List<string>();
        var skipping = false;
        foreach (var line in text[sections[0].Start..].Split('\n'))
        {
            var field = Field().Match(line);
            if (field.Success)
            {
                skipping = field.Groups["name"].Value.ToLowerInvariant() is "rapporto" or "come comunicare";
                if (skipping)
                {
                    continue;
                }
            }
            else if (skipping && line.Length > 0 && char.IsWhiteSpace(line[0]) && line.Trim().Length > 0)
            {
                continue; // an item of the list under "Come comunicare"
            }
            else if (line.Trim().Length > 0)
            {
                skipping = false;
            }

            kept.Add(line);
        }

        return text[..sections[0].Start] + string.Join("\n", kept);
    }
}
