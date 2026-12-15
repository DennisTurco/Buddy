using System.Globalization;
using Buddy.Core.Chat;

namespace Buddy.Core.Mentor;

/// <summary>
/// The long view of the user's work: the dossier of results (/risultati), where they want to be in one or two years
/// (/direzione) and the 1:1s with their manager (/colloquio). Claude writes in the journal and only reads the project.
/// </summary>
public sealed partial class MentorService
{
    private const string NoJournal = "Mi serve la cartella del diario: impostala in Impostazioni → Mentore.";

    private void RegisterStrategyCommands()
    {
        var commands = _conversation.Commands;
        void Add(string name, string description, Func<CommandCall, Task> run, string? arguments = null) =>
            commands.Add(new ChatCommand(name, description, arguments, CommandGroup.Mentor), run);

        Add("/risultati", "aggiorna il dossier dei tuoi risultati; «anno»: il racconto dell'anno per la valutazione",
            call => ResultsAsync(call.Rest), "[anno]");
        Add("/direzione", "dove vuoi arrivare tra uno o due anni; «nuova» per cambiarla", call =>
        {
            DirectionCommand(call.Rest);
            return Task.CompletedTask;
        }, "[nuova]");
        Add("/colloquio", "prepara il colloquio 1:1 con il tuo responsabile; «esito» per com'è andato",
            call => OneToOneAsync(call.Rest), "[persona | esito]");
    }

    /// <summary>The folders Claude reads besides the journal: the project and, when there is one, the company's notes.</summary>
    private IEnumerable<string> ProjectFolders() =>
        new[] { _settings.ProjectPath, _settings.SharedNotesPath }.Where(f => !string.IsNullOrWhiteSpace(f));

    /// <summary>"/risultati [anno]": new results in Risultati.md with the quarter's summary, or the year's story.</summary>
    private async Task ResultsAsync(string argument)
    {
        if (!HasJournal)
        {
            _conversation.PostMentor(NoJournal);
            return;
        }

        int? year = argument.Trim().StartsWith("anno", StringComparison.OrdinalIgnoreCase) ? Now.Year : null;
        _conversation.PostMentor(year is null ? "Rileggo diari, retro e task chiusi per aggiornare il dossier dei risultati…"
            : $"Preparo il racconto del {year} per la valutazione, dal dossier e dal diario…");
        var reply = await GenerateAsync(MentorPrompts.Results(Settings, Today, year), ProjectFolders());
        _conversation.PostMentor(reply is null ? "Non sono riuscito ad aggiornare Risultati.md: riprova tra poco (o guarda /log)."
            : $"{reply}\n\n*Il dossier è in Risultati.md, nella cartella del diario. La retro del venerdì lo aggiorna da sola.*");
    }

    /// <summary>A "## Heading" section of Profilo.md without its heading, or null when there is none or it is empty.</summary>
    private string? ProfileSection(string heading)
    {
        var profile = Path.Combine(Settings.JournalPath, "Profilo.md");
        if (!HasJournal || !File.Exists(profile))
        {
            return null;
        }

        var text = File.ReadAllText(profile).ReplaceLineEndings("\n");
        var start = text.IndexOf($"## {heading}\n", StringComparison.OrdinalIgnoreCase);
        if (start < 0)
        {
            return null;
        }

        var body = text[(start + heading.Length + 4)..];
        var end = body.IndexOf("\n## ", StringComparison.Ordinal);
        var section = (end < 0 ? body : body[..end]).Trim();
        return section.Length == 0 ? null : section;
    }

    /// <summary>"/direzione": shows where the user wants to be in one or two years, or asks and has it written in Profilo.md.</summary>
    private void DirectionCommand(string argument)
    {
        if (!HasJournal)
        {
            _conversation.PostMentor(NoJournal);
            return;
        }

        if (ProfileSection("Direzione") is { } direction && !argument.Trim().Equals("nuova", StringComparison.OrdinalIgnoreCase))
        {
            _conversation.PostMentor($"**La tua direzione** (in Profilo.md)\n\n{direction}\n\n"
                + "Gli obiettivi del trimestre e la retro la tengono d'occhio. Per cambiarla: `/direzione nuova`.");
            return;
        }

        const string question = "Guardiamo più lontano del trimestre: **dove vuoi arrivare tra uno o due anni?** "
                                + "Un ruolo (es. «tech lead del team»), un tipo di lavoro («più architettura, meno manutenzione»), "
                                + "una competenza da padroneggiare. Anche cosa vuoi fare di meno conta.";
        _conversation.PostMentor(question, answer => answer.Length == 0
            ? Task.CompletedTask
            : SaveWithClaudeAsync(MentorPrompts.SaveDirection(Settings, Today, answer), "direzione", [new(question, answer)]));
    }

    /// <summary>
    /// "/colloquio [persona]": the 1:1 prepared in Colloqui/ from the results, the diary and the project, with the
    /// last meeting's commitments; "/colloquio esito": how it went, written back with the feedback.
    /// </summary>
    private async Task OneToOneAsync(string argument)
    {
        if (!HasJournal)
        {
            _conversation.PostMentor(NoJournal);
            return;
        }

        var words = argument.Trim();
        var outcome = words.StartsWith("esito", StringComparison.OrdinalIgnoreCase);
        var named = (outcome ? words[5..] : words).Trim();
        var manager = named.Length > 0 ? named : Settings.Manager.Trim();
        var day = Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        if (outcome)
        {
            var who = manager.Length > 0 ? manager : "il tuo responsabile";
            var question = $"Com'è andato il colloquio con {who}? Scrivimi il **feedback** che hai ricevuto e gli **impegni presi**, tuoi e suoi (con le date, se ci sono).";
            _conversation.PostMentor(question, answer => answer.Length == 0
                ? Task.CompletedTask
                : SaveWithClaudeAsync(MentorPrompts.OneToOneOutcome(Settings, Today, day, who, answer), "colloquio", [new(question, answer)]));
            return;
        }

        if (manager.Length == 0)
        {
            _conversation.PostMentor("Con chi è il colloquio? `/colloquio Nome`, oppure scrivi il tuo responsabile in Impostazioni → Mentore e basterà `/colloquio`.");
            return;
        }

        var person = LoadPeople().Find(manager);
        var name = person?.Name ?? manager;
        _conversation.PostMentor($"Preparo il colloquio con {name}: risultati, blocchi, domande e impegni dell'ultima volta…");
        var reply = await GenerateAsync(MentorPrompts.OneToOne(Settings, Today, day, name, person?.Raw), ProjectFolders());
        if (reply is null)
        {
            _conversation.PostMentor("Non sono riuscito a preparare il colloquio: riprova tra poco (o guarda /log).");
            return;
        }

        _conversation.PostMentor($"🗣 **Colloquio con {name}**\n\n{reply}\n\n*Tutto in Colloqui/{day}.md, nella cartella del diario.*",
            actions: [new ChatAction("📝 Com'è andato", $"/colloquio esito {name}", "Dopo il colloquio: feedback e impegni presi")]);
    }
}
