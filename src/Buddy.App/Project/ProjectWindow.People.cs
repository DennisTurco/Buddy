using System.Text;
using System.Text.RegularExpressions;
using Buddy.Core.Vault;

namespace Buddy.App.Project;

/// <summary>
/// 👥 Persone: the people of the project and what was said with them, their form, aliases and merges, and the
/// next conversation to prepare or mark as done.
/// </summary>
public partial class ProjectWindow
{
    /// <summary>The project's people and the shared ones (the company's, in the shared notes folder), read now.</summary>
    private PeopleBook LoadPeople() => PeopleBook.Load(_vault, _settings);

    /// <summary>The names and nicknames of the Persone page, for the suggestions under a field.</summary>
    private IReadOnlyList<string> PeopleNames() =>
        LoadPeople().All.SelectMany(p => p.Nicknames.Prepend(p.Name)).Distinct(StringComparer.CurrentCultureIgnoreCase).ToList();

    /// <summary>The titles of the project's notes, for "[[" in a field.</summary>
    private IReadOnlyList<string> NoteTitles() =>
        _vault.Notes.Select(n => n.Title).Distinct(StringComparer.CurrentCultureIgnoreCase).OrderBy(t => t, StringComparer.CurrentCultureIgnoreCase).ToList();

    /// <summary>The types written on the board's cards ([tipo:: …]), for the card form.</summary>
    private IReadOnlyList<string> CardTypes() =>
        (_board?.Columns ?? []).SelectMany(c => c.Items).Select(i => i.Field("tipo", "type")).OfType<string>()
            .Where(t => t.Trim().Length > 0).Distinct(StringComparer.CurrentCultureIgnoreCase).ToList();

    /// <summary>A field where a person's name is written: the Persone page's names suggested while typing.</summary>
    private void SuggestPeople(Avalonia.Controls.TextBox box) => Completion.Attach(box, PeopleNames(), null);

    /// <summary>A text field: after "[[" the notes' titles suggested, so the link is right.</summary>
    private void SuggestLinks(Avalonia.Controls.TextBox box) => Completion.Attach(box, null, NoteTitles());

    private PageContent PeoplePage(string filter)
    {
        var note = NoteTitled(People.Note);
        var book = LoadPeople();
        var people = book.All;
        foreach (var file in people.Where(p => p.Id.Length == 0).Select(book.FileOf).Distinct())
        {
            // Once per note: everyone gets a stable id (the vault watcher then shows the note as written).
            try
            {
                People.EnsureIds(file);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Read-only or busy: the ids are written at the next edit.
            }
        }

        var others = _vault.Notes.Where(n => note is null || n.RelativePath != note.RelativePath).ToList();
        var onCards = _board is null ? [] : People.OnCards(_board, people);
        var episodes = Episodes.Read(Episodes.PathFor(_settings));
        var said = Said.Company(_vault, _settings); // the registries and the calls, of the company's projects too: what each one said or owes
        var duplicates = People.LikelyDuplicates(people);
        var cards = people
            .Where(p => filter.Length == 0 || p.Raw.Contains(filter, StringComparison.CurrentCultureIgnoreCase))
            .Select(p =>
            {
                var theirs = onCards.Where(c => c.Person == p).ToList();
                // Full name or nickname: a first name alone would count every namesake.
                var pattern = new Regex($@"(?<!\w)(?:{string.Join("|", p.Nicknames.Prepend(p.Name).Select(Regex.Escape))})(?!\w)", RegexOptions.IgnoreCase);
                var citedIn = others.Where(n => pattern.IsMatch(n.Content)).Select(n => n.Title).ToList();
                var today = DateOnly.FromDateTime(DateTime.Today);
                var chips = new List<Chip>
                {
                    new("👥 " + p.LastContactLabel(today),
                        theirs.Any(c => c.Column.Key == "attesa") && (p.LastContact is not { } last || today.DayNumber - last.DayNumber >= People.StaleContactDays)
                            ? ChipKind.Warm
                            : ChipKind.Plain),
                };
                if (book.IsShared(p))
                {
                    chips.Add(new Chip("comune", ChipKind.Plain)); // written in the shared notes, seen by the other projects too
                }

                if (p.Relationship.Length > 0)
                {
                    chips.Add(new Chip($"🤝 {p.Relationship}", p.Relationship switch
                    {
                        "ottimo" or "buono" => ChipKind.Good,
                        "delicato" => ChipKind.Warm,
                        "critico" => ChipKind.Hot,
                        _ => ChipKind.Plain,
                    }));
                }

                var lived = Episodes.Involving(episodes, p);
                var theirSaid = SaidBy(said, p);
                var owes = theirSaid.Where(e => e.IsOpenCommitment).ToList();
                if (owes.Count > 0)
                {
                    chips.Add(new Chip($"✅ ti deve {owes.Count} cos{(owes.Count == 1 ? "a" : "e")}", owes.Any(e => e.IsLate(today)) ? ChipKind.Hot : ChipKind.Warm));
                }

                if (lived.Count > 0)
                {
                    chips.Add(new Chip($"📓 {lived.Count} episod{(lived.Count == 1 ? "io" : "i")}", ChipKind.Plain));
                }

                if (theirs.Count > 0)
                {
                    chips.Add(new Chip($"👤 {theirs.Count} card", theirs.Any(c => c.Column.Key == "attesa") ? ChipKind.Warm : ChipKind.Plain));
                }

                if (citedIn.Count > 0)
                {
                    chips.Add(new Chip($"in {citedIn.Count} not{(citedIn.Count == 1 ? "a" : "e")}", ChipKind.Plain));
                }

                if (p.Notes.Length == 0)
                {
                    chips.Add(new Chip("senza note su quando sentirla", ChipKind.Warm));
                }

                var twins = duplicates.Where(d => d.First == p || d.Second == p).Select(d => d.First == p ? d.Second : d.First).ToList();
                if (twins.Count > 0)
                {
                    chips.Add(new Chip("🔗 forse è anche " + string.Join(", ", twins.Select(t => t.Name)), ChipKind.Warm));
                }

                var body = new StringBuilder();
                // A list stays a list (each line an item); a single line is inline after its label.
                void Section(string? label, string value)
                {
                    if (value.Length == 0)
                    {
                        return;
                    }

                    var text = People.IsList(value) ? People.AsList(value) : value;
                    body.AppendLine(label is null ? text : People.IsList(value) ? $"**{label}:**\n\n{text}" : $"**{label}:** {text}").AppendLine();
                }

                Section(null, p.Description);
                Section("Come comunicare", p.Communication);
                Section("Note", p.Notes);
                if (Episodes.LessonLine(episodes, p) is { Length: > 0 } lesson)
                {
                    body.AppendLine(lesson).AppendLine();
                }

                if (owes.Count > 0)
                {
                    Section("Ti deve", string.Join("\n", owes.Take(4).Select(e => $"- {(e.IsLate(today) ? "⚠ " : "")}{(e.Due is { } due ? $"entro {due.ToString("d MMM", Italian)} · " : "")}{e.Text}")));
                }

                var recent = theirSaid.Where(e => !e.IsOpenCommitment).Take(3).ToList();
                if (recent.Count > 0)
                {
                    Section("Ultime cose dette", string.Join("\n", recent.Select(e => $"- {e.Date.ToString("d MMM", Italian)} · *{e.KindWord}* · {e.Text}")));
                }

                if (lived.Count > 0)
                {
                    Section("Ultimi episodi", string.Join("\n", lived.Take(3).Select(e => $"- {e.Date.ToString("d MMM", Italian)} · {e.Title}")));
                }

                if (theirs.Count > 0)
                {
                    body.AppendLine("**Card:** " + string.Join(", ", theirs.Select(c =>
                        $"{(c.Item.Id ?? PlainTitle(c.Item.Title, 40)).Replace("`", "")} ({c.Column.Title})"))).AppendLine();
                }

                if (citedIn.Count > 0)
                {
                    body.AppendLine($"Citata in: {string.Join(", ", citedIn.Take(6).Select(c => $"[[{c}]]"))}{(citedIn.Count > 6 ? "…" : "")}");
                }

                return new PageCard(p.Display, p.Role.Length > 0 ? p.Role : null, chips, NoteLinks.ToMarkdown(body.ToString().TrimEnd()),
                    PersonTarget + p.Name, "#E39BC4")
                {
                    OpensPanel = true,
                    Actions = [new PageCardAction("✏ Modifica", $"La scheda di {p.Name}", "") { Local = PersonEditAction + p.Name },
                        new PageCardAction("👤 Sentita oggi", $"Segna che hai sentito {p.Name} oggi", "") { Local = PersonHeardAction + p.Name },
                        new PageCardAction("🗣 Prepara una conversazione", $"Claude ti aiuta a preparare cosa dire a {p.Name}", "") { Local = ChatCommandAction + "/prepara " + (p.Nicknames.Count > 0 ? p.Nicknames[0] : p.Name) },
                        new PageCardAction("🧠 Cosa ci siamo detti", $"Claude riassume cosa ti sei detto con {p.Name}: accordi, impegni aperti, decisioni, con le fonti",
                        Buddy.Core.Vault.SaidQuery.Prompt($"Cosa ci siamo detti con {p.Name}? Accordi, impegni aperti (suoi e miei), decisioni e cose utili da ricordare, dalla più recente.",
                            said, CallTranscripts.WithShared(_vault, _settings), people, _settings.Mentor.UserName, _settings.ProjectPath, today)),
                        new PageCardAction("🏷 Alias…", $"Aggiungi altri nomi con cui compare {p.Name}: soprannomi, utente GitHub, nickname", "") { Local = PersonAliasAction + p.Name },
                        new PageCardAction("🔗 Unisci…", $"{p.Name} è scritta due volte? Scegli l'altra scheda: diventa un alias di questa e le informazioni si uniscono", "")
                            { Local = PersonMergeAction + p.Name },
                        .. (book.IsShared(p) || !SharedNotes.Has(_settings) ? Array.Empty<PageCardAction>() : [MoveToSharedButton(MovePersonAction + p.Name, "la scheda")])],
                };
            }).ToList();
        if (filter.Length == 0)
        {
            cards.InsertRange(0, CandidateCards(people, said));
        }

        return new PageContent(
            !book.Exists ? "Nel vault non c'è ancora la nota «Persone»: la crea la prima «Nuova persona»."
                : $"{people.Count} persone{(book.SharedFile is null ? " del progetto" : people.Any(book.IsShared) ? $" (di cui {people.Count(book.IsShared)} comuni)" : "")} · click su una persona per modificarla · chiedi al Buddy «con chi parlo di …?»",
            null, cards,
            [
                new PageButton("＋ Nuova persona", "person:new", book.ProjectFile is null && book.SharedFile is not null
                    ? "Una scheda in Persone.md delle note comuni: nome, soprannome, compito, descrizione e note"
                    : "Una scheda in Persone.md: nome, soprannome, compito, descrizione e note"),
                new PageButton("🗣 Prepara conversazione…", "person:prepare",
                    "Come impostare una conversazione con una persona e la bozza del primo messaggio (anche /prepara in chat)"),
                new PageButton("🔗 Unisci persone…", "person:merge", "Due schede della stessa persona (nome, utente GitHub, soprannome): una diventa alias dell'altra"),
                new PageButton("✅ Ho sentito…", "person:contacted", "Segna che oggi hai sentito una persona (anche /sentita nome in chat)"),
                new PageButton("📄 Apri la nota", "person:note", "La nota Persone.md così com'è scritta nel vault"),
            ],
            filter.Length > 0 ? "Nessuna persona corrisponde alla ricerca." : "Ancora nessuna persona: aggiungine una con «＋ Nuova persona».");
    }

    private const string PersonAddAction = "person:add:";
    private const string NotAPersonAction = "person:not:";

    /// <summary>
    /// "Forse manca qualcuno": names the notes treat as people with no card yet, at the top of the page, each with
    /// why and where; ＋ Aggiungi opens the form with the name, 🙈 hides it for good.
    /// </summary>
    private IEnumerable<PageCard> CandidateCards(IReadOnlyList<Person> people, IReadOnlyList<SaidEntry> said)
    {
        var others = _vault.Notes.ToList();
        var shown = PeopleCandidates.Find(others, people, said, _settings.Mentor.UserName, new NotAPersonSet());
        return shown.Select(c => new PageCard("Forse manca: " + c.Name, "non ha ancora una scheda",
            c.Reasons.Select(r => new Chip(r, ChipKind.Warm)).Append(new Chip($"in {c.Notes.Count} not{(c.Notes.Count == 1 ? "a" : "e")}", ChipKind.Plain)).ToList(),
            NoteLinks.ToMarkdown("Citata in: " + string.Join(", ", c.Notes.Take(6).Select(n => $"[[{n}]]")) + (c.Notes.Count > 6 ? "…" : "")),
            null, "#A29DB8")
        {
            IsQuiet = true,
            Actions =
            [
                new PageCardAction("＋ Aggiungi", $"Crea la scheda di {c.Name} in Persone.md (la completi nel modulo)", "") { Local = PersonAddAction + c.Name },
                new PageCardAction("🙈 Non è una persona", $"Non proporre più «{c.Name}»", "") { Local = NotAPersonAction + c.Name },
            ],
        });
    }

    /// <summary>The names hidden with 🙈, read from the settings as they are asked for.</summary>
    private sealed class NotAPersonSet : IReadOnlySet<string>
    {
        public bool Contains(string item) => SettingsStore.NotAPerson(item);

        public int Count => 0;

        public IEnumerator<string> GetEnumerator() => Enumerable.Empty<string>().GetEnumerator();

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();

        public bool IsProperSubsetOf(IEnumerable<string> other) => throw new NotSupportedException();

        public bool IsProperSupersetOf(IEnumerable<string> other) => throw new NotSupportedException();

        public bool IsSubsetOf(IEnumerable<string> other) => throw new NotSupportedException();

        public bool IsSupersetOf(IEnumerable<string> other) => throw new NotSupportedException();

        public bool Overlaps(IEnumerable<string> other) => throw new NotSupportedException();

        public bool SetEquals(IEnumerable<string> other) => throw new NotSupportedException();
    }

    /// <summary>＋ Aggiungi on a proposed name: the new person's form with the name in it.</summary>
    internal async Task AddCandidateAsync(string name)
    {
        if (await PersonFormAsync(new PersonFields(name, "", "", "", "", "", "", null), isNew: true) is not { } person)
        {
            return;
        }

        var path = LoadPeople().NewPersonFile;
        if (await WriteAsync(() => People.Add(path, People.Format(person))))
        {
            AfterEdit();
        }
    }

    /// <summary>The form of a person, empty for a new one or filled in to edit; null when cancelled.</summary>
    internal Func<PersonFields?, Task<PersonFields?>>? ShowPersonForm { get; set; }

    private async Task<PersonFields?> PersonFormAsync(PersonFields? person, bool isNew = false)
    {
        if (ShowPersonForm is { } stub)
        {
            return await stub(person); // tests
        }

        var values = await Settings.Dialogs.FormAsync(this, person is null || isNew ? "Nuova persona" : $"Modifica «{person.Name}»",
            new Settings.Dialogs.Field("Nome", person?.Name ?? "", Required: true),
            new Settings.Dialogs.Field("Soprannomi e alias (come la chiamate, utente GitHub, nickname…; separati da virgola)", person?.Nicknames ?? ""),
            new Settings.Dialogs.Field("Compito (ruolo nel progetto, es. product owner, DBA, tester)", person?.Role ?? ""),
            new Settings.Dialogs.Field("Descrizione (di cosa si occupa, per cosa sentirla)", person?.Description ?? "", Multiline: true, Height: 80, Prepare: SuggestLinks),
            new Settings.Dialogs.Field("Sentita l'ultima volta", person?.LastContact?.ToString("yyyy-MM-dd") ?? "", IsDate: true, Hint: "Mai sentita"),
            // How to work with them: read before a talk, not every time: folded, open when something is written.
            new Settings.Dialogs.Field("Rapporto (cosa serve per lavorarci bene, non un giudizio sulla persona)", person?.Relationship ?? "",
                Choices: People.Relationships, Fold: PersonFold),
            new Settings.Dialogs.Field("Come comunicare (cosa funziona: per iscritto, brevi, con i dati, orari…)", person?.Communication ?? "",
                Multiline: true, Height: 80, Fold: PersonFold),
            new Settings.Dialogs.Field("Note (quando contattarla, cosa chiederle)", person?.Notes ?? "", Multiline: true, Height: 100, Prepare: SuggestLinks, Fold: PersonFold));
        return values is null ? null : new PersonFields(values[0], values[1], values[2], values[3], values[7], values[5], values[6],
            DateOnly.TryParse(values[4], System.Globalization.CultureInfo.InvariantCulture, out var heard) ? heard : null);
    }

    private const string PersonFold = "Come lavorarci: rapporto, comunicazione, note";

    private async Task NewPersonAsync()
    {
        if (await PersonFormAsync(null) is not { } person)
        {
            return;
        }

        var path = LoadPeople().NewPersonFile;
        if (await WriteAsync(() => People.Add(path, People.Format(person))))
        {
            AfterEdit();
        }
    }

    /// <summary>
    /// "✏ Modifica…": the same form, filled in; the person's section is rewritten (the date of the last contact kept).
    /// With the page filtered down to one person (e.g. from Ctrl+K) that one, otherwise it asks who.
    /// </summary>
    internal async Task EditPersonAsync(string? name = null)
    {
        var book = LoadPeople();
        if (!book.Exists)
        {
            await Settings.Dialogs.ShowMessageAsync(this, "Aggiungi prima qualcuno con «＋ Nuova persona».");
            return;
        }

        var people = book.All;
        var filter = Filter.Text?.Trim() ?? "";
        var shown = people.Where(p => filter.Length == 0 || p.Raw.Contains(filter, StringComparison.CurrentCultureIgnoreCase)).ToList();
        name ??= shown.Count == 1 ? shown[0].Name
            : await Settings.Dialogs.AskAsync(this, "Modifica persona",
                "Chi vuoi modificare? (nome o soprannome)\nPersone: " + string.Join(", ", people.Select(p => p.Nicknames.Count > 0 ? p.Nicknames[0] : p.Name)) + ".");
        if (string.IsNullOrWhiteSpace(name))
        {
            return;
        }

        if (People.Find(people, name) is not { } person)
        {
            await Settings.Dialogs.ShowMessageAsync(this, $"Nelle Persone non trovo «{name.Trim()}».");
            return;
        }

        if (await PersonFormAsync(person.Fields) is not { } edited)
        {
            return;
        }

        if (await WriteAsync(() => People.Update(book.FileOf(person), person.Id.Length > 0 ? person.Id : person.Name, edited, expected: person.Raw)))
        {
            if (filter.Equals(person.Name, StringComparison.CurrentCultureIgnoreCase) && edited.Name.Trim() != person.Name)
            {
                Filter.Text = edited.Name.Trim(); // renamed while the page showed just them: keep showing them
            }

            AfterEdit();
        }
    }

    /// <summary>Card buttons of a person: "person:alias:Name" adds aliases, "person:merge:Name" joins a duplicate into them.</summary>
    private const string PersonAliasAction = "person:alias:";

    private const string PersonMergeAction = "person:merge:";

    /// <summary>"✏ Modifica" and "👤 Sentita oggi" in a person's side panel.</summary>
    private const string PersonEditAction = "person:edit:";

    private const string PersonHeardAction = "person:heard:";

    /// <summary>"🏷 Alias…": more names the person goes by, added to their nicknames (so they are recognised and not added again).</summary>
    private async Task AddPersonAliasesAsync(string name)
    {
        var book = LoadPeople();
        if (book.Find(name) is not { } person)
        {
            return;
        }

        var aliases = await Settings.Dialogs.AskAsync(this, $"Alias di {person.Name}",
            "Altri nomi con cui compare (soprannome, utente GitHub, nickname nelle call…), separati da virgola."
            + (person.Nicknames.Count > 0 ? $"\nHa già: {string.Join(", ", person.Nicknames)}." : ""));
        if (string.IsNullOrWhiteSpace(aliases))
        {
            return;
        }

        if (await WriteAsync(() => People.AddAliases(book.FileOf(person), person.Name, aliases)))
        {
            AfterEdit();
        }
    }

    /// <summary>
    /// "🔗 Unisci…": two cards of the same person become one. The one kept is <paramref name="keep"/> (from its card) or
    /// the first chosen; the other is chosen from the list, the likely duplicates first. Asks before writing.
    /// </summary>
    private async Task MergePeopleAsync(string? keep = null)
    {
        var book = LoadPeople();
        if (!book.Exists)
        {
            await Settings.Dialogs.ShowMessageAsync(this, "Aggiungi prima qualcuno con «＋ Nuova persona».");
            return;
        }

        var people = book.All;
        if (people.Count < 2)
        {
            await Settings.Dialogs.ShowMessageAsync(this, "Servono almeno due persone per unirle.");
            return;
        }

        var duplicates = People.LikelyDuplicates(people);
        bool Twins(Person p, Person? of) => of is null
            ? duplicates.Any(d => d.First == p || d.Second == p)
            : duplicates.Any(d => (d.First == p && d.Second == of) || (d.First == of && d.Second == p));
        IReadOnlyList<Settings.Dialogs.Choice> Ordered(Person? of) =>
            people.Where(p => p != of)
                .OrderBy(p => Twins(p, of) ? 0 : 1)
                .Select(p => new Settings.Dialogs.Choice(p.Display, (Twins(p, of) ? "forse doppione · " : "") + p.Role, p.Name))
                .ToList();

        keep ??= await Settings.Dialogs.PickAsync(this, "Unisci persone", "Quale scheda tieni? (il suo nome resta quello principale)", Ordered(null));
        if (keep is null || People.Find(people, keep) is not { } kept)
        {
            return;
        }

        var other = await Settings.Dialogs.PickAsync(this, "Unisci persone",
            $"Quale scheda è sempre {kept.Name}? Il suo nome e i suoi soprannomi diventano alias di {kept.Name}, le informazioni si uniscono e la sua scheda sparisce.",
            Ordered(kept));
        if (other is null || People.Find(people, other) is not { } duplicate)
        {
            return;
        }

        if (book.FileOf(kept) != book.FileOf(duplicate))
        {
            await Settings.Dialogs.ShowMessageAsync(this,
                $"«{kept.Name}» e «{duplicate.Name}» sono in due note diverse (una nel progetto, una nelle note comuni): "
                + "sposta a mano la scheda in una delle due, poi uniscile da qui.");
            return;
        }

        if (!await Settings.Dialogs.ConfirmAsync(this,
                $"Unisco «{duplicate.Display}» in «{kept.Display}»?\n\n«{duplicate.Name}» diventa un alias di {kept.Name}; descrizione, note e come comunicare si sommano "
                + $"e la scheda di {duplicate.Name} viene tolta dalla nota Persone.", "Unisci"))
        {
            return;
        }

        if (await WriteAsync(() => People.Merge(book.FileOf(kept), kept.Id.Length > 0 ? kept.Id : kept.Name,
                duplicate.Id.Length > 0 ? duplicate.Id : duplicate.Name, kept.Raw, duplicate.Raw)))
        {
            AfterEdit();
        }
    }

    /// <summary>"🗣 Prepara conversazione…": who and about what, then /prepara in the chat (Claude answers there).</summary>
    private async Task PrepareConversationAsync()
    {
        var people = LoadPeople().All;
        var filter = Filter.Text?.Trim() ?? "";
        var shown = people.Where(p => filter.Length > 0 && p.Raw.Contains(filter, StringComparison.CurrentCultureIgnoreCase)).ToList();
        var text = await Settings.Dialogs.AskAsync(this, "Prepara una conversazione",
            "Con chi e di cosa? (es. «Chicca rilascio di venerdì»)\nPersone: "
            + string.Join(", ", people.Select(p => p.Nicknames.Count > 0 ? p.Nicknames[0] : p.Name)) + ".",
            shown.Count == 1 ? (shown[0].Nicknames.Count > 0 ? shown[0].Nicknames[0] : shown[0].Name) + " " : "");
        if (!string.IsNullOrWhiteSpace(text))
        {
            ChatCommandRequested?.Invoke($"/prepara {text.Trim()}");
        }
    }

    private async Task MarkContactedAsync()
    {
        var book = LoadPeople();
        if (!book.Exists)
        {
            await Settings.Dialogs.ShowMessageAsync(this, "Aggiungi prima qualcuno con «＋ Nuova persona».");
            return;
        }

        var people = book.All;
        var name = await Settings.Dialogs.AskAsync(this, "Ho sentito…",
            "Chi hai sentito oggi? (nome o soprannome)\nPersone: " + string.Join(", ", people.Select(p => p.Nicknames.Count > 0 ? p.Nicknames[0] : p.Name)) + ".");
        if (string.IsNullOrWhiteSpace(name))
        {
            return;
        }

        Person? marked = null;
        if (await WriteAsync(() => marked = book.FileOf(name) is { } file ? People.MarkContacted(file, name, DateOnly.FromDateTime(DateTime.Today)) : null))
        {
            if (marked is null)
            {
                await Settings.Dialogs.ShowMessageAsync(this, $"Nelle Persone non trovo «{name.Trim()}».");
                return;
            }

            AfterEdit();
        }
    }
}
