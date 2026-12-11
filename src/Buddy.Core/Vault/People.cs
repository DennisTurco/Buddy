using System.Globalization;
using System.Text.RegularExpressions;

namespace Buddy.Core.Vault;

public static partial class People
{
    public const string Note = "Persone";

    public const string Header =
        "# Persone\n\nLe persone del progetto: cosa fanno, di cosa si occupano e quando conviene sentirle.\n";

    /// <summary>The people of the Persone note, with the private fields of the private note on them (<see cref="PrivatePath"/>).</summary>
    public static IReadOnlyList<Person> Parse(string content) => WithPrivate(ParseShared(content));

    /// <summary>The people as written in <paramref name="content"/> alone (the Persone note, a section, the private note).</summary>
    private static IReadOnlyList<Person> ParseShared(string content)
    {
        var people = new List<Person>();
        var text = Decisions.StripExamples(content).ReplaceLineEndings("\n");
        var headings = Heading().Matches(text);
        for (var i = 0; i < headings.Count; i++)
        {
            var start = headings[i].Index;
            var end = i + 1 < headings.Count ? headings[i + 1].Index : text.Length;
            var raw = text[start..end].TrimEnd();
            string role = "", relationship = "";
            var nicknames = new List<string>();
            var ids = new List<string>();
            List<string> description = [], communication = [], notes = [];
            List<string>? current = null; // the multi-line field that indented lines below belong to
            DateOnly? lastContact = null;
            foreach (var line in raw.Split('\n').Skip(1).Select(l => l.TrimEnd()).Where(l => l.Trim().Length > 0))
            {
                // "  - item" under "- **Descrizione:**": a nested list, the way it is written in Obsidian.
                if (current is not null && char.IsWhiteSpace(line[0]) && !Field().IsMatch(line))
                {
                    current.Add(line.Trim());
                    continue;
                }

                var field = Field().Match(line);
                var value = field.Groups["value"].Value.Trim();
                current = null;
                switch (field.Success ? field.Groups["name"].Value.ToLowerInvariant() : "")
                {
                    case "compito" or "ruolo":
                        role = value;
                        break;
                    case "id":
                        ids.AddRange(value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
                        break;
                    case "soprannome" or "soprannomi" or "alias":
                        nicknames.AddRange(value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
                        break;
                    case "descrizione":
                        (current = description).AddRange(ListItems(value));
                        break;
                    case "note":
                        (current = notes).AddRange(ListItems(value));
                        break;
                    case "rapporto":
                        relationship = value.ToLowerInvariant();
                        break;
                    case "come comunicare":
                        (current = communication).AddRange(ListItems(value));
                        break;
                    case "sentita" or "sentito":
                        lastContact = DateOnly.TryParseExact(value, "yyyy-MM-dd",
                            System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var day) ? day : null;
                        break;
                    default:
                        (current = notes).Add(line.Trim()); // free lines below the fields are notes, and so is what is indented under them
                        break;
                }
            }

            people.Add(new Person(headings[i].Groups["name"].Value.Trim(), nicknames, role, string.Join("\n", description),
                string.Join("\n", notes), raw, lastContact, relationship, string.Join("\n", communication), ids));
        }

        return people.OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <summary>
    /// The value written on the field's own line. A list squeezed onto one line ("- a - b - c", as the first version of
    /// the form saved it) is split back into its items.
    /// </summary>
    private static IEnumerable<string> ListItems(string value)
    {
        if (value.Length == 0)
        {
            return [];
        }

        return value.StartsWith("- ", StringComparison.Ordinal) && value.Contains(" - ", StringComparison.Ordinal)
            ? value[2..].Split(" - ", StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(i => "- " + i)
            : [value];
    }

    /// <summary>A multi-line value as a markdown list: each line an item ("- …"), whether or not it was typed with the dash.</summary>
    public static string AsList(string value) =>
        string.Join("\n", value.ReplaceLineEndings("\n").Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.StartsWith("- ", StringComparison.Ordinal) || l.StartsWith("* ", StringComparison.Ordinal) ? "- " + l[2..].Trim() : "- " + l));

    /// <summary>A list on one line, items separated by "; " (for the model's context and the mentor's lines).</summary>
    public static string Inline(string value) =>
        string.Join("; ", value.ReplaceLineEndings("\n").Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.StartsWith("- ", StringComparison.Ordinal) || l.StartsWith("* ", StringComparison.Ordinal) ? l[2..].Trim() : l));

    /// <summary>True when the value is more than one line, or a list: shown and written as a list.</summary>
    public static bool IsList(string value) =>
        value.Contains('\n') || value.StartsWith("- ", StringComparison.Ordinal) || value.StartsWith("* ", StringComparison.Ordinal);

    /// <summary>The person called <paramref name="name"/>: id, full name, then nickname, then any alias (first or last name).</summary>
    public static Person? Find(IReadOnlyList<Person> people, string name)
    {
        name = name.Trim();
        return name.Length == 0 ? null
            : people.FirstOrDefault(p => p.Ids?.Contains(name, StringComparer.OrdinalIgnoreCase) == true)
              ?? people.FirstOrDefault(p => p.Name.Equals(name, StringComparison.CurrentCultureIgnoreCase))
              ?? people.FirstOrDefault(p => p.Nicknames.Contains(name, StringComparer.CurrentCultureIgnoreCase))
              ?? people.FirstOrDefault(p => p.Aliases.Contains(name, StringComparer.CurrentCultureIgnoreCase));
    }
    /// <summary>
    /// The people a question is about: the ones named in it (full name, first or last name, nickname), or all of them
    /// when the question asks who to talk to ("con chi parlo", "a chi chiedo", "chi devo sentire"…). Empty otherwise.
    /// </summary>
    public static IReadOnlyList<Person> RelevantTo(IReadOnlyList<Person> people, string question)
    {
        var named = Named(people, question);
        return named.Count > 0 ? named : AsksWho().IsMatch(question) ? people : [];
    }

    /// <summary>The people named in <paramref name="text"/> (full name, first or last name, nickname).</summary>
    public static IReadOnlyList<Person> Named(IReadOnlyList<Person> people, string text) =>
        people.Where(p => Mentions(p).IsMatch(text)).ToList();

    /// <summary>The field on a board card naming the person it depends on: "[chi:: Chicca]".</summary>
    public const string CardField = "chi";

    /// <summary>Days without hearing someone a card waits on before the mentor flags it (⚠).</summary>
    public const int StaleContactDays = 3;

    /// <summary>
    /// The open cards with a <see cref="CardField"/>, the ones waiting ("In attesa") first, with the person of the
    /// Persone note it names (by name or nickname), when there is one.
    /// </summary>
    public static IReadOnlyList<PersonOnCard> OnCards(ProjectBoard board, IReadOnlyList<Person> people) =>
        board.Columns.Where(c => c.Key is not ("fatti" or "rifiutati" or "appunti"))
            .SelectMany(c => c.Items.Select(i => (Column: c, Item: i)))
            .Where(x => x.Item.Field(CardField) is not null && !x.Item.Done && !x.Item.Rejected)
            .Select(x =>
            {
                var name = x.Item.Field(CardField)!;
                var person = Find(people, name) ?? Named(people, name).FirstOrDefault();
                return new PersonOnCard(x.Item, x.Column, name, person);
            })
            .OrderBy(w => w.Item.Waiting || w.Column.Key == "attesa" ? 0 : 1)
            .ThenBy(w => w.Person?.LastContact ?? DateOnly.MinValue) // the people not heard for longest first
            .ThenBy(w => w.Item.Date ?? DateOnly.MaxValue)
            .ToList();

    /// <summary>One line for the chat: the card, who it depends on and, from the note, their role and when to reach them.</summary>
    public static string Line(PersonOnCard card, DateOnly today)
    {
        var what = card.Item.Id is { } id ? $"**{id}** · {card.Item.Title}" : card.Item.Title;
        var waiting = card.Item.Waiting || card.Column.Key == "attesa";
        var since = waiting && card.Item.Date is { } d && d < today ? $" da {today.DayNumber - d.DayNumber} giorni" : "";
        var who = card.Person is { } p ? $"**{p.Display}**" + (p.Role.Length > 0 ? $", {p.Role}" : "") : $"**{card.Name}**";
        var line = $"- {what.Replace("`", "")} — {(waiting ? $"aspetta{since}" : "da sentire:")} {who}";
        if (card.Person is not { } person)
        {
            return line;
        }

        // Waiting on someone not heard for a few days: say it, that is the nudge.
        var stale = waiting && (person.LastContact is not { } last || today.DayNumber - last.DayNumber >= StaleContactDays);
        line += $" ({(stale ? "⚠ " : "")}{person.LastContactLabel(today)})";
        return person.Notes.Length > 0 ? $"{line} · _{Inline(person.Notes)}_" : line;
    }

    /// <summary>Matches any way the person is called (whole words, any case): for questions and for notes citing them.</summary>
    public static Regex Mentions(Person person) =>
        new($@"(?<!\w)(?:{string.Join("|", person.Aliases.Where(a => a.Length > 2 || person.Nicknames.Contains(a)).Select(Regex.Escape))})(?!\w)",
            RegexOptions.IgnoreCase);

    /// <summary>One person as a compact block for the local model's context.</summary>
    public static string Describe(Person person)
    {
        var parts = new List<string>
        {
            $"- **{person.Name}**" + (person.Nicknames.Count > 0 ? $" (detto/a {string.Join(", ", person.Nicknames)})" : "")
            + (person.Role.Length > 0 ? $" — {person.Role}" : ""),
        };
        if (person.Description.Length > 0)
        {
            parts.Add($"  Si occupa di: {Inline(person.Description)}");
        }

        if (person.Notes.Length > 0)
        {
            parts.Add($"  Note: {Inline(person.Notes)}");
        }

        if (person.Communication.Length > 0)
        {
            parts.Add($"  Come comunicare: {Inline(person.Communication)}");
        }

        if (person.Relationship.Length > 0)
        {
            parts.Add($"  Rapporto: {person.Relationship}"
                      + (person.Relationship == "critico"
                          ? " (molto delicato: solo il necessario, per iscritto e con i fatti; per un tema importante passare da qualcuno con cui va meglio o dal responsabile)"
                          : person.NeedsCare ? " (preparare bene la conversazione; per un tema delicato, valutare se c'è qualcuno con cui va meglio)" : ""));
        }

        parts.Add(person.LastContact is { } last ? $"  Sentita l'ultima volta: {last:yyyy-MM-dd}" : "  Mai sentita (nessuna data segnata)");
        return string.Join("\n", parts);
    }

    [GeneratedRegex(@"^##[ \t]+(?<name>[^\n#]+?)[ \t]*$", RegexOptions.Multiline)]
    private static partial Regex Heading();

    [GeneratedRegex(@"^\s*[-*]\s*\*\*(?<name>Id|Compito|Ruolo|Soprannom[ei]|Alias|Descrizione|Note|Sentit[ao]|Rapporto|Come comunicare)\s*:?\s*\*\*\s*:?\s*(?<value>.*)$", RegexOptions.IgnoreCase)]
    private static partial Regex Field();

    [GeneratedRegex(@"\bchi\b|\bcon chi\b|\ba chi\b|\bsentire\b|\bcontatt|\bcomunic|\bparl(are|o|arne)\b|\breferent|\bpersone?\b|\bscriver(e|gli|le)\b|\bchieder(e|gli|le)\b",
        RegexOptions.IgnoreCase)]
    private static partial Regex AsksWho();
}
