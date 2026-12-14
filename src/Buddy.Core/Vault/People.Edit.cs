using System.Globalization;
using System.Text.RegularExpressions;

namespace Buddy.Core.Vault;

/// <summary>Writing the Persone note: new people, ids, edits, merges and the "Sentita" date.</summary>
public static partial class People
{
    /// <summary>
    /// Writes "- **Sentita:** date" in the person's section of the note (replacing the one there, or after the other
    /// fields). Returns the person, or null when nobody in the note is called <paramref name="name"/>.
    /// </summary>
    public static Person? MarkContacted(string path, string name, DateOnly day)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        var (text, newline) = ReadNote(path);
        if (Find(Parse(text), name) is not { } person)
        {
            return null;
        }

        var (start, end) = SectionOf(text, person);
        var section = text[start..end];
        var line = $"- **Sentita:** {day:yyyy-MM-dd}";

        var existing = new Regex(@"^\s*[-*]\s*\*\*Sentit[ao]\s*:?\s*\*\*.*$", RegexOptions.Multiline | RegexOptions.IgnoreCase);
        if (existing.IsMatch(section))
        {
            section = existing.Replace(section, line, 1);
        }
        else
        {
            var body = section.TrimEnd('\n');
            var lines = body.Split('\n').ToList();
            var lastField = lines.FindLastIndex(l => Field().IsMatch(l));
            lines.Insert(lastField >= 0 ? lastField + 1 : lines.Count, line);
            section = string.Join("\n", lines) + section[body.Length..];
        }

        WriteNote(path, text[..start] + section + text[end..], newline);
        return person with { LastContact = day };
    }

    /// <summary>How a relationship can be described: about what to do, not a judgement of the person.</summary>
    public static readonly string[] Relationships = ["ottimo", "buono", "da costruire", "delicato", "critico"];

    /// <summary>The section to add to the note for a new person.</summary>
    public static string Format(string name, string nicknames, string role, string description, string notes) =>
        Format(new PersonFields(name, nicknames, role, description, notes, "", "", null));

    /// <summary>
    /// A person's section, fields in a fixed order. Description, "come comunicare" and notes on several lines become a
    /// nested list under the field ("- **Note:**" then "  - …").
    /// </summary>
    public static string Format(PersonFields person)
    {
        static string One(string value) => value.ReplaceLineEndings(" ").Trim();
        var lines = new List<string> { $"## {One(person.Name)}", "" };
        void Add(string label, string value)
        {
            if (One(value).Length > 0)
            {
                lines.Add($"- **{label}:** {One(value)}");
            }
        }

        // Description, how to communicate and notes: one line stays on the field's line; several lines (or a list)
        // become a nested list under it, as in Obsidian.
        void AddText(string label, string value)
        {
            value = value.Trim();
            if (value.Length == 0)
            {
                return;
            }

            if (!IsList(value))
            {
                lines.Add($"- **{label}:** {value}");
                return;
            }

            lines.Add($"- **{label}:**");
            lines.AddRange(AsList(value).Split('\n').Select(item => "  " + item));
        }

        if (person.Ids is { Count: > 0 } ids)
        {
            lines.Add($"- **Id:** {string.Join(", ", ids)}");
        }

        Add("Soprannome", string.Join(", ", person.Nicknames.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)));
        Add("Compito", person.Role);
        AddText("Descrizione", person.Description);
        Add("Rapporto", person.Relationship.ToLowerInvariant());
        AddText("Come comunicare", person.Communication);
        AddText("Note", person.Notes);

        if (person.LastContact is { } last)
        {
            lines.Add($"- **Sentita:** {last:yyyy-MM-dd}");
        }

        return string.Join("\n", lines) + "\n";
    }

    /// <summary>
    /// Appends a person's section at the end of the note, creating the note when it does not exist. The person gets an
    /// id (and so do the others still without one).
    /// </summary>
    public static void Add(string path, string section)
    {
        var (existing, newline) = File.Exists(path) ? ReadNote(path) : (Header, "\n");
        var name = Heading().Match(section).Groups["name"].Value.Trim();
        var people = ParseShared(existing);
        if (people.Any(p => p.Name.Equals(name, StringComparison.CurrentCultureIgnoreCase)))
        {
            throw new IOException($"«{name}» è già nelle {Note}: modifica la sua scheda nella nota.");
        }

        var added = ParseShared(section).FirstOrDefault();
        PersonFields? withPrivate = null;
        if (added is not null && (added.Id.Length == 0 || (PrivatePath is not null && HasPrivateValues(added.Fields))))
        {
            var fields = added.Fields with { Ids = added.Id.Length > 0 ? added.Ids : [NewId(added.Name, people)] };
            section = FormatShared(fields);
            withPrivate = fields;
        }

        WriteNote(path, WithIds(existing.TrimEnd() + "\n\n" + section), newline);
        if (withPrivate is not null)
        {
            SavePrivate(withPrivate);
        }
    }

    /// <summary>A new id from the name ("Mario Rossi" → "mario-rossi"), with "-2", "-3"… when taken.</summary>
    public static string NewId(string name, IEnumerable<Person> people)
    {
        var plain = new string(name.Normalize(System.Text.NormalizationForm.FormD)
            .Where(c => System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.NonSpacingMark)
            .Select(c => char.IsLetterOrDigit(c) ? char.ToLowerInvariant(c) : '-').ToArray());
        var slug = Regex.Replace(plain, "-+", "-").Trim('-');
        slug = slug.Length > 0 ? slug : "persona";
        var taken = people.SelectMany(p => p.Ids ?? []).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var id = slug;
        for (var n = 2; taken.Contains(id); n++)
        {
            id = $"{slug}-{n}";
        }

        return id;
    }

    /// <summary>
    /// The note with an id written for everyone without one ("- **Id:** …" as the first line of their section), so
    /// cards can be told apart even when renamed or written twice. Nothing else changes.
    /// </summary>
    public static string WithIds(string text)
    {
        text = text.ReplaceLineEndings("\n");
        var people = ParseShared(text).ToList();
        if (people.All(p => p.Id.Length > 0))
        {
            return text;
        }

        var sections = Sections(text);
        var assigned = new List<Person>(people.Where(p => p.Id.Length > 0));
        var ids = new string?[sections.Count];
        for (var i = 0; i < sections.Count; i++)
        {
            var person = ParseShared(text[sections[i].Start..sections[i].End]).FirstOrDefault();
            if (person is { Id.Length: 0 })
            {
                var id = NewId(person.Name, assigned);
                ids[i] = id;
                assigned.Add(person with { Ids = [id] });
            }
        }

        // From the last section back, so the positions before stay right.
        for (var i = sections.Count - 1; i >= 0; i--)
        {
            if (ids[i] is not { } id)
            {
                continue;
            }

            var headingEnd = text.IndexOf('\n', sections[i].Start) is var e and >= 0 && e < sections[i].End ? e + 1 : sections[i].End;
            var at = headingEnd < text.Length && text[headingEnd] == '\n' ? headingEnd + 1 : headingEnd; // after the blank line under the heading
            var insert = (headingEnd == sections[i].End && !text[..headingEnd].EndsWith('\n') ? "\n\n" : headingEnd == at ? "\n" : "")
                         + $"- **Id:** {id}\n" + (at < text.Length && text[at] == '#' ? "\n" : "");
            text = text[..at] + insert + text[at..];
        }

        return text;
    }

    /// <summary>Writes the ids of the people still without one; true when something was written.</summary>
    public static bool EnsureIds(string path)
    {
        if (!File.Exists(path))
        {
            return false;
        }

        var (text, newline) = ReadNote(path);
        var withIds = WithIds(text);
        if (withIds == text)
        {
            return false;
        }

        WriteNote(path, withIds, newline);
        return true;
    }

    /// <summary>
    /// Replaces the section of <paramref name="name"/> (name or id) with <paramref name="person"/> (the edit form),
    /// keeping the rest of the note and its line endings. The id stays; on a rename the old name becomes a nickname, so
    /// what was written with it ([chi:: …], episodes, the registry) still finds the person. Renaming onto another
    /// person's name is refused. With <paramref name="expected"/> (the section as it was when the form opened), a
    /// section changed meanwhile (by Claude, the mentor or Obsidian) is not overwritten: <see cref="VaultConflictException"/>.
    /// </summary>
    public static void Update(string path, string name, PersonFields person, string? expected = null)
    {
        var (text, newline) = ReadNote(path);
        var people = Parse(text);
        if (Find(people, name) is not { } current || (expected is not null && !SameSection(current.Raw, expected)))
        {
            throw Find(people, name) is null
                ? new IOException($"«{name}» non è più nelle {Note}: la nota è cambiata, riaprila.")
                : new VaultConflictException(Note);
        }

        var newName = person.Name.Trim();
        if (!newName.Equals(current.Name, StringComparison.CurrentCultureIgnoreCase)
            && people.Any(p => p != current && p.Name.Equals(newName, StringComparison.CurrentCultureIgnoreCase)))
        {
            throw new IOException($"«{newName}» è già nelle {Note}.");
        }

        var nicknames = person.Nicknames.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        if (!newName.Equals(current.Name, StringComparison.CurrentCultureIgnoreCase) && !nicknames.Contains(current.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            nicknames.Add(current.Name);
        }

        var ids = current.Ids is { Count: > 0 } kept ? kept : person.Ids is { Count: > 0 } given ? given : [NewId(newName, people)];
        person = person with { Nicknames = string.Join(", ", nicknames.Where(n => !n.Equals(newName, StringComparison.CurrentCultureIgnoreCase))), Ids = ids };

        var (start, end) = SectionOf(text, current);
        var section = text[start..end];
        var trailing = section[section.TrimEnd('\n').Length..];
        WriteNote(path, WithIds(text[..start] + FormatShared(person).TrimEnd('\n') + (trailing.Length > 0 ? trailing : "\n") + text[end..]), newline);
        SavePrivate(person);
    }

    private static bool SameSection(string a, string b) =>
        a.ReplaceLineEndings("\n").Trim() == b.ReplaceLineEndings("\n").Trim();

    /// <summary>
    /// Adds <paramref name="name"/> to the Persone note when nobody there is called so (by name, nickname, first or last
    /// name), with what is known and a note on where it came from ("dall'episodio …", "dal task NUSR-1"). Creates the note
    /// when missing. Returns the person added, or null when already there or the name is not a name.
    /// </summary>
    public static Person? EnsureExists(string path, string name, string source, DateOnly today, string role = "", string description = "")
    {
        name = name.Trim().Trim('*', '_', '`', '[', ']', '"', '«', '»').Trim();
        if (name.Length < 2 || name.Length > 60 || name.Contains('\n') || !name.Any(char.IsLetter))
        {
            return null;
        }

        var existing = File.Exists(path) ? Parse(File.ReadAllText(path)) : [];
        if (Find(existing, name) is not null)
        {
            return null;
        }

        Add(path, Format(new PersonFields(name, "", role, description, $"aggiunta in automatico {source} ({today:yyyy-MM-dd}): da completare", "", "", null)));
        return Find(Parse(File.ReadAllText(path)), name);
    }

    /// <summary>The fields an episode (or the user, from the chat) can change on a card.</summary>
    public static readonly string[] ChangeableFields = ["rapporto", "come comunicare", "note", "ruolo", "si occupa di"];

    /// <summary>
    /// One change to a person's card: <paramref name="mode"/> "imposta" replaces the field, "aggiungi" adds an item to
    /// its list, "togli" removes that item. Returns the person and the field's value before, or null when nobody is
    /// called <paramref name="name"/>, the field is not one of <see cref="ChangeableFields"/> or nothing would change.
    /// </summary>
    public static (Person Person, string Before)? ApplyChange(string path, string name, string field, string mode, string value)
    {
        if (!File.Exists(path) || Find(Parse(File.ReadAllText(path)), name) is not { } person)
        {
            return null;
        }

        field = field.Trim().ToLowerInvariant();
        value = value.Trim();
        var fields = person.Fields;
        var before = field switch
        {
            "rapporto" => fields.Relationship,
            "come comunicare" => fields.Communication,
            "note" => fields.Notes,
            "ruolo" => fields.Role,
            "si occupa di" => fields.Description,
            _ => null,
        };
        if (before is null || (field == "rapporto" && value.Length > 0 && !Relationships.Contains(value.ToLowerInvariant())))
        {
            return null;
        }

        var items = before.Length == 0 ? [] : AsList(before).Split('\n').ToList();
        var item = "- " + (value.StartsWith("- ", StringComparison.Ordinal) ? value[2..].Trim() : value);
        // The same item whatever its stamp ("_(call 2026-11-20)_"): written again by another call, it is not added twice.
        bool Same(string a) => DatedFacts.Strip(a).Equals(DatedFacts.Strip(item), StringComparison.CurrentCultureIgnoreCase);
        var after = mode.Trim().ToLowerInvariant() switch
        {
            "imposta" => field == "rapporto" ? value.ToLowerInvariant() : value,
            "aggiungi" when field == "ruolo" => value, // one role: adding means replacing
            "aggiungi" when field != "rapporto" && !items.Any(Same) =>
                items.Count == 0 && !IsList(value) ? value : string.Join("\n", items.Append(item)),
            "togli" when field != "rapporto" => string.Join("\n", items.Where(i => !Same(i))),
            _ => null,
        };
        if (after is null || after == before)
        {
            return null;
        }

        // A one-item list goes back to a plain line.
        if (IsList(after) && !after.Contains('\n'))
        {
            after = after[2..];
        }

        Update(path, person.Id.Length > 0 ? person.Id : person.Name, field switch
        {
            "rapporto" => fields with { Relationship = after },
            "come comunicare" => fields with { Communication = after },
            "ruolo" => fields with { Role = after },
            "si occupa di" => fields with { Description = after },
            _ => fields with { Notes = after },
        });
        return (person, before);
    }

    /// <summary>
    /// Joins the card of <paramref name="duplicate"/> into the one of <paramref name="keep"/> (the same person written
    /// twice, e.g. once by a GitHub name or a nickname): the duplicate's name and nicknames become aliases of the one kept,
    /// the fields empty on the kept card are taken from the other, lists (description, how to communicate, notes) are
    /// joined without repeats, the latest contact wins. The duplicate's section is removed. Returns the merged person.
    /// </summary>
    public static Person Merge(string path, string keep, string duplicate, string? expectedKeep = null, string? expectedDuplicate = null)
    {
        var (text, newline) = ReadNote(path);
        var people = Parse(text);
        if (Find(people, keep) is not { } kept || Find(people, duplicate) is not { } other)
        {
            throw new IOException($"«{(Find(people, keep) is null ? keep : duplicate).Trim()}» non è più nelle {Note}: la nota è cambiata, riaprila.");
        }

        if (kept == other)
        {
            throw new IOException("Scegli due persone diverse da unire.");
        }

        if ((expectedKeep is not null && !SameSection(kept.Raw, expectedKeep)) || (expectedDuplicate is not null && !SameSection(other.Raw, expectedDuplicate)))
        {
            throw new VaultConflictException(Note);
        }

        var nicknames = kept.Nicknames.Append(other.Name).Concat(other.Nicknames)
            .Where(n => !n.Equals(kept.Name, StringComparison.CurrentCultureIgnoreCase))
            .Distinct(StringComparer.CurrentCultureIgnoreCase);
        var a = kept.Fields;
        var b = other.Fields;
        var merged = a with
        {
            Nicknames = string.Join(", ", nicknames),
            Role = a.Role.Length > 0 ? a.Role : b.Role,
            Description = JoinLists(a.Description, b.Description),
            Communication = JoinLists(a.Communication, b.Communication),
            Notes = JoinLists(a.Notes, b.Notes),
            Relationship = a.Relationship.Length > 0 ? a.Relationship : b.Relationship,
            LastContact = a.LastContact is { } x && b.LastContact is { } y ? (x > y ? x : y) : a.LastContact ?? b.LastContact,
            // The duplicate's ids follow the one kept, so whatever pointed at them still finds the person.
            Ids = (kept.Ids is { Count: > 0 } ki ? ki : [NewId(kept.Name, people)]).Concat(other.Ids ?? [])
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
        };

        // The duplicate's section goes first (positions after it would move), then the kept one is rewritten.
        var (start, end) = SectionOf(text, other);
        text = text[..start].TrimEnd('\n') + (end < text.Length ? "\n\n" + text[end..] : "\n");

        var (keptStart, keptEnd) = SectionOf(text, kept);
        var section = text[keptStart..keptEnd];
        var trailing = section[section.TrimEnd('\n').Length..];
        text = WithIds(text[..keptStart] + FormatShared(merged).TrimEnd('\n') + (trailing.Length > 0 ? trailing : "\n") + text[keptEnd..]);
        WriteNote(path, text, newline);
        SavePrivate(merged); // the duplicate's entry goes too: its ids are the kept card's now
        return Find(Parse(text), kept.Name)!;
    }

    /// <summary>Two values of a text field as one: the same or one empty stays as it is, otherwise a list of both without repeats.</summary>
    private static string JoinLists(string first, string second)
    {
        first = first.Trim();
        second = second.Trim();
        if (second.Length == 0 || first.Equals(second, StringComparison.CurrentCultureIgnoreCase))
        {
            return first;
        }

        if (first.Length == 0)
        {
            return second;
        }

        return string.Join("\n", AsList(first).Split('\n').Concat(AsList(second).Split('\n')).Distinct(StringComparer.CurrentCultureIgnoreCase));
    }

    /// <summary>
    /// Adds aliases (nicknames, GitHub user names…, comma separated) to the person called <paramref name="name"/>,
    /// skipping the ones already there. Refused when an alias is the name or an alias of someone else: those are to be
    /// merged instead (<see cref="Merge"/>). Returns the person, or null when nobody is called so.
    /// </summary>
    public static Person? AddAliases(string path, string name, string aliases)
    {
        if (!File.Exists(path) || Find(Parse(File.ReadAllText(path)), name) is not { } person)
        {
            return null;
        }

        var people = Parse(File.ReadAllText(path));
        var added = aliases.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(a => !person.Name.Equals(a, StringComparison.CurrentCultureIgnoreCase) && !person.Nicknames.Contains(a, StringComparer.CurrentCultureIgnoreCase))
            .Distinct(StringComparer.CurrentCultureIgnoreCase).ToList();
        if (added.FirstOrDefault(a => people.Any(p => p != person
                && (p.Name.Equals(a, StringComparison.CurrentCultureIgnoreCase) || p.Nicknames.Contains(a, StringComparer.CurrentCultureIgnoreCase)))) is { } taken)
        {
            throw new IOException($"«{taken}» è già il nome o un soprannome di {Find(people, taken)?.Name}: se è la stessa persona, uniscile con «🔗 Unisci».");
        }

        if (added.Count == 0)
        {
            return person;
        }

        var fields = person.Fields;
        Update(path, person.Id.Length > 0 ? person.Id : person.Name, fields with { Nicknames = string.Join(", ", person.Nicknames.Concat(added)) });
        return Find(Parse(File.ReadAllText(path)), person.Name);
    }

    /// <summary>
    /// Cards that are probably the same person written twice: one's name or nickname is another's alias (first or last
    /// name, nickname), or the two names are the same once spaces, dots, dashes and underscores are dropped ("mario.rossi",
    /// "MarioRossi", "Mario Rossi"). Each pair once.
    /// </summary>
    public static IReadOnlyList<(Person First, Person Second)> LikelyDuplicates(IReadOnlyList<Person> people)
    {
        static string Squeezed(string s) => new(s.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
        bool Same(Person p, Person q) =>
            p.Nicknames.Prepend(p.Name).Any(n => q.Aliases.Contains(n, StringComparer.CurrentCultureIgnoreCase))
            || q.Nicknames.Prepend(q.Name).Any(n => p.Aliases.Contains(n, StringComparer.CurrentCultureIgnoreCase))
            || p.Nicknames.Prepend(p.Name).Select(Squeezed).Intersect(q.Nicknames.Prepend(q.Name).Select(Squeezed)).Any(s => s.Length > 2);

        var pairs = new List<(Person, Person)>();
        for (var i = 0; i < people.Count; i++)
        {
            for (var j = i + 1; j < people.Count; j++)
            {
                if (Same(people[i], people[j]))
                {
                    pairs.Add((people[i], people[j]));
                }
            }
        }

        return pairs;
    }

    /// <summary>Every "## …" section of the note ("\n" text): where it starts and ends, and its heading.</summary>
    private static List<(int Start, int End, string Name)> Sections(string text)
    {
        // The template's examples are quoted ("> ## …"): the heading pattern never matches them.
        var headings = Heading().Matches(text);
        return headings.Select((h, i) => (h.Index, i + 1 < headings.Count ? headings[i + 1].Index : text.Length, h.Groups["name"].Value.Trim())).ToList();
    }

    /// <summary>
    /// Where <paramref name="person"/>'s section is: the one with their id, else the one with their heading. Two
    /// sections with the same heading and no id to tell them apart are refused rather than guessed.
    /// </summary>
    private static (int Start, int End) SectionOf(string text, Person person)
    {
        var sections = Sections(text);
        if (person.Id.Length > 0)
        {
            foreach (var section in sections)
            {
                if (ParseShared(text[section.Start..section.End]).FirstOrDefault()?.Ids?.Contains(person.Id, StringComparer.OrdinalIgnoreCase) == true)
                {
                    return (section.Start, section.End);
                }
            }
        }

        var named = sections.Where(s => s.Name.Equals(person.Name, StringComparison.CurrentCultureIgnoreCase)).ToList();
        return named.Count switch
        {
            1 => (named[0].Start, named[0].End),
            0 => throw new IOException($"«{person.Name}» non è più nelle {Note}: la nota è cambiata, riaprila."),
            _ => throw new IOException($"Nelle {Note} ci sono {named.Count} schede «{person.Name}»: uniscile (🔗 Unisci) o rinominane una."),
        };
    }

    /// <summary>
    /// Moves a person's card from one Persone note to another (the project's to the company's): the section as it is,
    /// with its id, so the private fields and whatever points at it still find the person. Refused when the other note
    /// already has someone of that name (merge them first) or the card changed since <paramref name="expected"/>.
    /// </summary>
    public static void Move(string from, string to, string name, string? expected = null)
    {
        var (text, newline) = ReadNote(from);
        if (Find(Parse(text), name) is not { } person)
        {
            throw new IOException($"«{name.Trim()}» non è più nelle {Note}: la nota è cambiata, riaprila.");
        }

        if (expected is not null && !SameSection(person.Raw, expected))
        {
            throw new VaultConflictException(Note);
        }

        if (File.Exists(to) && Find(Parse(File.ReadAllText(to)), person.Name) is not null)
        {
            throw new IOException($"«{person.Name}» c'è già nelle {Note} comuni: unisci a mano le due schede.");
        }

        var (start, end) = SectionOf(text, person);
        var section = text[start..end].Trim('\n');
        Add(to, section);
        WriteNote(from, text[..start].TrimEnd('\n') + (end < text.Length ? "\n\n" + text[end..].TrimStart('\n') : "\n"), newline);
    }

    private static (string Text, string Newline) ReadNote(string path)
    {
        var original = File.ReadAllText(path);
        return (original.ReplaceLineEndings("\n"), NewlineOf(original));
    }

    /// <summary>Through a temporary file, as <see cref="VaultWriter"/> does: Obsidian or a sync never sees half a note.</summary>
    private static void WriteNote(string path, string text, string newline) => VaultWriter.WriteAtomic(path, text.Replace("\n", newline));

    private static string NewlineOf(string text) => text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
}
