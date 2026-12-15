using System.Globalization;
using System.Text;
using System.Text.Json;
using Buddy.Core.Chat;
using Buddy.Core.Prompts;

namespace Buddy.Core.Vault;

/// <summary>
/// What a conversation left worth remembering: a decision, a glossary term, a fact learned, a note on a person, what
/// was said about the project (context), an idea kept without committing to it, a question still open.
/// </summary>
/// <param name="Kind">"decisione", "glossario", "appreso", "persona", "contesto", "idea" or "aperto".</param>
/// <param name="Text">The decision, the fact learned, the term's meaning or the value for the person.</param>
/// <param name="Extra">The decision's reason, the term, or the person.</param>
/// <param name="Field">For a person: "note", "come comunicare" or "si occupa di".</param>
public sealed record MemoryItem(string Kind, string Text, string Extra = "", string Field = "")
{
    /// <summary>One line for the chat: "⚖ Decisione: … (perché …)".</summary>
    public string Describe() => Kind switch
    {
        "decisione" => $"⚖ **Decisione:** {Text}" + (Extra.Length > 0 ? $" — _perché {Extra}_" : ""),
        "glossario" => $"📖 **{Extra}:** {Text}",
        "persona" => $"👥 **{Extra}** ({Field}): {Text}",
        "contesto" => $"🧭 **Contesto:** {Text}",
        "idea" => $"🌱 **Idea:** {Text}" + (Extra.Length > 0 ? $" — _{Extra}_" : ""),
        "aperto" => $"❓ **Aperto:** {Text}",
        _ => $"💡 {Text}",
    };

    /// <summary>The short label of its button: "⚖ Decisione", "📖 Termine X"…</summary>
    public string Label => Kind switch
    {
        "decisione" => "⚖ " + Short(Text),
        "glossario" => "📖 " + Short(Extra),
        "persona" => "👥 " + Short(Extra),
        "contesto" => "🧭 " + Short(Text),
        "idea" => "🌱 " + Short(Text),
        "aperto" => "❓ " + Short(Text),
        _ => "💡 " + Short(Text),
    };

    private static string Short(string text) => text.Length > 28 ? text[..27].TrimEnd() + "…" : text;
}

/// <summary>
/// The project's memory from the conversations (with Claude or the local model): the "Appreso" note (what was learned, newest first, each
/// line dated with a link back to the conversation) and the extraction of what is worth keeping from a conversation,
/// as proposals the user saves with a click (Decisioni, Glossario, Appreso, Persone, Contesto, the appunti for ideas).
/// What is saved goes back to Claude at the start of each session (<see cref="Digest"/>).
/// </summary>
public static class Memory
{
    public const string Note = "Appreso";
    public const string Section = "Voci";

    /// <summary>What was said about the project that is neither a decision nor a task: goals, constraints, who wants what.</summary>
    public const string ContextNote = "Contesto";
    public const string OpenSection = "Punti aperti";

    public const string ContextTemplate =
        "# Contesto\n\nQuello che si è detto del progetto senza che sia un task: obiettivi, vincoli, richieste, opinioni. "
        + "Lo scrive il Buddy quando lo salvi (`/ricorda`), il più recente in alto; Claude lo legge all'inizio di ogni sessione.\n\n"
        + "## " + Section + "\n\n## " + OpenSection + "\n\n";

    public const string Template =
        "# Appreso\n\nCose imparate lavorando con Claude, scritte dal Buddy quando le salvi (`/ricorda`): una per riga, "
        + "la più recente in alto, con la conversazione da cui vengono.\n\n## " + Section + "\n\n";

    /// <summary>Text of the conversation sent to the model: the latest part when longer.</summary>
    public const int MaxConversationChars = 24000;

    /// <summary>User messages a conversation needs, with an answer of a model, to be read when it is closed.</summary>
    public const int MinUserTurns = 3;

    /// <summary>
    /// True when a closed conversation is worth reading: enough of the user's messages and a model answered (Claude
    /// or the local one: a talk about the project with the local model leaves decisions too).
    /// </summary>
    public static bool WorthReading(IReadOnlyList<ChatEntry> entries) =>
        entries.Count(e => e.Speaker == Speaker.User) >= MinUserTurns && entries.Any(e => e.Speaker is Speaker.Claude or Speaker.Local);

    /// <summary>The conversation as text for the model: who said what, the latest part when it is long.</summary>
    public static string Transcript(IReadOnlyList<ChatEntry> entries)
    {
        var text = new StringBuilder();
        foreach (var entry in entries.Where(e => e.Speaker is Speaker.User or Speaker.Claude or Speaker.Local && e.Text.Trim().Length > 0))
        {
            text.AppendLine(entry.Speaker switch { Speaker.User => "### Sviluppatore", Speaker.Claude => "### Claude", _ => "### Modello locale" })
                .AppendLine(entry.Text.Trim()).AppendLine();
        }

        var all = text.ToString().Trim();
        return all.Length > MaxConversationChars ? "[…inizio tagliato…]\n" + all[^MaxConversationChars..] : all;
    }

    /// <summary>The request to the model: the conversation and what the vault already says (so nothing is repeated).</summary>
    public static string Prompt(string transcript, string known, IReadOnlyList<Person> people, DateOnly today) =>
        PromptLibrary.Render("Memory/extract",
            ("today", today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
            ("known", known.Trim().Length > 0 ? known.Trim() : "(niente: il vault è ancora vuoto)"),
            ("people", people.Count > 0 ? string.Join("\n", people.Select(p => "- " + p.Display)) : "(nessuna)"),
            ("conversation", transcript));

    /// <summary>What the vault already says that a conversation might repeat: decisions, terms, things learned (cut).</summary>
    public static string Known(IEnumerable<VaultNote> notes, int max = 8000)
    {
        var text = new StringBuilder();
        foreach (var note in notes.Where(n => n.Title is Decisions.Note or Glossary.Note or Note or ContextNote))
        {
            text.AppendLine($"### {note.Title}").AppendLine(Decisions.StripExamples(note.Content).Trim()).AppendLine();
        }

        var all = text.ToString().Trim();
        return all.Length > max ? all[..max] + "\n[…]" : all;
    }

    /// <summary>
    /// The model's answer as items, without the ones the vault already has (same decision or fact, a known term) and
    /// the ones about people without a card. Null when the answer is not the JSON asked for.
    /// </summary>
    public static IReadOnlyList<MemoryItem>? Parse(string answer, IReadOnlyList<Person> people, string known = "")
    {
        var start = answer.IndexOf('{');
        var end = answer.LastIndexOf('}');
        if (start < 0 || end <= start)
        {
            return null;
        }

        try
        {
            using var json = JsonDocument.Parse(answer[start..(end + 1)]);
            if (!json.RootElement.TryGetProperty("elementi", out var list) || list.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            var knownText = Normalize(known);
            var knownLines = known.Split('\n').Select(l => Context.KeywordRanker.Terms(l).ToHashSet()).Where(t => t.Count >= 3).ToList();
            var terms = Glossary.Parse(known).Select(t => t.Term).ToHashSet(StringComparer.CurrentCultureIgnoreCase);
            var items = new List<MemoryItem>();
            foreach (var item in list.EnumerateArray())
            {
                string Str(string name) => item.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()!.ReplaceLineEndings(" ").Trim() : "";
                MemoryItem? parsed = Str("tipo").ToLowerInvariant() switch
                {
                    "decisione" when Str("cosa").Length > 0 => new MemoryItem("decisione", Str("cosa"), Str("perche")),
                    "glossario" when Str("termine").Length > 0 && Str("significato").Length > 0 && !terms.Contains(Str("termine")) =>
                        new MemoryItem("glossario", Str("significato"), Str("termine")),
                    "appreso" when Str("testo").Length > 0 => new MemoryItem("appreso", Str("testo")),
                    "contesto" when Str("testo").Length > 0 => new MemoryItem("contesto", Str("testo")),
                    "idea" when Str("testo").Length > 0 => new MemoryItem("idea", Str("testo"), Str("perche")),
                    "aperto" when Str("testo").Length > 0 => new MemoryItem("aperto", Str("testo")),
                    "persona" when People.Find(people, Str("persona")) is { } person && Str("valore").Length > 0
                                   && Str("campo").ToLowerInvariant() is "note" or "come comunicare" or "si occupa di" =>
                        new MemoryItem("persona", Str("valore"), person.Name, Str("campo").ToLowerInvariant()),
                    _ => null,
                };
                if (parsed is not null && (knownText.Length == 0 || !knownText.Contains(Normalize(parsed.Text), StringComparison.Ordinal))
                    && !SaidAlready(parsed.Text, knownLines)
                    && !items.Any(i => i.Kind == parsed.Kind && Normalize(i.Text) == Normalize(parsed.Text)))
                {
                    items.Add(parsed);
                }
            }

            return items.Take(MaxItems).ToList();
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Most items proposed from one conversation.</summary>
    public const int MaxItems = 8;

    /// <summary>Share of a proposal's words that a line of the vault must have to be the same thing in other words.</summary>
    internal const double SameWords = 0.75;

    /// <summary>
    /// The vault already says it, in other words: most of the proposal's meaningful words (stems, ids) are on one of its
    /// lines. Short proposals (under three such words) are only compared whole, above.
    /// </summary>
    private static bool SaidAlready(string text, IReadOnlyList<HashSet<string>> knownLines)
    {
        var terms = Context.KeywordRanker.Terms(text).ToHashSet();
        return terms.Count >= 3 && knownLines.Any(line => terms.Count(line.Contains) >= SameWords * terms.Count);
    }

    /// <summary>"conversazione del 3 dic «Come avvio il TaskExecutor»": the source of what is saved from it.</summary>
    public static string Source(DateOnly day, string? title) =>
        $"conversazione del {day.ToString("d MMM", CultureInfo.GetCultureInfo("it-IT"))}" + (string.IsNullOrWhiteSpace(title) ? "" : $" «{title.Trim()}»");

    /// <summary>
    /// Writes one item where it belongs (Decisioni, Glossario, Appreso, the person's card in Persone), dated and with
    /// the conversation as source, through the log of the AI's changes. Returns the line for the chat.
    /// </summary>
    /// <param name="projectPath">The project folder: notes missing are created there.</param>
    /// <param name="notes">The vault's notes, to find the existing Decisioni, Glossario, Appreso, Persone.</param>
    /// <param name="sharedNotesPath">The shared notes folder: a person written in its Persone note is updated there.</param>
    /// <param name="shared">A decision or a term for the whole company: written in the shared folder's note.</param>
    public static (string Line, AiChange? Change) Save(MemoryItem item, string projectPath, IReadOnlyList<VaultNote> notes, DateOnly today, string source,
        string? conversationId, string? sharedNotesPath = null, bool shared = false)
    {
        var toShared = shared && !string.IsNullOrWhiteSpace(sharedNotesPath) && item.Kind is "decisione" or "glossario";
        var where = toShared ? $" ({SharedNotes.Label})" : "";
        string PathOf(string title) =>
            toShared && title is Decisions.Note or Glossary.Note ? SharedNotes.NewPath(sharedNotesPath!, title)
            : notes.Where(n => n.Title.Equals(title, StringComparison.OrdinalIgnoreCase)).OrderBy(n => n.RelativePath.Length).FirstOrDefault() is { } note
                ? Path.Combine(projectPath, note.RelativePath)
                : Path.Combine(projectPath, title + ".md");
        var reopen = conversationId is null ? "" : $" · `/riapri {conversationId}`";
        var summary = item.Describe().Replace("**", "");
        switch (item.Kind)
        {
            case "decisione":
            {
                var path = PathOf(Decisions.Note);
                var change = AiChanges.Write(path, source, summary, () =>
                {
                    if (!File.Exists(path))
                    {
                        VaultWriter.WriteAtomic(path, $"# Decisioni\n\nScelte fatte e perché.\n\n## {Decisions.Section}\n\n");
                    }

                    VaultWriter.InsertItemFirst(path, Decisions.Section,
                        Decisions.Format(today, item.Text, $"{item.Extra}{(item.Extra.Length > 0 ? " · " : "")}dalla {source}{reopen}", null));
                });
                return ($"⚖ In {Decisions.Note}{where}: {item.Text}", change);
            }

            case "glossario":
            {
                var path = PathOf(Glossary.Note);
                var (added, change) = AiChanges.Write(path, source, summary,
                    () => Glossary.AddMissing(path, [new GlossaryTerm(item.Extra, DatedFacts.Stamp(item.Text, "conversazione", today), [])]));
                return (added.Count > 0 ? $"📖 In {Glossary.Note}{where}: {item.Extra}" : $"📖 «{item.Extra}» era già nel {Glossary.Note}{where}.", change);
            }

            case "persona":
            {
                var path = PeopleBook.Load(notes, projectPath, sharedNotesPath).FileOf(item.Extra) ?? PathOf(People.Note);
                if (!File.Exists(path))
                {
                    return ($"👥 Nel vault non c'è la nota {People.Note}: la scheda di {item.Extra} non c'è.", null);
                }

                var (done, change) = AiChanges.Write(People.FileFor(path, item.Field), source, summary,
                    () => People.ApplyChange(path, item.Extra, item.Field, "aggiungi", DatedFacts.Stamp(item.Text, "conversazione", today)));
                return (done is null ? $"👥 Niente da aggiungere alla scheda di {item.Extra} (c'era già, o la scheda non c'è)." : $"👥 Scheda di {done.Value.Person.Name}: {item.Text}",
                    change);
            }

            case "contesto":
            case "aperto":
            {
                var path = PathOf(ContextNote);
                var section = item.Kind == "aperto" ? OpenSection : Section;
                var change = AiChanges.Write(path, source, summary, () =>
                {
                    if (!File.Exists(path))
                    {
                        VaultWriter.WriteAtomic(path, ContextTemplate);
                    }

                    VaultWriter.InsertItemFirst(path, section, $"- {DatedFacts.Stamp(item.Text + reopen, "conversazione", today)}");
                });
                return (item.Kind == "aperto" ? $"❓ In {ContextNote} › {OpenSection}: {item.Text}" : $"🧭 In {ContextNote}: {item.Text}", change);
            }

            case "idea":
            {
                // Among the appunti, like the ideas the buddy generates: /smista or /valuta decide later, nothing is a task yet.
                var path = PathOf(IdeasNote);
                var line = IdeaGenerator.ToAppunto(item.Text, today)
                           + $"\n  - Idea dalla {source}, non ancora decisa{(item.Extra.Length > 0 ? $": {item.Extra}" : "")}{reopen}";
                var change = AiChanges.Write(path, source, summary, () =>
                {
                    if (!File.Exists(path))
                    {
                        VaultWriter.WriteAtomic(path, $"# {IdeasNote}\n\n## {IdeasSection}\n\n");
                    }

                    VaultWriter.InsertItemFirst(path, IdeasSection, line);
                });
                return ($"🌱 Negli appunti (da valutare): {item.Text}", change);
            }

            default:
            {
                var path = PathOf(Note);
                var change = AiChanges.Write(path, source, summary, () => Add(path, $"- {DatedFacts.Stamp(item.Text + reopen, "conversazione", today)}"));
                return ($"💡 In {Note}: {item.Text}", change);
            }
        }
    }

    private const string IdeasNote = "To-do Appunti";
    private const string IdeasSection = "Appunti";

    /// <summary>Characters of the memory given to Claude at the start of a session.</summary>
    public const int MaxDigestChars = 4000;

    /// <summary>
    /// What the project remembers, for Claude at the start of a session: the goals, the latest decisions, the context, the open
    /// points and the things learned (newest first, a few each), so it does not ask again what was already settled.
    /// Null when nothing is written yet. With <paramref name="sharedFolder"/>, also the company's decisions and where its
    /// shared notes are (people, glossary), for Claude to read when needed.
    /// </summary>
    public static string? Digest(IEnumerable<VaultNote> notes, int maxChars = MaxDigestChars, string? sharedFolder = null, string? projectPath = null)
    {
        var all = notes.ToList();
        string? Content(string title) =>
            all.Where(n => n.Title.Equals(title, StringComparison.OrdinalIgnoreCase)).OrderBy(n => n.RelativePath.Length).FirstOrDefault()?.Content;

        var parts = new List<string>();
        void Add(string heading, IEnumerable<string> lines)
        {
            var list = lines.Select(l => l.Trim()).Where(l => l.Length > 2).ToList();
            if (list.Count > 0)
            {
                parts.Add($"{heading}:\n{string.Join('\n', list)}");
            }
        }

        if (Content(Goals.Note) is { } goals)
        {
            Add("Obiettivi del progetto (dal più importante)", Goals.Parse(goals).Take(8)
                .Select(g => g.Description.Length > 0 ? $"- {g.Name} — {g.Description}" : $"- {g.Name}"));
        }

        if (Content(Decisions.Note) is { } decisions)
        {
            Add("Decisioni prese", Decisions.Parse(decisions, "(?!)").Take(12).Select(d => d.Raw));
        }

        if (CompanyGoals.NotePath(sharedFolder, projectPath) is { } companyGoals && File.Exists(companyGoals))
        {
            Add("Obiettivi dell'azienda (note comuni)", CompanyGoals.Parse(File.ReadAllText(companyGoals)).Take(8)
                .Select(g => $"- {g.Name}" + (g.Description.Length > 0 ? $" — {g.Description}" : "") + (g.Who.Length > 0 ? $" (lo segue: {g.Who})" : "")));
        }

        if (SharedNotes.Read(sharedFolder, Decisions.Note, projectPath) is { } shared)
        {
            Add("Decisioni dell'azienda (note comuni a più progetti)", Decisions.Parse(shared.Content, "(?!)").Take(8).Select(d => d.Raw));
        }

        if (Content(NotDoing.Note) is { } nos)
        {
            Add("Cose che abbiamo deciso di NON fare (non riproporle senza un fatto nuovo)", NotDoing.Parse(nos).Take(10)
                .Select(n => $"- {n.What}" + (n.Why is null ? "" : $" — {n.Why}")));
        }

        if (Content(ContextNote) is { } context)
        {
            Add("Contesto del progetto", Items(context, Section).Take(12));
            Add("Punti ancora aperti", Items(context, OpenSection).Take(8));
        }

        if (Content(Note) is { } learned)
        {
            Add("Cose imparate", Items(learned, Section).Take(8));
        }

        if (parts.Count == 0)
        {
            return null;
        }

        var text = "Memoria del progetto (note del vault scritte dalle conversazioni passate; le decisioni valgono finché "
                   + "l'utente non dice il contrario, il contesto e le idee non sono task da implementare):\n\n" + string.Join("\n\n", parts);
        if (SharedNotes.Has(sharedFolder, projectPath))
        {
            // Last, so a long memory cuts the decisions, not where to find the rest.
            text = (text.Length > maxChars - 300 ? text[..(maxChars - 300)].TrimEnd() + "\n[…]" : text)
                   + $"\n\nNote comuni dell'azienda (persone, glossario, decisioni valide per più progetti): {sharedFolder}. Leggile quando servono.";
            return text;
        }

        return text.Length > maxChars ? text[..maxChars].TrimEnd() + "\n[…]" : text;
    }

    /// <summary>The open points of the Contesto note ("## Punti aperti"), newest first as written; empty without the note.</summary>
    public static IReadOnlyList<string> OpenPoints(IEnumerable<VaultNote> notes, int max = 8) =>
        notes.Where(n => n.Title.Equals(ContextNote, StringComparison.OrdinalIgnoreCase)).OrderBy(n => n.RelativePath.Length)
            .FirstOrDefault() is { } context
            ? Items(context.Content, OpenSection).Select(l => l[2..].Trim()).Where(l => l.Length > 0).Take(max).ToList()
            : [];

    /// <summary>The top-level list items under a "## heading" of a note.</summary>
    private static IEnumerable<string> Items(string content, string heading)
    {
        var inside = false;
        foreach (var line in Decisions.StripExamples(content).Replace("\r\n", "\n").Split('\n'))
        {
            if (line.StartsWith('#'))
            {
                inside = line.TrimStart('#', ' ').Trim().Equals(heading, StringComparison.OrdinalIgnoreCase);
            }
            else if (inside && line.StartsWith("- ", StringComparison.Ordinal))
            {
                yield return line;
            }
        }
    }

    /// <summary>Puts a line first in the Appreso note, creating it when missing.</summary>
    public static void Add(string path, string line)
    {
        if (!File.Exists(path))
        {
            VaultWriter.WriteAtomic(path, Template);
        }

        VaultWriter.InsertItemFirst(path, Section, line);
    }

    /// <summary>Lower case, letters and digits only: to tell whether a fact is already written.</summary>
    private static string Normalize(string text) =>
        new(DatedFacts.Strip(text).ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());
}
