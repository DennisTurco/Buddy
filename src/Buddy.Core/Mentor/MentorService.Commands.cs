using Buddy.Core.Chat;
using Buddy.Core.Vault;

namespace Buddy.Core.Mentor;

/// <summary>
/// The mentor's chat commands (/checkin, /checkout, /pillola, /ripasso, /focus…), registered in the conversation.
/// </summary>
public sealed partial class MentorService
{
    /// <summary>The mentor's "/" commands, in the conversation's registry (/salta is the conversation's own).</summary>
    private void RegisterCommands()
    {
        var commands = _conversation.Commands;
        void Add(string name, string description, Func<CommandCall, Task> run, string? arguments = null, bool hidden = false) =>
            commands.Add(new ChatCommand(name, description, arguments, CommandGroup.Mentor, Hidden: hidden), run);

        // A few commands became a word after another one (/pillola ripasso, /andamento profilo, /ricorda controlla,
        // /mentore backup): the old name still runs when typed, and is counted as itself for /funzioni.
        bool Is(CommandCall call, string word) => call.Rest.Trim().Equals(word, StringComparison.OrdinalIgnoreCase);
        Task RunOld(string name, CommandCall call)
        {
            _usage.Record(name, DateOnly.FromDateTime(Now));
            return commands.Find(name)!.Run(call with { Command = name, Rest = "" });
        }

        Add("/checkin", "piano della giornata", _ => RunAsync(MentorEvent.CheckIn));
        Add("/checkout", "com'è andata oggi", _ => RunAsync(MentorEvent.CheckOut));
        Add("/pillola", "una pillola di conoscenza; «ripasso»: una domanda su una pillola vista giorni fa",
            call => Is(call, "ripasso") ? RunOld("/ripasso", call) : RunAsync(MentorEvent.Pill), "[ripasso]");
        Add("/ripasso", "ripasso di una pillola vista giorni fa", async _ =>
        {
            if (await _busy.WaitAsync(0))
            {
                try
                {
                    await ReviewAsync(manual: true);
                }
                finally
                {
                    SaveState();
                    _busy.Release();
                }
            }
        }, hidden: true);
        Add("/chiacchiera", "due chiacchiere (anche su un argomento)", call => RunAsync(MentorEvent.Chat, call.Rest), "[argomento]");
        Add("/retro", "retrospettiva settimanale", _ => RunAsync(MentorEvent.Retro));
        Add("/focus", "blocco di concentrazione: niente messaggi del mentore fino alla fine", call =>
        {
            var minutes = int.TryParse(call.Rest, out var m) && m > 0 ? m : Settings.FocusMinutes;
            _focusUntil = Now.AddMinutes(minutes);
            Week.FocusBlocks++;
            Week.FocusMinutes += minutes;
            SaveState();
            _conversation.PostMentor($"Blocco di focus di {minutes} minuti iniziato (fino alle {_focusUntil:HH:mm}). Niente interruzioni da parte mia. 🎯 Qual è l'unica cosa da portare a termine?");
            return Task.CompletedTask;
        }, "[minuti]");
        Add("/andamento", "le ultime settimane in numeri, con le competenze; «profilo»: il resoconto del tuo profilo", call =>
        {
            if (Is(call, "profilo"))
            {
                return RunOld("/resoconto", call);
            }

            _conversation.PostMentor($"**Le ultime settimane**\n\n{MentorStats.ToMarkdown(_state, Now)}\n\n{DelegationLine()}"
                + $"Umore e abitudini sono in Andamento.md, aggiornato dalla retro del venerdì.\n\n**Competenze**\n\n{SkillsMarkdown()}\n\n{FeedbackLine()}");
            return Task.CompletedTask;
        }, "[profilo]");
        // Also in /andamento: kept for who types it, no longer suggested.
        commands.Add(new ChatCommand("/competenze", "cosa sai bene e cosa ripassare, dalle pillole", null, CommandGroup.Mentor, Hidden: true), _ =>
        {
            _conversation.PostMentor($"**Mappa delle competenze** (dalle pillole e dai ripassi)\n\n{SkillsMarkdown()}", offTopic: true);
            return Task.CompletedTask;
        });
        Add("/obiettivi", "gli obiettivi del trimestre", call =>
        {
            GoalsCommand(call.Rest);
            return Task.CompletedTask;
        }, "[nuovi]");
        Add("/episodio", "racconta un episodio con un collega: aggiorno le schede delle Persone", call =>
        {
            if (call.Rest.Trim().Length == 0)
            {
                _conversation.PostMentor("Raccontami cosa è successo: `/episodio con Chicca riunione tesa sul rilascio, ho alzato la voce…`. "
                                         + "Dalla pagina 📓 Episodi della bacheca puoi anche separare fatti, reazione ed esito.");
                return Task.CompletedTask;
            }

            var text = call.Rest.Trim();
            var people = People.Named(LoadPeople().All, text).Select(p => p.Name).ToList();
            return RecordEpisodeAsync(new Episode(DateOnly.FromDateTime(Now), Episodes.TitleFrom(text), people, text, "", "", "", []));
        }, "cosa è successo");
        Add("/resoconto", "il tuo profilo: punti di forza, da migliorare, interventi riusciti e no, voti", _ => ReportAsync(), hidden: true);
        Add("/prepara","prepara una conversazione con una persona: come impostarla e il primo messaggio", call => PrepareConversationAsync(call.Rest),
            "persona [argomento]");
        commands.Add(new ChatCommand("/episodio-analizza", "analizza un episodio salvato", "data · titolo", CommandGroup.Mentor, Hidden: true),
            call => AnalyzeEpisodeAsync(call.Rest));
        Add("/rifletti", "ripensiamo a un episodio (o a cosa si ripete): ti faccio domande con il modello locale", call => ReflectAsync(call.Rest),
            "[episodio]", hidden: true); // from 🧭 Riflettiamoci under an episode
        commands.Add(new ChatCommand("/rifletti-salva", "salva quanto capito come «Da ricordare» dell'episodio", "data · titolo | frase", CommandGroup.Mentor, Hidden: true),
            call =>
            {
                _conversation.PostMentor(SaveReflection(call.Rest), offTopic: _conversation.ShowingSide);
                return Task.CompletedTask;
            });
        commands.Add(new ChatCommand("/trascrizione-persone", "aggiorna le schede delle persone da una call", "Trascrizioni/…md", CommandGroup.Mentor, Hidden: true),
            call => AnalyzeCallPeopleAsync(call.Rest));
        commands.Add(new ChatCommand("/scheda", "cambia un campo della scheda di una persona", "Nome | campo | modo | valore", CommandGroup.Mentor, Hidden: true),
            call =>
            {
                _conversation.PostMentor(ChangeCardCommand(call.Rest));
                return Task.CompletedTask;
            });
        RegisterMemoryCommands();
        RegisterStrategyCommands();
        Add("/mentore", "i comandi del mentore; «pausa 5» lo zittisce per 5 giorni, «riprendi» lo riaccende; «funzioni»: cosa usi; «backup»: copia il diario", call =>
        {
            if (Is(call, "funzioni") || Is(call, "backup"))
            {
                return RunOld("/" + call.Rest.Trim().ToLowerInvariant(), call);
            }

            if (PauseCommand(call.Rest) is { } answer)
            {
                _conversation.PostMentor(answer);
                return Task.CompletedTask;
            }

            _conversation.PostMentor($"Mentore:\n{commands.Help(CommandGroup.Mentor)}\n{CommandsFooter}");
            return Task.CompletedTask;
        }, "[pausa giorni | riprendi | funzioni | backup]");

        // Skills of Claude: the mentor only counts what is delegated, the message still goes to Claude.
        foreach (var skill in new[] { "/lavora", "/guidami" })
        {
            commands.AddConditional(new ChatCommand(skill, "skill di Claude", Group: CommandGroup.Mentor, Hidden: true), call =>
            {
                OnTaskDelegated($"{call.Command} {call.Rest}");
                return Task.FromResult(false);
            });
        }
    }
}
