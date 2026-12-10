using System.Text;
using System.Text.Json;
using Buddy.Core.Chat;
using Buddy.Core.Vault;
using Microsoft.Extensions.Logging;

namespace Buddy.Core.Mentor;

/// <summary>
/// Episodes with people: recording and analysing them, the reflections on them with the local model, and the
/// people named on the cards added to Persone.
/// </summary>
public sealed partial class MentorService
{
    // ---- Episodes -----------------------------------------------------------------------------------------------

    private VaultNote? PeopleNote() =>
        _vault.IsAvailable
            ? _vault.Notes.Where(n => n.Title.Equals(People.Note, StringComparison.OrdinalIgnoreCase)).OrderBy(n => n.RelativePath.Length).FirstOrDefault()
            : null;

    private string EpisodesPath => Episodes.PathFor(_settings);

    /// <summary>Saves a new episode (newest first in Episodi.md), then analyses it.</summary>
    internal async Task RecordEpisodeAsync(Episode episode)
    {
        Episode saved;
        try
        {
            saved = Episodes.Add(EpisodesPath, episode);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _conversation.PostMentor($"Non riesco a salvare l'episodio: {ex.Message}");
            return;
        }

        await AnalyzeEpisodeAsync(saved.Key);
    }

    /// <summary>
    /// Reads an episode with Claude: changes that matter (a macroscopic event) are made on the people's cards at once,
    /// each with a button to undo it; the others are proposed with a button to make them. The changes and what the
    /// episode says about the user are written in the episode (the retro reads them for Profilo.md).
    /// </summary>
    internal async Task AnalyzeEpisodeAsync(string key)
    {
        var episode = Episodes.Read(EpisodesPath).FirstOrDefault(e => e.Key.Equals(key.Trim(), StringComparison.CurrentCultureIgnoreCase));
        if (episode is null)
        {
            _conversation.PostMentor($"Non trovo l'episodio «{key.Trim()}» in {Episodes.FileName}.");
            return;
        }

        // The people written in the episode who have no card get one now, so the analysis can already work on them.
        var peopleFile = PeopleFile;
        var added = new List<string>();
        foreach (var name in episode.People)
        {
            if (AddMissingPerson(peopleFile, name, $"dall'episodio «{episode.Title}»") is { } person)
            {
                added.Add(person.Name);
            }
        }

        var all = File.Exists(peopleFile) ? People.Parse(File.ReadAllText(peopleFile)) : [];
        var involved = episode.People.Select(n => People.Find(all, n)).OfType<Person>()
            .Concat(People.Named(all, $"{episode.Facts}\n{episode.Outcome}"))
            .DistinctBy(p => p.Name).ToList();

        var folder = Path.GetDirectoryName(Path.GetFullPath(EpisodesPath))!;
        _conversation.SetThinking(true);
        var result = await _claude.RunAsync(EpisodeAnalysis.Prompt(episode, involved, CommunicationProfile(), Episodes.Images(episode, folder)),
            folder, Settings.Model, feature: "episodi");
        _conversation.SetThinking(false);
        if (!result.Success || EpisodeAnalysis.Parse(result.Text, all) is not { } findings)
        {
            _conversation.PostMentor($"📓 Episodio salvato in {Episodes.FileName}, ma non sono riuscito ad analizzarlo"
                                     + (result.Success ? "." : $": {result.Text}") + $" Riprova con `/episodio-analizza {episode.Key}`."
                                     + AddedPeopleLine(added));
            return;
        }

        // Colleagues the analysis found in the text or the screenshots, without a card: added with what the episode says.
        foreach (var person in findings.NewPeople)
        {
            if (AddMissingPerson(peopleFile, person.Name, $"dall'episodio «{episode.Title}»", person.Role, person.Description) is { } done)
            {
                added.Add(done.Name);
            }
        }

        var (applied, proposed, actions) = ApplyCardChanges(findings.Changes, peopleFile, "di questo episodio",
            $"episodio «{episode.Title}»", "episodio", episode.Date);

        try
        {
            AiChanges.Write(EpisodesPath, $"episodio «{episode.Title}»", "analisi dell'episodio: su di te, da ricordare, modifiche alle schede",
                () => Episodes.Update(EpisodesPath, episode.Key, e => e with
                {
                    AboutMe = findings.AboutMe.Length > 0 ? findings.AboutMe : e.AboutMe,
                    Lesson = findings.Lesson.Length > 0 ? findings.Lesson : e.Lesson,
                    Changes = [.. e.Changes, .. applied.Select(a => $"{Today} (automatica) {a}")],
                }));
        }
        catch (IOException ex)
        {
            _log.LogWarning(ex, "Episodio non aggiornato dopo l'analisi");
        }

        var text = new StringBuilder($"📓 **Episodio salvato**: {episode.Title}\n");
        if (applied.Count > 0)
        {
            text.AppendLine().AppendLine("**Schede aggiornate** (evento importante):").AppendLine(string.Join("\n", applied.Select(a => "- " + a)));
        }

        if (proposed.Count > 0)
        {
            text.AppendLine().AppendLine("**Da valutare** (un clic per scriverle):").AppendLine(string.Join("\n", proposed.Select(p => "- " + p)));
        }

        if (applied.Count == 0 && proposed.Count == 0)
        {
            text.AppendLine().AppendLine(involved.Count == 0 && added.Count == 0
                ? "Nessuna persona citata: se c'era qualcuno, scrivilo in «Persone coinvolte»."
                : "Niente da cambiare nelle schede.");
        }

        if (findings.AboutMe.Length > 0)
        {
            text.AppendLine().AppendLine($"🪞 **Su di te:** {findings.AboutMe}");
        }

        if (findings.Lesson.Length > 0)
        {
            text.AppendLine().AppendLine($"💡 **Da ricordare la prossima volta:** {findings.Lesson} (te lo ripropongo quando ti ricapita con loro)");
        }

        if (_conversation.LocalAi is not null)
        {
            actions.Add(new ChatAction("🧭 Riflettiamoci", $"/rifletti {episode.Key}", "Il modello locale ti fa qualche domanda per capire cosa c'era sotto"));
        }

        _conversation.PostMentor(text.ToString().TrimEnd() + AddedPeopleLine(added), actions: actions);
    }

    // ---- Reflections on episodes (local model) --------------------------------------------------------------------

    /// <summary>
    /// "/rifletti [episodio]": the local model goes back over an episode with the user, one question at a time, to find
    /// what is underneath it; with no episode named, over the recent ones, looking for what keeps coming back. It runs
    /// in the chat it was asked from (the side chat for the mentor's own offers) and never leaves the computer.
    /// </summary>
    internal async Task ReflectAsync(string name)
    {
        var offTopic = _conversation.ShowingSide;
        if (_conversation.LocalAi is not { } local)
        {
            _conversation.PostMentor("Per riflettere sugli episodi serve il modello locale (Ollama): attivalo in Impostazioni → AI locale.", offTopic: offTopic);
            return;
        }

        var episodes = Episodes.Read(EpisodesPath);
        if (episodes.Count == 0)
        {
            _conversation.PostMentor("Non ci sono ancora episodi: raccontane uno con `/episodio …` e poi ci ripensiamo insieme.", offTopic: offTopic);
            return;
        }

        string opening;
        Episode? single = null;
        if (name.Trim().Length > 0)
        {
            single = EpisodeReflection.Find(episodes, name);
            if (single is null)
            {
                _conversation.PostMentor($"Non trovo l'episodio «{name.Trim()}». Scrivi la data o qualche parola del titolo (pagina 📓 Episodi).", offTopic: offTopic);
                return;
            }

            opening = EpisodeReflection.Opening(single);
        }
        else
        {
            var recent = EpisodeReflection.Recent(episodes, DateOnly.FromDateTime(Now));
            if (recent.Count < 2)
            {
                single = episodes[0];
                opening = EpisodeReflection.Opening(single);
            }
            else
            {
                opening = EpisodeReflection.PatternOpening(recent);
            }
        }

        var thread = new List<Llm.LlmMessage>
        {
            Llm.LlmMessage.System($"{EpisodeReflection.SystemPrompt}\n{EpisodeReflection.WhoIsWho(Settings.UserName)}\nTono: {Personalities.Describe(Settings)}"),
            Llm.LlmMessage.User(opening),
        };
        await ReflectTurnAsync(new Reflection(local, thread, single?.Key ?? episodes[0].Key, single, offTopic), turns: 0);
    }

    /// <summary>
    /// A reflection under way. <see cref="Original"/>: the episode it is about as it was before (null when it looks at
    /// several), whose fields are filled in from the answers; <see cref="Version"/> keeps an older filling from
    /// overwriting a newer one when the user answers fast.
    /// </summary>
    private sealed class Reflection(Llm.LocalAi local, List<Llm.LlmMessage> thread, string episodeKey, Episode? original, bool offTopic)
    {
        public Llm.LocalAi Local { get; } = local;
        public List<Llm.LlmMessage> Thread { get; } = thread;
        public string EpisodeKey { get; } = episodeKey;
        public Episode? Original { get; } = original;
        public bool OffTopic { get; } = offTopic;
        public int Version;
    }

    /// <summary>One message of the model; when it asks something, the user's answer goes on with the same reflection.</summary>
    private async Task ReflectTurnAsync(Reflection reflection, int turns)
    {
        var (local, thread, episodeKey, offTopic) = (reflection.Local, reflection.Thread, reflection.EpisodeKey, reflection.OffTopic);
        _conversation.SetThinking(true);
        var reply = await local.ChatAsync(thread);
        _conversation.SetThinking(false);
        if (reply is null)
        {
            _conversation.PostMentor("Il modello locale non risponde (Ollama è avviato?). Riprova più tardi con `/rifletti`.", offTopic: offTopic);
            return;
        }

        thread.Add(Llm.LlmMessage.Assistant(reply));
        var (text, summary) = EpisodeReflection.Split(reply);
        if (summary is not null)
        {
            if (reflection.Original is null)
            {
                // Several episodes: which one the summary belongs to is the user's call.
                _conversation.PostMentor($"{text}\n\n💡 **Da ricordare:** {summary}",
                    actions:
                    [
                        new ChatAction("💾 Salva nell'episodio", $"/rifletti-salva {episodeKey} | {summary.ReplaceLineEndings(" ").Replace("|", "/")}",
                            $"Lo scrive come «Da ricordare» in «{episodeKey}»: te lo ripropongo quando ricapita con quelle persone"),
                    ],
                    offTopic: offTopic);
                return;
            }

            // One episode: what came out goes in it by itself (reaction, outcome, what to remember).
            _conversation.SetThinking(true);
            var updated = await FillEpisodeAsync(reflection, summary);
            _conversation.SetThinking(false);
            _conversation.PostMentor($"{text}\n\n💡 **Da ricordare:** {summary}\n\n"
                                     + (updated is not null
                                         ? $"💾 Aggiornato l'episodio «{updated.Title}»: come hai reagito, com'è finita e cosa ricordare. Te lo ripropongo quando ricapita con {(updated.People.Count > 0 ? string.Join(", ", updated.People) : "loro")}."
                                         : $"Non sono riuscito ad aggiornare l'episodio in {Episodes.FileName}."),
                offTopic: offTopic);
            return;
        }

        if (reflection.Original is not null && EpisodeReflection.Exchanges(thread).Count > 0)
        {
            _ = FillEpisodeAsync(reflection, null); // while the user reads and answers the next question
        }

        _conversation.PostMentor(text, answer =>
        {
            if (answer.Length == 0)
            {
                return Task.CompletedTask; // skipped: the reflection rests
            }

            // "basta" closes at once; after MaxTurns answers the model is asked to wrap up after this one.
            var wantsToStop = EpisodeReflection.WantsToStop(answer);
            thread.Add(Llm.LlmMessage.User(wantsToStop ? EpisodeReflection.WrapUp : answer));
            if (!wantsToStop && turns + 1 >= EpisodeReflection.MaxTurns)
            {
                thread.Add(Llm.LlmMessage.User(EpisodeReflection.WrapUp));
            }

            return ReflectTurnAsync(reflection, turns + 1);
        }, offTopic: offTopic);
    }

    /// <summary>
    /// Writes what the answers so far say in the episode's "Come ho reagito" and "Com'è finita" (under what the user had
    /// written), and the summary as "Da ricordare" when there is one. The local model reads the answers; nothing leaves
    /// the PC. Returns the episode as saved, or null when it could not be written.
    /// </summary>
    private async Task<Episode?> FillEpisodeAsync(Reflection reflection, string? summary)
    {
        var version = Interlocked.Increment(ref reflection.Version);
        var original = reflection.Original!;
        (string Reaction, string Outcome)? fields = null;
        using (var json = await reflection.Local.JsonAsync(EpisodeReflection.FieldsPrompt, EpisodeReflection.FieldsInput(original, reflection.Thread)))
        {
            if (json is not null)
            {
                string Str(string name) => json.RootElement.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()!.Trim() : "";
                fields = (Str("come_ho_reagito"), Str("com_e_finita"));
            }
        }

        if (version != reflection.Version || (fields is null && summary is null))
        {
            return null; // a newer answer is being read, or the model gave nothing usable
        }

        try
        {
            return AiChanges.Write(EpisodesPath, $"riflessione sull'episodio «{original.Title}»", "come hai reagito, com'è finita, da ricordare",
                () => Episodes.Update(EpisodesPath, reflection.EpisodeKey, e =>
                {
                    // An unusable answer leaves the fields as the last filling wrote them.
                    var filled = fields is { } f ? EpisodeReflection.WithFields(e, original, f.Reaction, f.Outcome) : e;
                    return summary is null ? filled : filled with { Lesson = summary };
                })).Result;
        }
        catch (IOException ex)
        {
            _log.LogWarning(ex, "Episodio non aggiornato dalla riflessione");
            return null;
        }
    }

    /// <summary>"/rifletti-salva data · titolo | frase": the reflection's summary becomes the episode's "Da ricordare".</summary>
    private string SaveReflection(string rest)
    {
        var parts = rest.Split('|', 2, StringSplitOptions.TrimEntries);
        if (parts.Length < 2 || parts[1].Length == 0)
        {
            return "Non ho capito cosa salvare.";
        }

        try
        {
            return AiChanges.Write(EpisodesPath, $"riflessione sull'episodio «{parts[0]}»", $"da ricordare: {parts[1]}",
                       () => Episodes.Update(EpisodesPath, parts[0], e => e with { Lesson = parts[1] })).Result is { } saved
                ? $"💾 Salvato in «{saved.Title}»: te lo ripropongo quando ti ricapita con {(saved.People.Count > 0 ? string.Join(", ", saved.People) : "loro")}."
                : $"Non trovo più l'episodio «{parts[0]}» in {Episodes.FileName}.";
        }
        catch (IOException ex)
        {
            return $"Non riesco a scrivere in {Episodes.FileName}: {ex.Message}";
        }
    }

    /// <summary>
    /// Once a day at most, an episode of one to three days ago that ended badly (or with someone already met in another
    /// episode) gets an offer to think it over, in the side chat. Each episode is offered once.
    /// </summary>
    internal void OfferReflection()
    {
        var today = DateOnly.FromDateTime(Now);
        if (_conversation.LocalAi is null || _state.ReflectionOfferedOn == today)
        {
            return;
        }

        var episode = EpisodeReflection.ToOffer(Episodes.Read(EpisodesPath), today, _state.ReflectionsOffered);
        if (episode is null)
        {
            return;
        }

        _state.ReflectionOfferedOn = today;
        _state.ReflectionsOffered.Add(episode.Key);
        if (_state.ReflectionsOffered.Count > 50)
        {
            _state.ReflectionsOffered.RemoveRange(0, _state.ReflectionsOffered.Count - 50);
        }

        SaveState();
        var when = (today.DayNumber - episode.Date.DayNumber) == 1 ? "ieri" : $"il {episode.Date.ToString("d MMMM", System.Globalization.CultureInfo.GetCultureInfo("it-IT"))}";
        _conversation.PostMentor(
            $"📓 Ripensavo all'episodio di {when}, «{episode.Title}». Ti va di ripensarci insieme? Qualche domanda per capire cosa c'era sotto: resta tutto sul tuo PC.",
            actions: [new ChatAction("🧭 Riflettiamo", $"/rifletti {episode.Key}", "Il modello locale ti fa qualche domanda sull'episodio, una alla volta")],
            offTopic: true);
    }

    /// <summary>
    /// The people named on the board's cards ([chi:: Chicca]) who have no card in Persone yet: added, with the task they
    /// come from, and told once in the chat.
    /// </summary>
    internal void AddPeopleFromCards()
    {
        if (!_vault.IsAvailable)
        {
            return;
        }

        var peopleFile = PeopleFile;
        var known = File.Exists(peopleFile) ? People.Parse(File.ReadAllText(peopleFile)) : [];
        var added = new List<string>();
        foreach (var item in ProjectBoard.Load(_vault, _settings.TaskIdPattern).Columns
                     .Where(c => c.Key is not ("fatti" or "rifiutati"))
                     .SelectMany(c => c.Items))
        {
            if (item.Field(People.CardField) is { } name && People.Find(known, name) is null
                && AddMissingPerson(peopleFile, name, item.Id is { } id ? $"dal task {id}" : $"dalla voce «{item.Title}»") is { } person)
            {
                added.Add(person.Name);
                known = [.. known, person];
            }
        }

        if (added.Count > 0)
        {
            _conversation.Suggest(AddedPeopleLine(added).Trim());
        }
    }

    /// <summary>
    /// The changes an analysis found for the people's cards (an episode, a call): the important ones are made at once,
    /// each with a button to undo it; the others become proposals with a button to make them.
    /// </summary>
    /// <param name="logSource">Where the changes come from, for the log of the AI's changes ("call «Rilascio»").</param>
    /// <param name="stampSource">The word dating what is written in the lists ("call" → "_(call 2026-11-20)_").</param>
    private (List<string> Applied, List<string> Proposed, List<ChatAction> Actions) ApplyCardChanges(
        IEnumerable<CardChange> changes, string peopleFile, string source, string logSource, string stampSource, DateOnly day)
    {
        var peoplePath = File.Exists(peopleFile) ? peopleFile : null;
        var applied = new List<string>();
        var actions = new List<ChatAction>();
        var proposed = new List<string>();
        foreach (var change in changes)
        {
            // What goes in a list (notes, how to communicate, what they do) says where it comes from and when.
            var value = change.Field is "note" or "come comunicare" or "si occupa di" && change.Mode != "togli"
                ? DatedFacts.Stamp(change.Value, stampSource, day == DateOnly.MinValue ? DateOnly.FromDateTime(Now) : day)
                : change.Value;
            if (change.Important && peoplePath is not null
                && AiChanges.Write(People.FileFor(peoplePath, change.Field), logSource, $"{change.Person} · {change.Field}: {change.Value}",
                    () => People.ApplyChange(peoplePath, change.Person, change.Field, change.Mode, value)) is ({ } done, var logged))
            {
                applied.Add(EpisodeAnalysis.Describe(change, done.Before));
                actions.Add(logged is not null
                    ? new ChatAction($"↶ Annulla: {change.Person} · {change.Field}", $"{UndoAiCommand} {logged.Id}",
                        $"Rimette la scheda com'era prima {source} (anche dalla pagina 🤖 Modifiche dell'AI)")
                    : new ChatAction($"↩ Annulla: {change.Person} · {change.Field}", EpisodeAnalysis.UndoCommand(change, done.Before),
                        $"Rimette la scheda com'era prima {source}"));
            }
            else if (!change.Important)
            {
                proposed.Add(EpisodeAnalysis.Describe(change));
                actions.Add(new ChatAction($"✅ {change.Person} · {change.Field}", EpisodeAnalysis.Command(change.Person, change.Field, change.Mode, value),
                    "Scrive questa modifica nella scheda della persona"));
            }
        }

        return (applied, proposed, actions);
    }
}
