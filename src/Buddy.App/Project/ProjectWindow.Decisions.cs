using System.Text.RegularExpressions;
using Buddy.Core.Vault;

namespace Buddy.App.Project;

/// <summary>
/// ⚖ Decisioni and 📖 Glossario: the vault's decisions and terms as cards, and new ones added from the page.
/// </summary>
public partial class ProjectWindow
{
    private VaultNote? NoteTitled(string title) =>
        _vault.Notes.Where(n => n.Title.Equals(title, StringComparison.OrdinalIgnoreCase)).OrderBy(n => n.RelativePath.Length).FirstOrDefault();

    /// <summary>The shared folder's note titled <paramref name="title"/> (the company's), null without one.</summary>
    private VaultNote? SharedNoteTitled(string title) => SharedNotes.Read(_settings.SharedNotesPath, title, _settings.ProjectPath);

    /// <summary>"Vale per" in the forms of a decision or a term, when there is a shared notes folder; null otherwise.</summary>
    private Settings.Dialogs.Field? ScopeField() =>
        SharedNotes.Has(_settings) ? new Settings.Dialogs.Field("Vale per", ProjectScope, Choices: [ProjectScope, SharedScope]) : null;

    /// <summary>The project's terms and the company's it does not define itself (for cleaning a call's names and words).</summary>
    private List<GlossaryTerm> AllTerms()
    {
        var own = NoteTitled(Glossary.Note) is { } note ? Glossary.Parse(note.Content) : [];
        var shared = SharedNoteTitled(Glossary.Note) is { } sharedNote ? Glossary.Parse(sharedNote.Content) : [];
        return own.Concat(shared.Where(t => !own.Any(o => o.Term.Equals(t.Term, StringComparison.CurrentCultureIgnoreCase)))).ToList();
    }

    // ---- Sposta in comune ------------------------------------------------------------------------------------

    /// <summary>Card buttons that move a project's decision, term or person to the company's notes (the shared folder).</summary>
    private const string MoveDecisionAction = "shared:decision:";

    private const string MoveTermAction = "shared:term:";

    private const string MovePersonAction = "shared:person:";

    private static PageCardAction MoveToSharedButton(string local, string what) =>
        new("↗ Sposta in comune", $"Vale per tutta l'azienda: sposta {what} nelle note comuni, così la vedono tutti i suoi progetti", "") { Local = local };

    /// <summary>
    /// "↗ Sposta in comune": after a confirmation, the item leaves the project's note and goes in the shared one, as
    /// it is. Returns false when <paramref name="local"/> is not one of these actions.
    /// </summary>
    private async Task<bool> MoveToSharedAsync(string local)
    {
        string? Rest(string prefix) => local.StartsWith(prefix, StringComparison.Ordinal) ? local[prefix.Length..] : null;
        if (Rest(MoveDecisionAction) is null && Rest(MoveTermAction) is null && Rest(MovePersonAction) is null)
        {
            return false;
        }

        if (!SharedNotes.Has(_settings))
        {
            return true;
        }

        var folder = _settings.SharedNotesPath;
        string? message = null;
        bool ok;
        if (Rest(MoveDecisionAction) is { } raw && NoteTitled(Decisions.Note) is { } decisions)
        {
            if (!await Settings.Dialogs.ConfirmAsync(this, "Spostare la decisione nelle note comuni? Varrà per tutti i progetti dell'azienda e non sarà più nelle Decisioni del progetto.", "Sposta"))
            {
                return true;
            }

            ok = await WriteAsync(() => SharedNotes.MoveDecision(FullPath(decisions.RelativePath), folder, raw));
        }
        else if (Rest(MoveTermAction) is { } term && NoteTitled(Glossary.Note) is { } glossary)
        {
            if (!await Settings.Dialogs.ConfirmAsync(this, $"Spostare «{term}» nel glossario comune? Varrà per tutti i progetti dell'azienda.", "Sposta"))
            {
                return true;
            }

            var added = true;
            ok = await WriteAsync(() => added = SharedNotes.MoveTerm(FullPath(glossary.RelativePath), folder, term));
            if (ok && !added)
            {
                message = $"«{term}» era già nel glossario comune: ho tolto quello del progetto e tenuto il significato comune.";
            }
        }
        else if (Rest(MovePersonAction) is { } name && LoadPeople() is { ProjectFile: { } projectPeople } book && book.Find(name) is { } person && !book.IsShared(person))
        {
            if (!await Settings.Dialogs.ConfirmAsync(this, $"Spostare la scheda di {person.Name} nelle Persone comuni? La vedranno tutti i progetti dell'azienda.", "Sposta"))
            {
                return true;
            }

            ok = await WriteAsync(() => People.Move(projectPeople, book.SharedFile ?? SharedNotes.NewPath(folder, People.Note), person.Name, person.Raw));
        }
        else
        {
            return true;
        }

        if (ok)
        {
            if (message is not null)
            {
                await Settings.Dialogs.ShowMessageAsync(this, message);
            }

            _vault.Refresh();
            AfterEdit();
        }

        return true;
    }

    // ---- Modifica ---------------------------------------------------------------------------------------------

    /// <summary>"✏ Modifica" on a decision or a term: the line as written follows the prefix (the shared note's for "shared").</summary>
    private const string EditDecisionAction = "edit:decision:";

    private const string EditSharedDecisionAction = "edit:shared-decision:";

    private const string EditTermAction = "edit:term:";

    private const string EditSharedTermAction = "edit:shared-term:";

    /// <summary>
    /// "✏ Modifica": the same form as for a new one, filled in; the line is replaced where it is (its date kept). Returns
    /// false when <paramref name="local"/> is not one of these actions.
    /// </summary>
    private async Task<bool> EditEntryAsync(string local)
    {
        string? Rest(string prefix) => local.StartsWith(prefix, StringComparison.Ordinal) ? local[prefix.Length..] : null;
        string? Path(VaultNote? note, bool shared) => note is null ? null
            : shared ? System.IO.Path.Combine(_settings.SharedNotesPath, note.RelativePath) : FullPath(note.RelativePath);

        if ((Rest(EditDecisionAction) ?? Rest(EditSharedDecisionAction)) is { } raw)
        {
            var shared = Rest(EditSharedDecisionAction) is not null;
            var path = Path(shared ? SharedNoteTitled(Decisions.Note) : NoteTitled(Decisions.Note), shared);
            if (path is null || Decisions.Parse(raw, _settings.TaskIdPattern).FirstOrDefault() is not { } d)
            {
                return true;
            }

            var values = await Settings.Dialogs.FormAsync(this, "Modifica la decisione",
                new("Cosa si è deciso", d.What, Required: true, Multiline: true, Height: 90, Prepare: SuggestLinks),
                new("Perché", d.Why is null or "—" ? "" : d.Why, Multiline: true, Height: 90, Hint: "Il motivo e chi l'ha deciso", Prepare: SuggestLinks),
                new("Task", d.TaskId ?? "", Hint: "Facoltativo, es. NUSR-2367"),
                new("Da rivedere il", d.Review?.ToString("yyyy-MM-dd") ?? "", IsDate: true, Hint: "Nessuna data"));
            if (values is null)
            {
                return true;
            }

            var line = Decisions.Format(d.Date ?? DateOnly.FromDateTime(DateTime.Today), values[0], values[1], values[2].Length > 0 ? values[2].ToUpperInvariant() : null,
                DateOnly.TryParse(values[3], System.Globalization.CultureInfo.InvariantCulture, out var review) ? review : null);
            if (await WriteAsync(() => ReplaceLine(path, raw, line)))
            {
                AfterEdit();
            }

            return true;
        }

        if ((Rest(EditTermAction) ?? Rest(EditSharedTermAction)) is { } termRaw)
        {
            var shared = Rest(EditSharedTermAction) is not null;
            var path = Path(shared ? SharedNoteTitled(Glossary.Note) : NoteTitled(Glossary.Note), shared);
            if (path is null || Glossary.Parse(termRaw).FirstOrDefault() is not { } t)
            {
                return true;
            }

            var values = await Settings.Dialogs.FormAsync(this, $"Modifica «{t.Term}»",
                new("Termine", t.Term, Required: true),
                new("Significato", t.Written, Required: true, Multiline: true, Height: 90, Hint: "Cosa vuol dire qui; anche [[Nota collegata]]", Prepare: SuggestLinks));
            if (values is not null && await WriteAsync(() => ReplaceLine(path, termRaw, Glossary.Format(values[0], values[1]))))
            {
                AfterEdit();
            }

            return true;
        }

        return false;
    }

    /// <summary>Replaces a line of a note in place (refused, with a message, if the note changed meanwhile).</summary>
    private static void ReplaceLine(string path, string oldLine, string newLine) => VaultWriter.ReplaceBlock(path, oldLine, newLine);

    private PageContent DecisionsPage(string filter)
    {
        var note = NoteTitled(Decisions.Note);
        var sharedNote = SharedNoteTitled(Decisions.Note);
        var own = note is null ? [] : Decisions.Parse(note.Content, _settings.TaskIdPattern);
        var shared = sharedNote is null ? [] : Decisions.Parse(sharedNote.Content, _settings.TaskIdPattern);
        // The company's decisions with the project's, newest first: they bind this project too.
        var all = own.Select(d => (Decision: d, Shared: false)).Concat(shared.Select(d => (Decision: d, Shared: true)))
            .OrderByDescending(x => x.Decision.Date ?? DateOnly.MinValue).ToList();
        var today = DateOnly.FromDateTime(DateTime.Today);
        var shown = all.Where(x => filter.Length == 0 || x.Decision.Raw.Contains(filter, StringComparison.CurrentCultureIgnoreCase))
            .OrderBy(x => x.Decision.IsDue(today) ? 0 : 1).ToList(); // the ones to look at again first
        var cards = shown.Select(x =>
        {
            var d = x.Decision;
            var chips = new List<Chip>();
            if (x.Shared)
            {
                chips.Add(new Chip(SharedNotes.Label, ChipKind.Plain));
            }

            if (d.TaskId is not null)
            {
                chips.Add(new Chip(d.TaskId, ChipKind.Plain));
            }

            if (d.Review is { } review)
            {
                chips.Add(d.IsDue(DateOnly.FromDateTime(DateTime.Today))
                    ? new Chip($"⏰ da rivedere dal {review.ToString("d MMM", Italian)}", ChipKind.Hot)
                    : new Chip($"⏰ si rivede il {review.ToString("d MMM yyyy", Italian)}", ChipKind.Plain));
            }

            // A short title; when the decision is longer, the text goes on from where the title stops (not said twice).
            var title = PlainTitle(d.What, 90);
            var whole = PlainTitle(d.What, int.MaxValue);
            var rest = title.EndsWith('…') && whole.Length >= title.Length - 1 ? "…" + whole[(title.Length - 1)..].TrimStart() + "\n\n" : "";
            return new PageCard(
                title,
                d.Date?.ToString("d MMMM yyyy", Italian),
                chips,
                NoteLinks.ToMarkdown(rest + (d.Why is null ? "" : $"**Perché:** {d.Why}")),
                x.Shared ? null : note?.RelativePath,
                "#F2B544")
            {
                OpensPanel = true,
                TaskId = d.TaskId,
                Actions = new[] { new PageCardAction("✏ Modifica", "Cambia cosa, perché, task o quando rivederla", "") { Local = (x.Shared ? EditSharedDecisionAction : EditDecisionAction) + d.Raw } }
                    .Concat(x.Shared || !SharedNotes.Has(_settings) ? [] : [MoveToSharedButton(MoveDecisionAction + d.Raw, "la decisione")]).ToList(),
            };
        }).ToList();
        var tasks = all.Where(x => x.Decision.TaskId is not null).Select(x => x.Decision.TaskId).Distinct().Count();
        return new PageContent(
            note is null && sharedNote is null ? "Nel vault non c'è ancora la nota «Decisioni»: la crea il primo «Registra decisione»."
                : $"{all.Count} decisioni su {tasks} task{(shared.Count > 0 ? $" (di cui {shared.Count} comuni)" : "")} · le scelte fatte e perché, che Claude non deve contraddire",
            null, cards,
            [new PageButton("＋ Registra decisione", "decision:new", "Una riga in Decisioni.md: cosa, perché e il task")],
            filter.Length > 0 ? "Nessuna decisione corrisponde alla ricerca." : "Nessuna decisione registrata.");
    }

    private async Task NewDecisionAsync()
    {
        var task = (_selected?.Item.Id) ?? "";
        var values = await Settings.Dialogs.FormAsync(this, "Registra una decisione",
            new Settings.Dialogs.Field[]
            {
                new("Cosa si è deciso", Required: true, Multiline: true, Height: 90, Hint: "Una frase: la scelta, non la discussione", Prepare: SuggestLinks),
                new("Perché", Multiline: true, Height: 90, Hint: "Il motivo e chi l'ha deciso", Prepare: SuggestLinks),
                new("Task", task, Hint: "Facoltativo, es. NUSR-2367"),
                new("Da rivedere il", IsDate: true, Hint: "Facoltativo: per una scelta fatta «per ora»"),
                ScopeField()!,
            }.Where(f => f is not null).ToArray());
        if (values is null)
        {
            return;
        }

        var line = Decisions.Format(DateOnly.FromDateTime(DateTime.Today), values[0], values[1], values[2].Length > 0 ? values[2].ToUpperInvariant() : null,
            DateOnly.TryParse(values[3], System.Globalization.CultureInfo.InvariantCulture, out var review) ? review : null);
        var path = values.Length > 4 && values[4] == SharedScope ? SharedNotes.NewPath(_settings.SharedNotesPath, Decisions.Note)
            : NoteTitled(Decisions.Note) is { } note ? FullPath(note.RelativePath) : FullPath(Decisions.Note + ".md");
        if (await WriteAsync(() =>
            {
                if (!File.Exists(path))
                {
                    File.WriteAllText(path, Decisions.Template);
                }

                VaultWriter.InsertItemFirst(path, Decisions.Section, line);
            }))
        {
            AfterEdit();
        }
    }

    // ---- Glossario ------------------------------------------------------------------------------------------

    private PageContent GlossaryPage(string filter)
    {
        var note = NoteTitled(Glossary.Note);
        var sharedNote = SharedNoteTitled(Glossary.Note);
        var own = note is null ? [] : Glossary.Parse(note.Content);
        // The company's terms the project does not define itself.
        var shared = (sharedNote is null ? [] : Glossary.Parse(sharedNote.Content))
            .Where(t => !own.Any(o => o.Term.Equals(t.Term, StringComparison.CurrentCultureIgnoreCase))).ToHashSet();
        var terms = own.Concat(shared).OrderBy(t => t.Term, StringComparer.CurrentCultureIgnoreCase).ToList();
        var others = _vault.Notes.Where(n => note is null || n.RelativePath != note.RelativePath).ToList();
        var cards = terms
            .Where(t => filter.Length == 0 || t.Term.Contains(filter, StringComparison.CurrentCultureIgnoreCase)
                                           || t.Meaning.Contains(filter, StringComparison.CurrentCultureIgnoreCase))
            .Select(t =>
            {
                var pattern = new Regex($@"(?<!\w){Regex.Escape(t.Term)}(?!\w)", RegexOptions.IgnoreCase);
                var usedIn = others.Where(n => pattern.IsMatch(n.Content)).Select(n => n.Title).ToList();
                var chips = shared.Contains(t) ? new List<Chip> { new(SharedNotes.Label, ChipKind.Plain) } : [];
                chips.Add(new(usedIn.Count == 0 ? "non citato nelle note" : $"in {usedIn.Count} not{(usedIn.Count == 1 ? "a" : "e")}", usedIn.Count == 0 ? ChipKind.Warm : ChipKind.Plain));
                var markdown = t.Meaning + (usedIn.Count == 0 ? "" : $"\n\nCitato in: {string.Join(", ", usedIn.Take(6).Select(u => $"[[{u}]]"))}{(usedIn.Count > 6 ? "…" : "")}");
                var target = t.Links.Select(NoteTitled).OfType<VaultNote>().FirstOrDefault()?.RelativePath ?? (shared.Contains(t) ? null : note?.RelativePath);
                return new PageCard(t.Term, null, chips, NoteLinks.ToMarkdown(markdown), target, "#7FD1AE")
                {
                    OpensPanel = true,
                    Actions = new[] { new PageCardAction("✏ Modifica", "Cambia il termine o il suo significato", "") { Local = (shared.Contains(t) ? EditSharedTermAction : EditTermAction) + t.Raw } }
                        .Concat(shared.Contains(t) || !SharedNotes.Has(_settings) ? [] : [MoveToSharedButton(MoveTermAction + t.Term, "il termine")]).ToList(),
                };
            }).ToList();
        return new PageContent(
            note is null && sharedNote is null ? "Nel vault non c'è ancora la nota «Glossario»: la crea il primo «Nuovo termine»."
                : $"{terms.Count} termini{(shared.Count > 0 ? $" (di cui {shared.Count} comuni)" : " del progetto")} con il loro significato · click per la nota collegata",
            null, cards,
            [new PageButton("＋ Nuovo termine", "term:new", "Una riga in Glossario.md: termine e significato")],
            filter.Length > 0 ? "Nessun termine corrisponde alla ricerca." : "Glossario vuoto.");
    }

    private async Task NewTermAsync()
    {
        var values = await Settings.Dialogs.FormAsync(this, "Nuovo termine del glossario",
            new Settings.Dialogs.Field[]
            {
                new("Termine", Required: true, Hint: "Come lo si dice in riunione"),
                new("Significato", Required: true, Multiline: true, Height: 90, Hint: "Cosa vuol dire qui; anche [[Nota collegata]]", Prepare: SuggestLinks),
                ScopeField()!,
            }.Where(f => f is not null).ToArray());
        if (values is null)
        {
            return;
        }

        var path = values.Length > 2 && values[2] == SharedScope ? SharedNotes.NewPath(_settings.SharedNotesPath, Glossary.Note)
            : NoteTitled(Glossary.Note) is { } note ? FullPath(note.RelativePath) : FullPath(Glossary.Note + ".md");
        if (await WriteAsync(() =>
            {
                if (!File.Exists(path))
                {
                    File.WriteAllText(path, Glossary.Template);
                }

                VaultWriter.AppendItem(path, Glossary.Section, Glossary.Format(values[0], values[1]));
            }))
        {
            AfterEdit();
        }
    }
}
