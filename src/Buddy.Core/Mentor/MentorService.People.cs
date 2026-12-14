using System.Text;
using Buddy.Core.Chat;
using Buddy.Core.Vault;
using Microsoft.Extensions.Logging;

namespace Buddy.Core.Mentor;

/// <summary>
/// People from calls and conversations: cards updated after a call, preparing a conversation, changing a card and
/// the user's communication profile.
/// </summary>
public sealed partial class MentorService
{
    // ---- Calls ----------------------------------------------------------------------------------------------------

    /// <summary>
    /// After a call's transcript is cleaned (Trascrizioni page): the people who took part get a card when missing and
    /// "Sentita" on the call's day; then Claude reads the summary and the transcript and, like for an episode, changes
    /// their cards at once for what matters (role, responsibilities, an important agreement) and proposes the rest.
    /// </summary>
    internal async Task AnalyzeCallPeopleAsync(string relativePath)
    {
        var file = Path.Combine(_settings.ProjectPath, relativePath.Trim());
        if (!File.Exists(file))
        {
            _conversation.PostMentor($"Non trovo la trascrizione «{Path.GetFileNameWithoutExtension(relativePath)}».");
            return;
        }

        var call = CallTranscripts.Read(new VaultNote(relativePath.Trim(), await File.ReadAllTextAsync(file)));
        var source = $"dalla call «{call.Title}»";
        // A company call (in the shared notes): the people met there are the company's, their cards go in the shared Persone.
        var shared = CallTranscripts.IsShared(relativePath.Trim()) && SharedNotes.Has(_settings);
        var me = Settings.UserName.Trim();
        bool IsMe(string name) => name.Equals("io", StringComparison.OrdinalIgnoreCase) || (me.Length > 0 && name.Equals(me, StringComparison.CurrentCultureIgnoreCase));

        // Who took part: a card when missing, and the day of the call as the last time they were heard.
        var added = new List<string>();
        var heard = new List<string>();
        foreach (var name in call.People.Where(n => !IsMe(n)))
        {
            if (AddMissingPerson(name, source, shared: shared) is { } person)
            {
                added.Add(person.Name);
            }

            try
            {
                var book = LoadPeople();
                var known = book.Find(name);
                if (call.Date != DateOnly.MinValue && known is not null && (known.LastContact is not { } last || last < call.Date)
                    && book.FileOf(known) is var peopleFile
                    && AiChanges.Write(peopleFile, $"call «{call.Title}»", $"{known.Name} sentita il {call.Date:yyyy-MM-dd}",
                        () => People.MarkContacted(peopleFile, known.Name, call.Date)).Result is not null)
                {
                    heard.Add(known.Name);
                }
            }
            catch (IOException ex)
            {
                _log.LogWarning(ex, "Sentita non segnata per {Name}", name);
            }
        }

        var all = LoadPeople().All;
        var involved = call.People.Where(n => !IsMe(n)).Select(n => People.Find(all, n)).OfType<Person>()
            .Concat(People.Named(all, call.Content))
            .Where(p => !IsMe(p.Name))
            .DistinctBy(p => p.Name).ToList();

        _conversation.SetThinking(true);
        var result = await _claude.RunAsync(CallPeople.Prompt(call, involved, me), _settings.ProjectPath, Settings.Model, feature: "trascrizioni");
        _conversation.SetThinking(false);
        var text = new StringBuilder($"🎙 **Persone dalla call** «{call.Title}»\n");
        if (heard.Count > 0)
        {
            text.AppendLine().AppendLine($"✅ Segnat{(heard.Count == 1 ? "a" : "e")} come sentit{(heard.Count == 1 ? "a" : "e")} il {call.Date:d MMM}: {string.Join(", ", heard)}");
        }

        if (!result.Success || EpisodeAnalysis.Parse(result.Text, all) is not { } findings)
        {
            _conversation.PostMentor(text.AppendLine().Append("Non sono riuscito a leggere la call per le schede")
                .Append(result.Success ? "." : $": {result.Text}").Append($" Riprova con `/trascrizione-persone {relativePath.Trim()}`.")
                .ToString() + AddedPeopleLine(added));
            return;
        }

        foreach (var person in findings.NewPeople.Where(p => !IsMe(p.Name)))
        {
            if (AddMissingPerson(person.Name, source, person.Role, person.Description, shared) is { } done)
            {
                added.Add(done.Name);
            }
        }

        var (applied, proposed, actions) = ApplyCardChanges(findings.Changes, "di questa call", $"call «{call.Title}»", "call", call.Date);
        if (applied.Count > 0)
        {
            text.AppendLine().AppendLine("**Schede aggiornate** (cosa importante):").AppendLine(string.Join("\n", applied.Select(a => "- " + a)));
        }

        if (proposed.Count > 0)
        {
            text.AppendLine().AppendLine("**Da valutare** (un clic per scriverle):").AppendLine(string.Join("\n", proposed.Select(p => "- " + p)));
        }

        if (applied.Count == 0 && proposed.Count == 0 && heard.Count == 0 && added.Count == 0)
        {
            return; // nothing for the people: no message
        }

        if (applied.Count == 0 && proposed.Count == 0)
        {
            text.AppendLine().AppendLine("Niente da cambiare nelle schede.");
        }

        _conversation.PostMentor(text.ToString().TrimEnd() + AddedPeopleLine(added), actions: actions);
    }

    /// <summary>
    /// Adds a person met in an episode or a task to Persone when missing (neither in the project's note nor in the
    /// shared one); null when already there or not possible.
    /// </summary>
    /// <param name="shared">Met in a company call: written in the shared Persone note.</param>
    private Person? AddMissingPerson(string name, string source, string role = "", string description = "", bool shared = false)
    {
        try
        {
            var book = LoadPeople();
            if (book.Find(name) is not null)
            {
                return null;
            }

            var peopleFile = shared ? book.SharedFile ?? SharedNotes.NewPath(_settings.SharedNotesPath, People.Note) : book.NewPersonFile;
            return AiChanges.Write(peopleFile, source, $"aggiunta a {People.Note}: {name.Trim()}",
                () => People.EnsureExists(peopleFile, name, source, DateOnly.FromDateTime(Now), role, description)).Result;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log.LogWarning(ex, "Persona {Name} non aggiunta a Persone", name);
            return null;
        }
    }

    private static string AddedPeopleLine(IReadOnlyCollection<string> added) =>
        added.Count == 0 ? ""
            : $"\n\n👥 **Aggiunt{(added.Count == 1 ? "a" : "e")} a Persone**: {string.Join(", ", added.Distinct())} "
              + "(scheda da completare: clic sulla persona nella pagina 👥 Persone).";

    /// <summary>
    /// "/prepara Chicca rilascio di venerdì": a plan for the conversation and a draft of the first message, from the
    /// person's card, the last episodes with them (what to remember first), the cards waiting on them and how the user
    /// communicates.
    /// </summary>
    internal async Task PrepareConversationAsync(string rest)
    {
        var people = LoadPeople().All;
        if (rest.Trim().Length == 0 || ConversationPrep.Split(people, rest) is not var (person, topic))
        {
            _conversation.PostMentor(people.Count == 0
                ? "Non c'è ancora nessuno nella pagina 👥 Persone: aggiungi la persona e poi `/prepara nome argomento`."
                : $"Con chi? `/prepara Chicca rilascio di venerdì`. Persone: {string.Join(", ", people.Select(p => p.Nicknames.Count > 0 ? p.Nicknames[0] : p.Name))}.");
            return;
        }

        var episodes = Episodes.Involving(Episodes.Read(EpisodesPath), person).Take(3).ToList();
        var cards = _vault.IsAvailable
            ? People.OnCards(ProjectBoard.Load(_vault, _settings.TaskIdPattern), people).Where(c => c.Person?.Name == person.Name).ToList()
            : [];
        var folder = Path.GetDirectoryName(Path.GetFullPath(EpisodesPath))!;
        Directory.CreateDirectory(folder);
        _conversation.SetThinking(true);
        var result = await _claude.RunAsync(
            ConversationPrep.Prompt(person, topic, episodes, cards, CommunicationProfile(), DateOnly.FromDateTime(Now)), folder, Settings.Model, feature: "/prepara");
        _conversation.SetThinking(false);
        if (!result.Success || result.Text.Length == 0)
        {
            var lesson = Episodes.LessonLine(episodes, person);
            _conversation.PostMentor($"Non riesco a preparare la conversazione con Claude: {result.Text}"
                                     + (lesson.Length > 0 ? $"\n\nIntanto: {lesson}" : ""));
            return;
        }

        _conversation.PostMentor($"🗣 **Conversazione con {person.Display}**{(topic.Length > 0 ? $" · {topic}" : "")}\n\n{result.Text}",
            actions: [new ChatAction($"✅ Sentita {(person.Nicknames.Count > 0 ? person.Nicknames[0] : person.Name)}", $"/sentita {person.Name}",
                "Segna che oggi l'hai sentita")]);
    }

    /// <summary>"/scheda Nome | campo | modo | valore": one change to a card (the buttons of an episode's analysis).</summary>
    private string ChangeCardCommand(string rest)
    {
        if (EpisodeAnalysis.ParseCommand(rest) is not var (person, field, mode, value))
        {
            return "Formato: `/scheda Nome | rapporto, come comunicare o note | imposta, aggiungi o togli | valore`.";
        }

        var book = LoadPeople();
        if (!book.Exists)
        {
            return "Nel vault non c'è la nota «Persone».";
        }

        try
        {
            var path = book.FileOf(person) ?? book.NewPersonFile;
            return AiChanges.Write(People.FileFor(path, field), "proposta accettata in chat", $"{person} · {field}: {DatedFacts.Strip(value)}",
                       () => People.ApplyChange(path, person, field, mode, value)).Result is { } done
                ? $"👥 Scheda di **{done.Person.Display}** aggiornata ({field})."
                : $"Niente da cambiare nella scheda di «{person}» ({field}): forse è già così, o il campo non si può modificare.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return $"Non riesco a scrivere nella nota Persone: {ex.Message}";
        }
    }

    /// <summary>"## Come comunico" of Profilo.md, written by the weekly retro from the episodes; null when there is none.</summary>
    private string? CommunicationProfile()
    {
        var profile = Path.Combine(Settings.JournalPath, "Profilo.md");
        if (!HasJournal || !File.Exists(profile))
        {
            return null;
        }

        var text = File.ReadAllText(profile).ReplaceLineEndings("\n");
        var start = text.IndexOf("## Come comunico", StringComparison.OrdinalIgnoreCase);
        if (start < 0)
        {
            return null;
        }

        var end = text.IndexOf("\n## ", start + 3, StringComparison.Ordinal);
        return text[start..(end < 0 ? text.Length : end)].Trim();
    }
}
