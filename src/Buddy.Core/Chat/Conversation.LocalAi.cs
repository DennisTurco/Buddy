using Buddy.Core.Llm;
using Microsoft.Extensions.Logging;

namespace Buddy.Core.Chat;

/// <summary>
/// The local model's jobs in the chat (<see cref="LocalAiSettings"/>): it reads a message first and runs the buddy's
/// actions itself, searches the notes by meaning, drafts small commits, condenses long attachments for Claude and
/// gives the saved conversations a title. Each one falls back to what the chat did before when it is off or Ollama
/// does not answer.
/// </summary>
public sealed partial class Conversation
{
    private readonly Context.SemanticIndex? _semantic;
    private readonly HashSet<string> _titling = [];

    /// <summary>When the router started reading the message the local model then answers: the wait counts from there.</summary>
    private DateTimeOffset? _routedAt;

    /// <summary>The last message the router read and what it decided: a "/l" or "/c" of the same text corrects or confirms it.</summary>
    private (string Input, RouteDecision Decision)? _lastRoute;

    /// <summary>The route of the message being answered now, for the answer's badge; taken once.</summary>
    private RouteDecision? _answerRoute;

    /// <summary>The local model's jobs, for the windows too (card form, dictation); null in tests without it.</summary>
    public LocalAi? LocalAi { get; }

    // ---- Router -----------------------------------------------------------------------------------------------

    /// <summary>
    /// A message that is not a command, read by the local model first. Returns true when it was handled here:
    /// an action of the buddy (asked for confirmation when it writes), or a job for Claude while in local mode
    /// (offered with a button: Claude is never called without the user choosing it).
    /// </summary>
    private async Task<bool> TryRouteAsync(string input, Attachment? attachment)
    {
        var settings = _options.Value.LocalAi;
        if (LocalAi is null || attachment is not null || !settings.Router || (Mode == ChatMode.Claude && !settings.RouterInClaudeMode))
        {
            return false;
        }

        // Reading the message takes the local model a few seconds: the message and a waiting bubble show at once
        // (the answer replaces the bubble), and the working strip counts the time.
        ShowPending(input, "Leggo il messaggio…");
        PetState = PetState.Route;
        IsRouting = true;
        _routedAt = _clock.GetLocalNow();
        AnswerStarted ??= _routedAt;
        Notify(nameof(IsAnswering));
        RouteDecision? decision;
        try
        {
            decision = await LocalAi.RouteAsync(input);
        }
        finally
        {
            IsRouting = false;
            if (!IsAnswering)
            {
                AnswerStarted = null;
            }

            Notify(nameof(IsAnswering));
        }

        PetState = PetState.Idle;
        if (decision is null)
        {
            return false;
        }

        _log.LogDebug("Router: {Kind} {Action} «{Text}» ({Source}: {Reason})", decision.Kind, decision.Action, decision.Text, decision.Source, decision.Reason);
        _lastRoute = (input.Trim(), decision);
        var inClaude = Mode == ChatMode.Claude;
        _answerRoute = inClaude ? null : decision;
        switch (decision)
        {
            // Writes: always confirmed, with the way back to the model the user was talking to.
            case { Kind: RouteKind.Action, Action: "appunto" }:
                Add(new ChatEntry(Speaker.User, input));
                Add(new ChatEntry(Speaker.Local, $"Lo aggiungo a To-do Appunti?\n\n> {decision.Text}")
                {
                    RouteBadge = Badge(decision),
                    RouteTip = Tip(decision),
                    Actions =
                    [
                        new ChatAction("📝 Aggiungi", $"/appunto {decision.Text}", "Scrive l'appunto in To-do Appunti"),
                        inClaude
                            ? new ChatAction("No, mandalo a Claude", $"/c {input}", "Il messaggio va a Claude così com'è")
                            : new ChatAction("No, rispondimi", $"/l {input}", "Il modello locale risponde al messaggio"),
                    ],
                });
                return true;

            // Reads are instant and harmless, but in Claude mode the user asked Claude: leave it to Claude.
            case { Kind: RouteKind.Action } when !inClaude:
                await RunRoutedActionAsync(decision, input);
                return true;

            case { Kind: RouteKind.Claude } when !inClaude:
                Add(new ChatEntry(Speaker.User, input));
                Add(new ChatEntry(Speaker.Local, "Mi sembra un lavoro per Claude: legge il codice e ragiona meglio di me.")
                {
                    RouteBadge = Badge(decision),
                    RouteTip = Tip(decision),
                    Actions =
                    [
                        new ChatAction("Chiedi a Claude", $"/c {input}", "Passa a Claude e gli manda il messaggio"),
                        new ChatAction("Prova tu", $"/l {input}", "Risponde il modello locale, con le note del progetto"),
                    ],
                });
                return true;

            default:
                return false;
        }
    }

    /// <summary>A read action picked by the router, answered like its command but under the user's own words.</summary>
    private async Task RunRoutedActionAsync(RouteDecision decision, string input)
    {
        var (command, rest) = decision.Action switch
        {
            "stato" => ("/stato", decision.Text),
            "cerca" => ("/cerca", decision.Text.Length > 0 ? decision.Text : input),
            "oggi" => ("/oggi", ""),
            _ => ("/modifiche", ""),
        };

        if (_options.Value.Assistant.IsDisabled(command) || Commands.Find(command) is not { } registered)
        {
            await AskLocalAsync(input, attachment: null);
            return;
        }

        await RunAsync(registered, new CommandCall(command, rest, input, null));
        _answerRoute = null;
        if (Entries.LastOrDefault() is { Speaker: Speaker.Local } answer)
        {
            OnUi(() =>
            {
                answer.RouteBadge = Badge(decision);
                answer.RouteTip = Tip(decision);
                if (answer.Actions.Count == 0)
                {
                    answer.Actions = [new ChatAction("Non era questo", $"/l {input}", $"Ho usato {command}: rispondo alla domanda invece")];
                }
            });
        }
    }

    /// <summary>The badge of a routed answer: where the message went.</summary>
    internal static string Badge(RouteDecision decision) => decision switch
    {
        { Kind: RouteKind.Action, Action: "appunto" } => "📝 appunto",
        { Kind: RouteKind.Action } => $"⚡ /{decision.Action}",
        { Kind: RouteKind.Claude } => "✨ per Claude",
        _ => "🏠 note locali",
    };

    /// <summary>The badge's tooltip: what decided the route and why.</summary>
    internal static string Tip(RouteDecision decision)
    {
        var who = decision.Source switch
        {
            RouteSource.Rule => "Deciso da una regola fissa (subito)",
            RouteSource.Examples => "Deciso dagli esempi, anche le tue correzioni (in un attimo)",
            _ => "Deciso dal modello locale",
        };
        return decision.Reason.Length > 0 ? $"{who}: {decision.Reason}." : who + ".";
    }

    /// <summary>The route of the answer starting now, when the router sent this very message here.</summary>
    private (string? Badge, string? Tip) TakeRoute()
    {
        var route = _answerRoute;
        _answerRoute = null;
        return route is null ? (null, null) : (Badge(route), Tip(route));
    }

    /// <summary>
    /// "/l text" or "/c text" right after the router read the same text (the buttons under its answer): the user's
    /// choice is kept as an example, so the next similar message goes there by itself.
    /// </summary>
    private void LearnRoute(string text, RouteKind chosen)
    {
        if (_lastRoute is not { } last || !string.Equals(last.Input, text.Trim(), StringComparison.Ordinal))
        {
            return;
        }

        _lastRoute = null;
        if (LocalAi?.Routes is not { } routes || !routes.Record(text, chosen))
        {
            return;
        }

        if (last.Decision.Kind != chosen)
        {
            AddSystem(chosen == RouteKind.Claude
                ? "Ricevuto: messaggi come questo li proporrò a Claude."
                : "Ricevuto: a messaggi come questo risponderò io con le note.");
        }
    }

    // ---- Search -----------------------------------------------------------------------------------------------

    /// <summary>
    /// "/cerca": the vault's lines with the words at once, then the best pieces by words and by meaning, also from the
    /// shared notes, the journal and the saved conversations (not the vault lines already listed).
    /// </summary>
    private async Task SearchAsync(CommandCall call)
    {
        Instant(call.Input, _commands.Search(call.Rest));
        if (_semantic is null || call.Rest.Trim().Length == 0)
        {
            return;
        }

        PetState = PetState.Search;
        IReadOnlyList<Context.SemanticHit> hits;
        try
        {
            hits = await _semantic.SearchAsync(call.Rest, max: 6, taskId: _currentTask?.Id);
        }
        finally
        {
            PetState = PetState.Idle;
        }

        var words = call.Rest.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var fresh = hits.Where(h => h.Kind != Context.SearchSourceKind.Vault || !words.All(w => h.Text.Contains(w, StringComparison.OrdinalIgnoreCase)))
            .Take(5).ToList();
        if (fresh.Count == 0)
        {
            return;
        }

        var lines = fresh.Select(h =>
        {
            var snippet = string.Join(' ', h.Text.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries));
            snippet = snippet.Length > 180 ? snippet[..180] + "…" : snippet;
            var label = h.Heading == h.Title ? h.Title : $"{h.Title} › {h.Heading}";
            return $"- [{label}]({h.Link ?? _commands.ObsidianUri(h.RelativePath)}): {snippet}";
        });
        Add(new ChatEntry(Speaker.Local, "**Collegati** (per parole simili o per significato, anche nel diario e nelle conversazioni)\n\n"
                                         + string.Join('\n', lines)));
        SaveToArchive();
    }

    // ---- Feedback on the sources ------------------------------------------------------------------------------

    /// <summary>The answers whose sources can still be voted: the question and the sources, by the token in the buttons.</summary>
    private readonly Dictionary<int, (string Question, IReadOnlyList<string> Sources, IReadOnlyList<string?> Chips)> _votable = [];

    private int _nextVote;

    /// <summary>👍 / 👎 under an answer with sources the search can weigh.</summary>
    private IReadOnlyList<ChatAction> VoteActions(string question, Context.BuiltContext? context)
    {
        var keys = context?.VotableKeys() ?? [];
        if (_semantic?.Feedback is null || keys.Count == 0)
        {
            return [];
        }

        var token = ++_nextVote;
        _votable[token] = (question, keys, context!.LinkedKeys());
        return
        [
            new ChatAction("👍 Fonti utili", $"/voto su {token}", "Le note usate erano quelle giuste: le cercherò un po' più spesso"),
            new ChatAction("👎 Fonti sbagliate", $"/voto giu {token}", "Le note usate non c'entravano: le cercherò un po' meno"),
        ];
    }

    /// <summary>
    /// "/voto su|giu N" (from the buttons): writes the vote on this PC; the search weighs it from now on.
    /// "/voto giu N i" (the ✕ on a source chip): only that source had nothing to do with it; the others can still be voted.
    /// </summary>
    private Task VoteAsync(CommandCall call)
    {
        var parts = call.Rest.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 3 && int.TryParse(parts[1], out var chipToken) && int.TryParse(parts[2], out var chip)
            && _votable.TryGetValue(chipToken, out var answer) && _semantic?.Feedback is { } chipFeedback)
        {
            if (chip < 0 || chip >= answer.Chips.Count || answer.Chips[chip] is not { } key)
            {
                AddSystem("Questa fonte non si può votare.");
                return Task.CompletedTask;
            }

            AddSystem(chipFeedback.Record(answer.Question, [key], -1)
                ? "👎 Grazie: per domande così cercherò meno quella nota."
                : "Non riesco a salvare il voto.");
            return Task.CompletedTask;
        }

        if (parts.Length != 2 || !int.TryParse(parts[1], out var token) || !_votable.Remove(token, out var voted) || _semantic?.Feedback is not { } feedback)
        {
            AddSystem("Questo voto non vale più: le fonti di quella risposta non sono più in memoria.");
            return Task.CompletedTask;
        }

        var vote = parts[0].Equals("su", StringComparison.OrdinalIgnoreCase) ? 1 : -1;
        AddSystem(feedback.Record(voted.Question, voted.Sources, vote)
            ? vote > 0 ? "👍 Grazie: cercherò quelle note un po' più spesso." : "👎 Grazie: cercherò quelle note un po' meno."
            : "Non riesco a salvare il voto.");
        return Task.CompletedTask;
    }

    // ---- Drafts, attachments, titles --------------------------------------------------------------------------

    /// <summary>
    /// /commit and /pr written by the local model when the changes are small; true when it did. "/commit claude"
    /// (or a big diff, or no answer) leaves it to Claude.
    /// </summary>
    private async Task<bool> DraftLocallyAsync(CommandCall call, string prompt)
    {
        if (LocalAi is null || call.Rest.Equals("claude", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        PetState = PetState.Think;
        var draft = await LocalAi.DraftAsync(prompt);
        PetState = PetState.Idle;
        if (draft is null)
        {
            return false;
        }

        Add(new ChatEntry(Speaker.User, call.Input));
        Add(new ChatEntry(Speaker.Local, draft + "\n\n_Bozza del modello locale._")
        {
            Actions = [new ChatAction("Rifallo con Claude", $"{call.Command} claude", "Claude legge il diff e scrive la bozza")],
        });
        SaveToArchive();
        return true;
    }

    /// <summary>
    /// A long attachment, condensed by the local model before it goes to Claude (said in the chat): a log or a stack
    /// trace keeping errors, files and lines, documentation keeping headings, requirements, decisions and open points.
    /// </summary>
    private async Task<Attachment?> CondenseForClaudeAsync(Attachment? attachment)
    {
        if (LocalAi is null || attachment?.AllText is not { } text || text.Length <= _options.Value.LocalAi.CondenseAboveChars)
        {
            return attachment;
        }

        var document = attachment.IsDocument;
        AddSystem($"📎 Allegato lungo ({text.Length:N0} caratteri): lo riassumo in locale prima di mandarlo a Claude…");
        if (await LocalAi.CondenseAsync(text, document) is not { } condensed)
        {
            return attachment;
        }

        AddSystem($"📎 Riassunto: {condensed.Length:N0} caratteri invece di {text.Length:N0}. (Si spegne in Impostazioni → AI locale.)");
        var note = document
            ? "riassunto dal modello locale: titoli, requisiti, decisioni, nomi e numeri sono riportati alla lettera"
            : "riassunto dal modello locale: errori, file e righe sono riportati alla lettera";
        return attachment with { Text = $"[Allegato di {text.Length} caratteri {note}]\n{condensed}", Inlined = [] };
    }

    /// <summary>Once a conversation has a few messages, the local model gives it a title for the list of saved ones.</summary>
    private void TitleInBackground()
    {
        if (LocalAi is null || Archive is not { } archive || !_options.Value.LocalAi.ConversationTitles)
        {
            return;
        }

        var id = _conversationId;
        var messages = Entries.Where(e => e.Speaker is Speaker.User or Speaker.Claude or Speaker.Local && e.Text.Length > 0)
            .Select(e => e.Text).ToList();
        if (messages.Count < 3 || !_titling.Add(id))
        {
            return;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                if (archive.Find(id) is { AiTitle: null } && await LocalAi.TitleAsync(messages) is { } title)
                {
                    archive.SetAiTitle(id, title);
                }
            }
            finally
            {
                OnUi(() => _titling.Remove(id));
            }
        });
    }

    // ---- Appunti ----------------------------------------------------------------------------------------------

    /// <summary>"/suggerisci": where each open appunto could go, proposed by the local model; nothing is moved.</summary>
    private async Task SuggestSortingAsync(CommandCall call)
    {
        var appunti = _commands.OpenAppunti();
        if (appunti.Count == 0)
        {
            Instant(call.Input, "Non ci sono appunti aperti in To-do Appunti.");
            return;
        }

        Add(new ChatEntry(Speaker.User, call.Input));
        PetState = PetState.Think;
        var proposals = LocalAi is null ? null : await LocalAi.SortAsync(appunti);
        PetState = PetState.Idle;
        if (proposals is null)
        {
            Add(new ChatEntry(Speaker.Local, "Il modello locale non ha risposto (Ollama è avviato?). Puoi usare la skill /smista con Claude."));
            return;
        }

        var lines = proposals.Select(p =>
        {
            var title = appunti[p.Number - 1].Split(" — ")[0];
            return $"| {p.Number} | {(title.Length > 60 ? title[..60] + "…" : title)} | **{p.Column}** | {p.Reason} |";
        });
        Add(new ChatEntry(Speaker.Local,
            $"**Dove sposterei gli appunti** (proposta: non ho spostato niente)\n\n| # | Appunto | Dove | Perché |\n|---|---|---|---|\n{string.Join('\n', lines)}")
        {
            Actions = [new ChatAction("Smista con Claude", "/smista", "La skill /smista sposta davvero le voci, chiedendoti conferma")],
        });
        SaveToArchive();
    }
}
