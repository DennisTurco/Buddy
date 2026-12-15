namespace Buddy.Core.Chat;

/// <summary>
/// The instant commands ("/aiuto", "/commit", "/pr", "/modello", "/log"…): registration, dispatch and their handlers.
/// </summary>
public sealed partial class Conversation
{
    /// <summary>Runs a registered command; false when it let the message go on to the models.</summary>
    private Task<bool> RunAsync(RegisteredCommand registered, CommandCall call)
    {
        FeatureUsed?.Invoke(registered.Command.Name);
        return registered.Command.Group == CommandGroup.Mentor ? RunMentorCommandAsync(registered, call) : registered.Run(call);
    }

    /// <summary>
    /// Runs one of the mentor's commands. The user's line goes before the answer, in the chat the answer went to; an
    /// off-topic answer asked from the work chat (/pillola…) brings the side chat on screen.
    /// </summary>
    private async Task<bool> RunMentorCommandAsync(RegisteredCommand registered, CommandCall call)
    {
        var input = call.Input;
        var (work, side) = (Entries.Count, SideEntries.Count);
        if (!await registered.Run(call))
        {
            return false;
        }

        OnUi(() =>
        {
            var toSide = SideEntries.Count > side ? true : Entries.Count > work ? false : _showingSide;
            var entries = toSide ? SideEntries : Entries;
            entries.Insert(Math.Min(toSide ? side : work, entries.Count), new ChatEntry(Speaker.User, input));
            if (toSide && !_showingSide)
            {
                ShowingSide = true;
            }
        });
        return true;
    }

    /// <summary>The conversation's own "/" commands; the order here is the order of the suggestions and of /aiuto.</summary>
    private void RegisterCommands()
    {
        Commands.Add(new("/c", "passa a Claude (e invia il testo)", "[testo]"), async call =>
        {
            Mode = ChatMode.Claude;
            AddSystem(Phrases.SwitchedToClaude);
            LearnRoute(call.Rest, Llm.RouteKind.Claude);
            if (call.Rest.Length > 0 || call.Attachment is not null)
            {
                await AskClaudeAsync(call.Rest, call.Attachment);
            }
            else if (_claude is not { IsRunning: true })
            {
                // Warn about a missing login right away, not after the user has typed the request.
                await EnsureLoggedInAsync();
            }
        });

        Commands.Add(new("/l", "torna al modello locale (e invia il testo)", "[testo]"), async call =>
        {
            Mode = ChatMode.Local;
            AddSystem(Phrases.SwitchedToLocal);
            LearnRoute(call.Rest, Llm.RouteKind.Local);
            if (call.Rest.Length > 0 || call.Attachment is not null)
            {
                await AskLocalAsync(call.Rest, call.Attachment);
            }
        });

        // /stato, /oggi and /modifiche live on inside /riprendi (its ID, its buttons): still run when typed or routed.
        Commands.Add(new("/stato", "scheda del task (senza ID: quello del ramo git)", "[ID]", Hidden: true), call =>
        {
            var id = call.Rest.Length > 0 ? call.Rest.ToUpperInvariant() : _currentTask?.Id;
            Instant(call.Input, id is null ? "Nessun task nel nome del ramo: scrivi `/stato ID`." : _commands.Status(id));
            return Task.CompletedTask;
        });

        Commands.Add(new("/oggi", "le note di oggi (Stato attuale…)", Hidden: true), call => Done(() => Instant(call.Input, _commands.Today())));
        Commands.Add(new("/cerca", "cerca nel vault (anche per significato)", "parole"), call => SearchAsync(call));
        Commands.Add(new("/modifiche", "file modificati, raggruppati per area", Hidden: true),
            async call => Instant(call.Input, await _commands.ChangesAsync()));
        Commands.Add(new("/commit", "bozza del messaggio di commit (locale se piccolo; claude: con Claude)", "[claude]"), call => DraftAsync(call, commit: true));
        Commands.Add(new("/pr", "bozza di titolo e descrizione della PR (locale se piccola; claude: con Claude)", "[claude]"), call => DraftAsync(call, commit: false));
        Commands.Add(new("/suggerisci", "dove spostare gli appunti aperti (proposta del modello locale; 👁 Anteprima sulla colonna Appunti)", Hidden: true), call => SuggestSortingAsync(call));
        Commands.Add(new("/stop", "interrompe la risposta in corso (anche ■ Ferma)"), _ => StopAsync());
        Commands.Add(new("/nuova", "nuova conversazione; quella attuale resta salvata"), async _ =>
        {
            await StartNewConversationAsync();
            AddSystem(Phrases.NewConversation);
        });
        Commands.Add(new("/uso", "uso di Claude oggi e limiti del piano"), call => Done(() => Instant(call.Input, _usage.Describe())));
        Commands.Add(new("/modello", "mostra o cambia il modello (anche dal nome in alto)", "[fable|opus|sonnet|haiku|locale <nome>]"),
            call => ModelCommandAsync(call.Input, call.Rest));
        Commands.Add(new("/riprendi", "dove ero rimasto: task, ultima conversazione, modifiche, test; con un ID la scheda di quel task", "[ID]"),
            call => call.Rest.Trim().Length > 0
                ? Done(() => Instant(call.Input, _commands.Status(call.Rest.Trim().ToUpperInvariant())))
                : ResumeAsync(call.Input));
        Commands.Add(new("/voto", "👍 / 👎 sulle fonti di una risposta (dai pulsanti)", "su|giu N", Hidden: true), VoteAsync);
        Commands.Add(new("/riapri", "riapre una conversazione salvata", "ID", Hidden: true), async call =>
        {
            if (Archive?.List(ConversationArchive.MaxConversations).FirstOrDefault(c => c.Id == call.Rest) is { } toOpen)
            {
                await OpenSavedAsync(toOpen);
            }
            else
            {
                Instant(call.Input, "Non trovo quella conversazione (🕘 per l'elenco).");
            }
        });
        // Deciding and risks: Claude reasons with what the project knows; its proposals become buttons (quiet commands).
        Commands.Add(new("/decidi", "ti aiuto a decidere: opzioni, criteri pesati, cosa non sappiamo, costo del rimandare, raccomandazione", "la scelta"),
            call => StrategyAskAsync(call, decide: true));
        Commands.Add(new("/premortem", "immagina che sia fallito: perché, i segnali precoci e le mitigazioni (diventano rischi)", "decisione, obiettivo o progetto"),
            call => StrategyAskAsync(call, decide: false));
        Commands.Add(new("/escalation", "bozza del messaggio per chi può sbloccare un problema: impatto, opzioni, cosa serve (non lo manda)", "il problema"),
            call => StrategyPromptAsync(call, "Scrivi il problema: `/escalation il fornitore non consegna l'API e il rilascio slitta`.",
                today => _commands.EscalationPrompt(call.Rest, today)));
        Commands.Add(new("/retro-gestione", "retrospettiva di gestione del trimestre: esiti delle decisioni, rischi, deleghe, i tuoi schemi e un'abitudine da allenare"),
            call => StrategyPromptAsync(call, null, today => _commands.ManagementRetroPrompt(today)));
        Commands.Add(new("/punto", "il punto della settimana: stato, rischi, decisioni, deleghe, carico e le 3 priorità della prossima settimana"),
            call => Done(() => WeeklyReviewPost(call.Input)));
        Commands.Add(new("/non-facciamo", "aggiunge una cosa alla lista dei no", "cosa | perché", Hidden: true, Quiet: true),
            call => Done(() => Instant(call.Input, _commands.AddNotDoing(call.Rest, DateOnly.FromDateTime(_clock.GetLocalNow().DateTime)))));
        Commands.Add(new("/rischio", "registra un rischio", "titolo | probabilità | impatto | segnale | mitigazione", Hidden: true, Quiet: true),
            call => Done(() => Instant(call.Input, _commands.AddRisk(call.Rest, DateOnly.FromDateTime(_clock.GetLocalNow().DateTime)))));
        Commands.Add(new("/decisione", "registra una decisione", "cosa | perché | cosa ti aspetti | AAAA-MM-GG", Hidden: true, Quiet: true),
            call => Done(() => Instant(call.Input, _commands.AddDecision(call.Rest, DateOnly.FromDateTime(_clock.GetLocalNow().DateTime)))));
        Commands.Add(new("/da-decidere", "aggiunge una decisione in sospeso", "domanda | chi | AAAA-MM-GG | cosa costa non decidere", Hidden: true, Quiet: true),
            call => Done(() => Instant(call.Input, _commands.AddPendingDecision(call.Rest, DateOnly.FromDateTime(_clock.GetLocalNow().DateTime)))));
        Commands.Add(new("/appunto", "aggiunge una riga a To-do Appunti (anche Shift+🎤)", "testo"),
            call => Done(() => Instant(call.Input, _commands.AddQuickNote(call.Rest))));
        Commands.Add(new("/sentita", "segna che oggi hai sentito una persona (pagina Persone)", "nome"),
            call => Done(() => Instant(call.Input, _commands.MarkContacted(call.Rest, DateOnly.FromDateTime(_clock.GetLocalNow().DateTime)))));
        // The registry of what is said between colleagues (Registro.md and the calls): write, list, ask, all from
        // /registro. The old names still run when typed (and from the buttons), but are no longer suggested.
        Commands.Add(new("/registro", "cosa ci si è detti: senza testo gli impegni aperti; «detto|accordo|impegno Nome: cosa» per scrivere; altrimenti una domanda a Claude",
            "[detto|accordo|impegno Nome: cosa · impegni [nome] · domanda]"), RegistryAsync);
        Commands.Add(new("/detto", "segna nel registro un'informazione detta da qualcuno", "nome: cosa [#tema]", Hidden: true),
            call => Done(() => Instant(call.Input, _commands.AddSaid(Vault.SaidKind.Info, call.Rest, DateOnly.FromDateTime(_clock.GetLocalNow().DateTime)))));
        Commands.Add(new("/accordo", "segna nel registro un accordo preso con qualcuno", "nome: cosa [#tema]", Hidden: true),
            call => Done(() => Instant(call.Input, _commands.AddSaid(Vault.SaidKind.Accordo, call.Rest, DateOnly.FromDateTime(_clock.GetLocalNow().DateTime)))));
        Commands.Add(new("/impegno", "segna chi deve fare cosa, ed entro quando (io: se tocca a te)", "nome: cosa [entro giorno] [#tema]", Hidden: true),
            call => Done(() => Instant(call.Input, _commands.AddSaid(Vault.SaidKind.Impegno, call.Rest, DateOnly.FromDateTime(_clock.GetLocalNow().DateTime)))));
        Commands.Add(new("/impegni", "gli impegni aperti: tuoi e degli altri (anche di una persona)", "[nome]", Hidden: true),
            call => Done(() => Instant(call.Input, _commands.Commitments(call.Rest, DateOnly.FromDateTime(_clock.GetLocalNow().DateTime)))));
        Commands.Add(new("/chiedi", "domanda su cosa ci si è detti: risponde Claude dal registro e dalle call, con le fonti", "domanda", Hidden: true),
            AskSaidAsync);
        Commands.Add(new("/scorciatoie", "le tue richieste salvate: «nome = testo», poi /nome le manda", "[nome = testo]"),
            call => Done(() => TemplatesCommand(call.Input, call.Rest)));
        Commands.Add(new("/modelli", "i tuoi modelli di richiesta (ora /scorciatoie)", "[nome = testo]", Hidden: true),
            call => Done(() => TemplatesCommand(call.Input, call.Rest)));
        Commands.Add(new("/log", "ultimi avvisi ed errori del Buddy (tutto: ultime righe)", "[tutto]", Hidden: true),
            call => Done(() => Instant(call.Input, RecentLog(call.Rest.Equals("tutto", StringComparison.OrdinalIgnoreCase)))));
        Commands.Add(new("/segnala", "prepara il testo di una segnalazione (versione, sistema, ultimi errori, senza dati personali)", "[cosa è successo]"),
            call => Done(() => Instant(call.Input,
                "Ecco il testo, **senza percorsi, nomi, email né chiavi**. Rileggilo, copialo e incollalo in una issue: "
                + $"{IssueReport.NewIssueUrl}\n\n```markdown\n{IssueReport.Build(_options.Value, call.Rest, LogLines() ?? [], typeof(Conversation).Assembly.GetName().Version?.ToString(3) ?? "?")}\n```")));        Commands.Add(new("/aggiorna", "riavvia con la versione appena compilata"), call => Done(() =>
        {
            if (UpdateRequested is { } update)
            {
                Add(new ChatEntry(Speaker.User, call.Input));
                AddSystem("Riavvio con la versione nuova: ricompilo e riparto tra qualche secondo…");
                SaveToArchive();
                update();
            }
            else
            {
                Instant(call.Input, "Non c'è una versione nuova da usare (o il Buddy non gira dai sorgenti).");
            }
        }));
        Commands.Add(new("/riavvia", "chiude e riapre il Buddy"), call => Done(() =>
        {
            if (RestartRequested is { } restart)
            {
                Add(new ChatEntry(Speaker.User, call.Input));
                AddSystem("Riavvio il Buddy…");
                SaveToArchive();
                restart();
            }
            else
            {
                Instant(call.Input, "Non riesco a riavviare da qui: chiudi e riapri il Buddy.");
            }
        }));
        Commands.Add(new("/aiuto", "questo elenco"), _ => Done(() => AddSystem(HelpText())));

        // Answers the mentor's open question with nothing; reached only when there is none.
        Commands.Add(new("/salta", "ignora la domanda in sospeso", Group: CommandGroup.Mentor), _ => Done(() =>
        {
            const string nothing = "Nessuna domanda da saltare.";
            if (_showingSide)
            {
                AddSide(new ChatEntry(Speaker.System, nothing));
            }
            else
            {
                AddSystem(nothing);
            }
        }));
    }

    private static Task Done(Action action)
    {
        action();
        return Task.CompletedTask;
    }

    /// <summary>"/aiuto": the conversation's commands, the mentor's names, and the shortcuts.</summary>
    internal string HelpText()
    {
        var mentor = Commands.All.Where(c => c.Group == CommandGroup.Mentor && c.Name != "/mentore").Select(c => c.Name).ToList();
        var mentorLine = mentor.Count == 0 ? "" : $"\nMentore: {string.Join(" · ", mentor)} (/mentore per i dettagli)";
        return $"Comandi:\n{Commands.Help(CommandGroup.Chat)}{mentorLine}\n{HelpFooter}";
    }

    /// <summary>
    /// "/registro": the open commitments; "/registro detto|accordo|impegno Nome: cosa" writes a line; "/registro impegni
    /// [nome]" lists them; anything else is a question for Claude, as /chiedi.
    /// </summary>
    private Task RegistryAsync(CommandCall call)
    {
        var rest = call.Rest.Trim();
        var parts = rest.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
        var verb = parts.FirstOrDefault()?.ToLowerInvariant() ?? "";
        var after = parts.Length > 1 ? parts[1] : "";
        var today = DateOnly.FromDateTime(_clock.GetLocalNow().DateTime);
        Vault.SaidKind? kind = verb switch
        {
            "detto" or "info" => Vault.SaidKind.Info,
            "accordo" => Vault.SaidKind.Accordo,
            "impegno" => Vault.SaidKind.Impegno,
            _ => null,
        };
        if (kind is { } write)
        {
            return Done(() => Instant(call.Input, _commands.AddSaid(write, after, today)));
        }

        if (rest.Length == 0 || verb == "impegni")
        {
            return Done(() => Instant(call.Input, _commands.Commitments(verb == "impegni" ? after : "", today)
                + (rest.Length == 0 ? "\n\n" + RegistryHint : "")));
        }

        return AskSaidAsync(call);
    }

    private const string RegistryHint =
        "Per scrivere: `/registro detto Domenico: i test in PROD li decide lui #CleanEnergy`, `/registro accordo …`, "
        + "`/registro impegno Tony: mandarmi i sinonimi entro venerdì` (`io:` se tocca a te). "
        + "Per chiedere: `/registro cosa ci siamo detti con Domenico sui test in PROD?`.";

    /// <summary>
    /// "/chiedi cosa ci siamo detti con Domenico sui test in PROD?": Claude answers from the registry, the calls and the
    /// people's cards picked for the question, with its sources (it can open the notes for the details).
    /// </summary>
    /// <summary>"/decidi …" and "/premortem …": Claude, with the project's risks, open choices and decisions.</summary>
    private async Task StrategyAskAsync(CommandCall call, bool decide)
    {
        if (call.Rest.Trim().Length == 0)
        {
            Instant(call.Input, decide
                ? "Scrivi la scelta: `/decidi rifacciamo il login o correggiamo quello che c'è?`."
                : "Scrivi su cosa: `/premortem rilascio della nuova sincronizzazione a febbraio`.");
            return;
        }

        var today = DateOnly.FromDateTime(_clock.GetLocalNow().DateTime);
        Mode = ChatMode.Claude;
        await AskClaudeAsync(call.Input, attachment: null,
            promptOverride: decide ? _commands.DecidePrompt(call.Rest, today) : _commands.PremortemPrompt(call.Rest, today));
    }

    /// <summary>A strategy command that is a prompt for Claude ("/escalation …", "/retro-gestione").</summary>
    /// <param name="usage">Said instead when the command needs text and has none; null: it needs none.</param>
    private async Task StrategyPromptAsync(CommandCall call, string? usage, Func<DateOnly, string> prompt)
    {
        if (usage is not null && call.Rest.Trim().Length == 0)
        {
            Instant(call.Input, usage);
            return;
        }

        Mode = ChatMode.Claude;
        await AskClaudeAsync(call.Input, attachment: null, promptOverride: prompt(DateOnly.FromDateTime(_clock.GetLocalNow().DateTime)));
    }

    /// <summary>"/punto": the ritual's message; the reply (the three priorities) is saved, undoable.</summary>
    private void WeeklyReviewPost(string input)
    {
        var today = DateOnly.FromDateTime(_clock.GetLocalNow().DateTime);
        Add(new ChatEntry(Speaker.User, input));
        PostMentor(_commands.WeeklyReviewText(today), reply =>
        {
            PostMentor(_commands.SavePriorities(reply, today));
            return Task.CompletedTask;
        });
    }

    private async Task AskSaidAsync(CommandCall call)
    {
        if (call.Rest.Trim().Length == 0)
        {
            Instant(call.Input, "Scrivi la domanda: `/registro cosa ci siamo detti con Domenico sui test in PROD?`, "
                                + "`/registro cosa è ancora aperto su CleanEnergy?`, `/registro chi decide i rilasci?`.");
            return;
        }

        Mode = ChatMode.Claude;
        await AskClaudeAsync(call.Input, attachment: null, promptOverride: _commands.AskPrompt(call.Rest, DateOnly.FromDateTime(_clock.GetLocalNow().DateTime)));
    }

    /// <summary>"/commit" and "/pr": Claude drafts the message from the diff, warned about the files to leave out.</summary>
    private async Task DraftAsync(CommandCall call, bool commit)
    {
        var (prompt, message) = commit
            ? await _commands.CommitPromptAsync(_currentTask?.Id)
            : await _commands.PullRequestPromptAsync(_currentTask?.Id);
        if (prompt is null)
        {
            Instant(call.Input, message!);
            return;
        }

        // Local config and the like must stay out of the commit: say so, and tell Claude too.
        if (await _commands.DoNotCommitChangesAsync() is { Count: > 0 } excluded)
        {
            var list = string.Join(", ", excluded.Select(p => $"`{p}`"));
            AddSystem($"⚠ Tra le modifiche ci sono file da non committare: {string.Join(", ", excluded)}. "
                      + $"Lasciali fuori dal commit (per annullarli: git checkout -- {string.Join(' ', excluded)}).");
            prompt += $"\n\nQuesti file NON vanno nel commit (configurazione locale): {list}. Non descriverli e "
                      + "ricordami in una riga di escluderli.";
        }

        // Notes about people and about you (episodes, profile, cards, registry, calls) never go in a commit.
        if (await _commands.PrivateNoteChangesAsync() is { Count: > 0 } personal)
        {
            AddSystem($"🔒 Tra le modifiche ci sono note personali o sui colleghi: {string.Join(", ", personal)}. "
                      + "Non vanno mai committate: mettile nel .gitignore (o spostale fuori dal repository). "
                      + "Se erano già tracciate: git rm --cached <file>.");
            prompt += $"\n\nQuesti file sono note private e NON vanno nel commit: {string.Join(", ", personal.Select(p => $"`{p}`"))}. "
                      + "Non descriverli e non citarne il contenuto; ricordami in una riga di escluderli.";
        }

        // Small changes: the local model writes the draft (free); "/commit claude" asks Claude anyway.
        if (await DraftLocallyAsync(call, prompt))
        {
            return;
        }

        Mode = ChatMode.Claude;
        await AskClaudeAsync(call.Input, attachment: null, promptOverride: prompt);
    }

    /// <summary>
    /// "/modello" shows the models in use; "/modello sonnet" (or "claude sonnet") picks Claude's, "/modello locale
    /// qwen2.5:7b" the local one.
    /// </summary>
    private async Task ModelCommandAsync(string input, string argument)
    {
        var parts = argument.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0)
        {
            Instant(input, $"""
                **Modelli in uso**
                - Claude: **{ClaudeModelLabel(ClaudeModel)}**
                - Locale (Ollama): **{LocalModel}**

                Per cambiarli: click sul nome del modello in alto, oppure `/modello fable|opus|sonnet|haiku|predefinito`
                (Claude) e `/modello locale <nome>` (un modello installato in Ollama).
                """);
            return;
        }

        Add(new ChatEntry(Speaker.User, input));
        var target = parts[0].ToLowerInvariant();
        if (target is "locale" or "l" or "ollama")
        {
            if (parts.Length < 2)
            {
                AddSystem("Scrivi il nome del modello: `/modello locale llama3.2:3b`.");
                return;
            }

            SetLocalModel(parts[1]);
            return;
        }

        await SetClaudeModelAsync(target is "claude" or "c" ? (parts.Length > 1 ? parts[1] : "") : argument);
    }

    /// <summary>Sends one of the <see cref="TaskActions"/> (e.g. "/lavora NUSR-1") to Claude.</summary>
    public async Task RunTaskActionAsync(string action)
    {
        action = Claude.Behaviors.Rewrite(_options.Value, action) ?? action;
        TaskActionRun?.Invoke(action);
        if (!_options.Value.Mentor.AsksApproachFor(action))
        {
            Mode = ChatMode.Claude;
            await AskClaudeAsync(action, attachment: null);
            return;
        }

        // Mentoring: think first, then let Claude review the approach before it starts.
        Add(new ChatEntry(Speaker.User, action));
        PostMentor(Mentor.MentorPrompts.ApproachQuestion, async approach =>
        {
            Mode = ChatMode.Claude;
            if (approach.Length == 0)
            {
                await AskClaudeAsync(action, attachment: null);
                return;
            }

            ApproachGiven?.Invoke(action, approach);
            await AskClaudeAsync($"{action} — con il mio approccio", attachment: null,
                promptOverride: Mentor.MentorPrompts.ApproachForClaude(action, approach));
        });
    }

    internal static (string? Command, string Argument) SplitCommand(string input)
    {
        if (!input.StartsWith('/'))
        {
            return (null, input);
        }

        var space = input.IndexOf(' ');
        return space < 0
            ? (input.ToLowerInvariant(), "")
            : (input[..space].ToLowerInvariant(), input[(space + 1)..].Trim());
    }

    /// <summary>Where the log files are (set by the app), for /log.</summary>
    public string? LogFolder { get; set; }

    /// <summary>"/log": the latest warnings and errors of today's log; "/log tutto" the last lines whatever they are.</summary>
    private string RecentLog(bool everything)
    {
        var file = LatestLog();
        if (file is null)
        {
            return "Nessun file di log trovato.";
        }

        List<string> lines;
        try
        {
            lines = ReadLog(file);
        }
        catch (IOException ex)
        {
            return $"Non riesco a leggere il log: {ex.Message}";
        }

        var shown = everything
            ? lines.TakeLast(30).ToList()
            : lines.Where(l => l.Contains(" WRN ", StringComparison.Ordinal) || l.Contains(" ERR ", StringComparison.Ordinal)
                               || l.Contains(" CRT ", StringComparison.Ordinal)).TakeLast(15).ToList();
        if (shown.Count == 0)
        {
            return $"Nessun avviso o errore in `{file.Name}` 👍 (`/log tutto` per le ultime righe).";
        }

        var text = string.Join('\n', shown.Select(l => l.Length > 300 ? l[..300] + "…" : l));
        return $"**{(everything ? "Ultime righe" : "Ultimi avvisi ed errori")}** di `{file.Name}`:\n\n```\n{text}\n```";
    }

    private FileInfo? LatestLog() => LogFolder is null || !Directory.Exists(LogFolder)
        ? null
        : new DirectoryInfo(LogFolder).EnumerateFiles("*.log").OrderByDescending(f => f.LastWriteTimeUtc).FirstOrDefault();

    /// <summary>The lines of today's log, or null when there is none (read shared: the logger keeps it open).</summary>
    private List<string>? LogLines()
    {
        try
        {
            return LatestLog() is { } file ? ReadLog(file) : null;
        }
        catch (IOException)
        {
            return null;
        }
    }

    private static List<string> ReadLog(FileInfo file)
    {
        using var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd().Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Length > 0).ToList();
    }
}