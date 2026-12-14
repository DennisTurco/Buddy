using System.Text;
using Buddy.Core.Chat;
using Buddy.Core.Vault;
using Microsoft.Extensions.Logging;

namespace Buddy.Core.Mentor;

/// <summary>
/// The mentor's memory: what a conversation (with Claude or the local model) leaves worth keeping (/ricorda, or by itself when one is
/// closed), the check of the vault's facts (/controlla-fatti) and the undo of what the AI wrote (/annulla-modifica).
/// Nothing is written without a click, and everything written goes through <see cref="AiChanges"/>.
/// </summary>
public sealed partial class MentorService
{
    /// <summary>The command of the "↶ Annulla" buttons: "/annulla-modifica &lt;id&gt;" (an entry of <see cref="AiChanges"/>).</summary>
    public const string UndoAiCommand = "/annulla-modifica";

    /// <summary>Buttons of fact problems shown at once; the next ones come after an answer.</summary>
    private const int FactButtons = 3;

    private sealed class PendingMemory(List<MemoryItem> items, string source, string? conversationId)
    {
        public List<MemoryItem> Items { get; } = items;
        public string Source { get; } = source;
        public string? ConversationId { get; } = conversationId;
        public HashSet<int> Saved { get; } = [];
    }

    private readonly Dictionary<string, PendingMemory> _pendingMemory = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<FactProblem?>> _pendingFacts = new(StringComparer.Ordinal);
    private int _pendingCounter;

    private void RegisterMemoryCommands()
    {
        var commands = _conversation.Commands;
        commands.Add(new ChatCommand("/ricorda", "cosa vale la pena ricordare di questa conversazione; «controlla»: cerca nel vault fatti vecchi o in contraddizione",
                "[controlla]", CommandGroup.Mentor),
            call =>
            {
                if (call.Rest.Trim().Equals("controlla", StringComparison.OrdinalIgnoreCase))
                {
                    _usage.Record("/controlla-fatti", DateOnly.FromDateTime(Now));
                    return CheckFactsAsync();
                }

                return RememberAsync(_conversation.ConversationId, _conversation.Entries.ToList(), manual: true);
            });
        commands.Add(new ChatCommand("/ricorda-salva", "salva quanto proposto da /ricorda", "codice n|tutte", CommandGroup.Mentor, Hidden: true), call =>
        {
            SaveMemory(call.Rest);
            return Task.CompletedTask;
        });
        commands.Add(new ChatCommand("/controlla-fatti", "cerca nel vault contraddizioni e fatti vecchi da riconfermare (Persone, Decisioni, Glossario, Appreso)",
            Group: CommandGroup.Mentor, Hidden: true), _ => CheckFactsAsync());
        commands.Add(new ChatCommand("/fatto", "conferma, correggi o togli un fatto segnalato da /controlla-fatti", "codice n conferma|correggi|togli",
            CommandGroup.Mentor, Hidden: true), call =>
        {
            ApplyFact(call.Rest);
            return Task.CompletedTask;
        });
        commands.Add(new ChatCommand(UndoAiCommand, "annulla una modifica scritta dall'AI", "id", CommandGroup.Mentor, Hidden: true), call =>
        {
            // Several ids (one move written in two notes): undone from the last, so each finds its note as it left it.
            foreach (var id in call.Rest.Split(' ', StringSplitOptions.RemoveEmptyEntries).Reverse())
            {
                var result = AiChanges.Undo(id);
                _conversation.PostMentor(result.Ok ? result.Message : $"{result.Message} (pagina 🤖 Modifiche dell'AI della bacheca)");
            }

            return Task.CompletedTask;
        });
        commands.Add(new ChatCommand(MovePrivatePeopleCommand, "sposta rapporto e come comunicare delle Persone nel tuo diario", Group: CommandGroup.Mentor,
            Hidden: true), _ =>
        {
            MovePrivatePeople();
            return Task.CompletedTask;
        });
    }

    // ---- Private fields of the people's cards -----------------------------------------------------------------------

    /// <summary>The command of the button that moves "Rapporto" and "Come comunicare" out of the Persone note.</summary>
    public const string MovePrivatePeopleCommand = "/persone-private";

    /// <summary>
    /// With a journal, the Persone note should not hold judgements about colleagues: while it still has "Rapporto" or
    /// "Come comunicare" lines, the mentor offers (once a week) to move them to the private note. Nothing moves without the click.
    /// </summary>
    internal void OfferPrivatePeople()
    {
        var today = DateOnly.FromDateTime(Now);
        if (People.PrivatePath is null || _state.PrivatePeopleOfferedOn is { } last && today.DayNumber - last.DayNumber < 7
            || !PeopleFilesWithPrivateFields().Any())
        {
            return;
        }

        _state.PrivatePeopleOfferedOn = today;
        SaveState();
        _conversation.Suggest(
            $"🔒 Nella nota {People.Note} del progetto ci sono ancora **rapporto** e **come comunicare** di alcune persone. "
            + $"Se il vault è condiviso li leggono anche loro: li sposto in «{People.PrivateNote}» nel tuo diario? Le schede restano uguali per te e per Claude.",
            [new ChatAction("🔒 Sposta nel diario", MovePrivatePeopleCommand, $"Copia i due campi in {People.PrivateNote} e li toglie da {People.Note} (annullabile)")]);
    }

    /// <summary>The Persone notes (the project's, the shared one) that still hold "Rapporto" or "Come comunicare" lines.</summary>
    private IEnumerable<string> PeopleFilesWithPrivateFields()
    {
        var book = LoadPeople();
        return new[] { book.ProjectFile, book.SharedFile }.OfType<string>()
            .Where(f => File.Exists(f) && People.HasSharedPrivateFields(File.ReadAllText(f)));
    }

    /// <summary>
    /// The move: first the private note gets the fields (a value already there wins), then they leave the Persone note.
    /// Both writes go through <see cref="AiChanges"/>, and one button undoes both.
    /// </summary>
    internal void MovePrivatePeople()
    {
        if (People.PrivatePath is not { } privatePath)
        {
            _conversation.PostMentor("Serve la cartella del diario (Impostazioni → Mentore): è lì che vanno rapporto e come comunicare.");
            return;
        }

        var paths = PeopleFilesWithPrivateFields().ToList();
        if (paths.Count == 0)
        {
            _conversation.PostMentor(LoadPeople().Exists ? $"🔒 In {People.Note} non c'è più niente da spostare." : $"Nel vault non c'è la nota «{People.Note}».");
            return;
        }

        try
        {
            // The project's note and the shared one (the company's): each one copied, then stripped.
            const string Source = "spostamento nel diario";
            var moved = new List<string>();
            var ids = new List<string>();
            foreach (var path in paths)
            {
                var (names, copied) = AiChanges.Write(privatePath, Source, $"rapporto e come comunicare da {People.Note}", () => People.CopyToPrivate(path));
                if (names.Count == 0)
                {
                    continue;
                }

                var (_, stripped) = AiChanges.Write(path, Source, "tolti rapporto e come comunicare (sono nel diario)", () => People.StripPrivateFields(path));
                moved.AddRange(names);
                ids.AddRange(new[] { copied?.Id, stripped?.Id }.OfType<string>());
            }

            if (moved.Count == 0)
            {
                _conversation.PostMentor($"🔒 In {People.Note} non c'è più niente da spostare.");
                return;
            }

            _conversation.PostMentor(
                $"🔒 Spostati rapporto e come comunicare di {string.Join(", ", moved)} in «{People.PrivateNote}» nel tuo diario: in {People.Note} non ci sono più.",
                actions: ids.Count > 0 ? [new ChatAction("↶ Annulla", $"{UndoAiCommand} {string.Join(' ', ids)}", "Rimette i campi in Persone com'erano")] : null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _conversation.PostMentor($"Non riesco a spostare i campi: {ex.Message}");
        }
    }

    // ---- Memory from the conversations ----------------------------------------------------------------------------

    private void OnConversationClosed(string id, IReadOnlyList<ChatEntry> entries)
    {
        if (!Settings.RememberConversations || !Memory.WorthReading(entries) || _state.ConversationsRemembered.Contains(id))
        {
            return;
        }

        _ = RememberAsync(id, entries, manual: false);
    }

    /// <summary>
    /// Reads a conversation with the cheap model for the few things worth keeping, and proposes them with one button
    /// each and "Salva tutte". Closed by itself (<paramref name="manual"/> false): silent when nothing comes out or
    /// Claude cannot be reached, and each conversation is read once.
    /// </summary>
    internal async Task RememberAsync(string conversationId, IReadOnlyList<ChatEntry> entries, bool manual)
    {
        if (!entries.Any(e => e.Speaker == Speaker.User) || !entries.Any(e => e.Speaker is Speaker.Claude or Speaker.Local))
        {
            if (manual)
            {
                _conversation.PostMentor("In questa conversazione non c'è ancora niente da ricordare: parlane con Claude o con il modello locale e poi `/ricorda`.");
            }

            return;
        }

        if (!_state.ConversationsRemembered.Contains(conversationId))
        {
            _state.ConversationsRemembered.Add(conversationId);
            if (_state.ConversationsRemembered.Count > 200)
            {
                _state.ConversationsRemembered.RemoveRange(0, _state.ConversationsRemembered.Count - 200);
            }

            SaveState();
        }

        var notes = _vault.IsAvailable ? _vault.Notes : [];
        var people = LoadPeople().All;
        var known = Memory.Known(notes.Concat(SharedNotes.Known(_settings))); // the company's decisions and terms are known too
        var today = DateOnly.FromDateTime(Now);
        if (manual)
        {
            _conversation.SetThinking(true);
        }

        var result = await _claude.RunAsync(Memory.Prompt(Memory.Transcript(entries), known, people, today), _settings.ProjectPath, Settings.Model, feature: "memoria");
        if (manual)
        {
            _conversation.SetThinking(false);
        }

        var items = result.Success ? Memory.Parse(result.Text, people, known) : null;
        if (items is null || items.Count == 0)
        {
            if (manual)
            {
                _conversation.PostMentor(items is not null ? "🧠 Niente di nuovo da ricordare in questa conversazione: il vault sa già tutto."
                    : $"Non sono riuscito a leggere la conversazione: {(result.Success ? "risposta non valida" : result.Text)}. Riprova con `/ricorda`.");
            }

            return;
        }

        var title = Archive()?.Find(conversationId)?.Title;
        var source = Memory.Source(today, title);
        var token = $"m{Interlocked.Increment(ref _pendingCounter)}";
        _pendingMemory[token] = new PendingMemory([.. items], source, conversationId);
        _conversation.PostMentor(MemoryText(token, manual ? "🧠 **Da ricordare** di questa conversazione" : $"🧠 **Da ricordare** dalla {source} (appena chiusa)"),
            actions: MemoryActions(token));
    }

    private ConversationArchive? Archive() => _conversation.Archive;

    private string MemoryText(string token, string heading)
    {
        var pending = _pendingMemory[token];
        var text = new StringBuilder(heading).AppendLine(" — niente è scritto finché non lo salvi:").AppendLine();
        for (var i = 0; i < pending.Items.Count; i++)
        {
            if (!pending.Saved.Contains(i))
            {
                text.AppendLine($"{i + 1}. {pending.Items[i].Describe()}");
            }
        }

        return text.ToString().TrimEnd();
    }

    private List<ChatAction> MemoryActions(string token)
    {
        var pending = _pendingMemory[token];
        var open = Enumerable.Range(0, pending.Items.Count).Where(i => !pending.Saved.Contains(i)).ToList();
        var shared = SharedNotes.Has(_settings);
        var actions = open.SelectMany(i => new[]
            {
                new ChatAction($"✅ {pending.Items[i].Label}", $"/ricorda-salva {token} {i + 1}", $"Salva nel progetto: {pending.Items[i].Describe().Replace("**", "")}"),
                // A decision or a term may be the company's: then it goes in the shared notes, for its other projects too.
                shared && pending.Items[i].Kind is "decisione" or "glossario"
                    ? new ChatAction($"✅ {pending.Items[i].Label} · {SharedNotes.Label}", $"/ricorda-salva {token} {i + 1} {SharedNotes.Label}",
                        $"Salva nelle note comuni (vale per tutti i progetti dell'azienda): {pending.Items[i].Describe().Replace("**", "")}")
                    : null,
            }.OfType<ChatAction>()).ToList();
        if (open.Count > 1)
        {
            actions.Add(new ChatAction("💾 Salva tutte", $"/ricorda-salva {token} tutte", "Le scrive tutte (Decisioni, Contesto, Appunti, Glossario, Appreso, Persone)"));
        }

        return actions;
    }

    /// <summary>"/ricorda-salva m3 2" or "… tutte": writes the items, with an undo button; the ones left are offered again.</summary>
    private void SaveMemory(string rest)
    {
        var parts = rest.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length < 2 || !_pendingMemory.TryGetValue(parts[0], out var pending))
        {
            _conversation.PostMentor("Questa proposta non c'è più (il Buddy è stato riavviato?): rifalla con `/ricorda`.");
            return;
        }

        // "2 comune": that item in the shared notes.
        var toShared = parts[1].EndsWith(" " + SharedNotes.Label, StringComparison.OrdinalIgnoreCase);
        if (toShared)
        {
            parts[1] = parts[1][..^(SharedNotes.Label.Length + 1)].Trim();
        }

        var chosen = parts[1].Equals("tutte", StringComparison.OrdinalIgnoreCase)
            ? Enumerable.Range(0, pending.Items.Count).Where(i => !pending.Saved.Contains(i)).ToList()
            : int.TryParse(parts[1], out var n) && n >= 1 && n <= pending.Items.Count && !pending.Saved.Contains(n - 1) ? [n - 1] : [];
        var lines = new List<string>();
        var undo = new List<ChatAction>();
        var notes = _vault.IsAvailable ? _vault.Notes : [];
        foreach (var i in chosen)
        {
            try
            {
                var (line, change) = Memory.Save(pending.Items[i], _settings.ProjectPath, notes, DateOnly.FromDateTime(Now), pending.Source, pending.ConversationId, _settings.SharedNotesPath, toShared);
                pending.Saved.Add(i);
                lines.Add(line);
                if (change is not null)
                {
                    undo.Add(new ChatAction($"↶ Annulla {pending.Items[i].Label}", $"{UndoAiCommand} {change.Id}", "Toglie quanto appena scritto"));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                lines.Add($"Non riesco a salvare «{pending.Items[i].Label}»: {ex.Message}");
            }
        }

        _vault.Refresh();
        var left = pending.Items.Count - pending.Saved.Count;
        var text = (lines.Count > 0 ? string.Join("\n", lines.Select(l => "- " + l)) : "Già salvata.")
                   + (left > 0 ? $"\n\n{MemoryText(parts[0], "Restano da decidere")}" : "");
        if (left == 0)
        {
            _pendingMemory.Remove(parts[0]);
        }

        _conversation.PostMentor(text, actions: [.. undo.Take(3), .. left > 0 ? MemoryActions(parts[0]) : []]);
    }

    // ---- Checking the facts -------------------------------------------------------------------------------------

    /// <summary>
    /// "/controlla-fatti": the cheap model reads Persone, Decisioni, Glossario and Appreso for contradictions and old
    /// facts; each comes with buttons (still true, correct, remove), a few at a time.
    /// </summary>
    internal async Task CheckFactsAsync()
    {
        var notes = _vault.IsAvailable ? FactCheck.Read(_vault.Notes) : [];
        if (notes.Count == 0)
        {
            _conversation.PostMentor("Nel vault non ci sono ancora Persone, Decisioni, Glossario o Appreso da controllare.");
            return;
        }

        var today = DateOnly.FromDateTime(Now);
        var days = Settings.StaleFactDays > 0 ? Settings.StaleFactDays : 180;
        _conversation.SetThinking(true);
        var result = await _claude.RunAsync(FactCheck.Prompt(notes, today, days), _settings.ProjectPath, Settings.Model, feature: "memoria");
        _conversation.SetThinking(false);
        if (!result.Success || FactCheck.Parse(result.Text, notes) is not { } problems)
        {
            _conversation.PostMentor($"Non sono riuscito a controllare i fatti: {(result.Success ? "risposta non valida" : result.Text)}.");
            return;
        }

        var stale = DatedFacts.Stale(notes, today, days).Count;
        if (problems.Count == 0)
        {
            _conversation.PostMentor("✅ Nessuna contraddizione né fatto sospetto in " + string.Join(", ", notes.Select(n => n.Title)) + "."
                                     + (stale > 0 ? $" Ci sono {stale} fatti scritti dall'AI più di {days} giorni fa (Salute del vault): riguardali quando puoi." : ""));
            return;
        }

        var token = $"f{Interlocked.Increment(ref _pendingCounter)}";
        _pendingFacts[token] = [.. problems];
        PostFacts(token, $"🔎 **Da riconfermare** ({problems.Count}): un clic per decidere, ogni modifica si può annullare.");
    }

    private void PostFacts(string token, string heading)
    {
        var problems = _pendingFacts[token];
        var open = problems.Select((p, i) => (Problem: p, Index: i)).Where(x => x.Problem is not null).ToList();
        if (open.Count == 0)
        {
            _pendingFacts.Remove(token);
            return;
        }

        var text = new StringBuilder(heading).AppendLine().AppendLine();
        var actions = new List<ChatAction>();
        foreach (var (problem, i) in open)
        {
            var p = problem!;
            text.AppendLine($"{i + 1}. **{p.Note}** · {(p.Kind == "contraddizione" ? "⚔ contraddizione" : "🕰 forse vecchia")}: `{p.Line.Trim()}`"
                            + (p.Why.Length > 0 ? $"\n   _{p.Why}_" : "") + (p.Proposal.Length > 0 ? $"\n   ✏ proposta: {p.Proposal}" : ""));
            if (actions.Count / 3 < FactButtons)
            {
                actions.Add(new ChatAction($"✅ {i + 1} è vera", $"/fatto {token} {i + 1} conferma", "Ancora vera: le rimetto la data di oggi"));
                actions.Add(p.Proposal.Length > 0
                    ? new ChatAction($"✏ Correggi {i + 1}", $"/fatto {token} {i + 1} correggi", $"La sostituisce con: {p.Proposal}")
                    : new ChatAction($"⏭ Salta {i + 1}", $"/fatto {token} {i + 1} salta", "La lascia com'è, senza data nuova"));
                actions.Add(new ChatAction($"🗑 Togli {i + 1}", $"/fatto {token} {i + 1} togli", "Non è più vera: la toglie dalla nota"));
            }
        }

        _conversation.PostMentor(text.ToString().TrimEnd(), actions: actions);
    }

    /// <summary>"/fatto f2 3 conferma|correggi|togli|salta": applies the answer to one problem, then shows the ones left.</summary>
    private void ApplyFact(string rest)
    {
        var parts = rest.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 3 || !_pendingFacts.TryGetValue(parts[0], out var problems)
            || !int.TryParse(parts[1], out var n) || n < 1 || n > problems.Count || problems[n - 1] is not { } problem)
        {
            _conversation.PostMentor("Questa proposta non c'è più: rifai il controllo con `/ricorda controlla`.");
            return;
        }

        problems[n - 1] = null;
        string line;
        List<ChatAction> undo = [];
        if (parts[2] == "salta")
        {
            line = $"⏭ Lasciata com'è: {DatedFacts.Strip(problem.Line).Trim()}";
        }
        else
        {
            try
            {
                var path = Path.Combine(_settings.ProjectPath, problem.NotePath);
                (line, var change) = FactCheck.Apply(path, problem, parts[2], DateOnly.FromDateTime(Now));
                if (change is not null)
                {
                    undo.Add(new ChatAction("↶ Annulla", $"{UndoAiCommand} {change.Id}", "Rimette la riga com'era"));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                line = $"Non riesco a cambiare la riga: {ex.Message}";
                _log.LogWarning(ex, "Fatto non aggiornato");
            }
        }

        _vault.Refresh();
        _conversation.PostMentor(line, actions: undo);
        PostFacts(parts[0], "Restano:");
    }
}
