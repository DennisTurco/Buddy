namespace Buddy.Core.Chat;

/// <summary>
/// What can be done with an answer: follow-ups, pins, notes from answers, request templates, suggestions and
/// quick-reply buttons.
/// </summary>
public sealed partial class Conversation
{
    /// <summary>Quick follow-ups under a model's answer: the request, sent to the same model.</summary>
    public static readonly IReadOnlyList<(string Label, string Request)> FollowUps =
    [
        ("Più semplice", "Rispiegami la tua ultima risposta in modo più semplice, come a chi non conosce l'argomento."),
        ("Un esempio", "Fammi un esempio concreto di quello che hai appena spiegato, possibilmente legato al mio progetto."),
        ("Riassumi", "Riassumi la tua ultima risposta in 3 righe."),
    ];

    /// <summary>Sends a quick follow-up about <paramref name="answer"/> to the model that wrote it.</summary>
    public async Task FollowUpAsync(ChatEntry answer, string request)
    {
        // An older answer: say which one, by its beginning.
        if (Entries.LastOrDefault(e => e.Speaker == answer.Speaker && e is not PermissionEntry) != answer)
        {
            var start = answer.Text.ReplaceLineEndings(" ").Trim();
            request = request.Replace("la tua ultima risposta", "la tua risposta", StringComparison.Ordinal)
                .Replace("quello che hai appena spiegato", "quello che hai spiegato", StringComparison.Ordinal)
                + $" (la risposta che inizia con «{(start.Length > 120 ? start[..120] + "…" : start)}»)";
        }

        if (answer.Speaker == Speaker.Claude)
        {
            Mode = ChatMode.Claude;
            await AskClaudeAsync(request, attachment: null);
        }
        else
        {
            Mode = ChatMode.Local;
            await AskLocalAsync(request, attachment: null);
        }
    }

    // ---- Pins, notes from answers, request templates ---------------------------------------------------------

    /// <summary>Pins or unpins a message (kept in the strip at the top); saved with the conversation.</summary>
    public void TogglePin(ChatEntry entry)
    {
        entry.IsPinned = !entry.IsPinned;
        Notify(nameof(Pinned));
        SaveToArchive();
    }

    /// <summary>The pinned messages, oldest first.</summary>
    public IReadOnlyList<ChatEntry> Pinned => Entries.Where(e => e.IsPinned).ToList();

    /// <summary>The page a saved answer goes to by default (Pagine/Da Claude).</summary>
    public const string AnswersPage = "Da Claude";

    /// <summary>
    /// "💾 Salva come nota": the answer becomes a note in one of your pages (Pagine/&lt;page&gt;/), with the date and the
    /// task of the branch; returns the note's path, or null (and says why in the chat) when it cannot be written.
    /// </summary>
    public string? SaveAsNote(ChatEntry answer, string title, string page)
    {
        try
        {
            var path = Vault.CustomPages.CreateNote(_options.Value.ProjectPath, string.IsNullOrWhiteSpace(page) ? AnswersPage : page.Trim(),
                title, answer.Text, _currentTask?.Id);
            AddSystem($"💾 Salvata nel vault: {path.Replace('\\', '/')} (Bacheca → la pagina «{(string.IsNullOrWhiteSpace(page) ? AnswersPage : page.Trim())}»).");
            return path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AddSystem($"Non riesco a salvare la nota: {ex.Message}");
            return null;
        }
    }

    /// <summary>The request templates as (name, text), from "nome = testo" lines of the settings.</summary>
    public IReadOnlyList<(string Name, string Text)> Templates =>
        _options.Value.Assistant.Templates
            .Select(t => t.Split('=', 2))
            .Where(p => p.Length == 2 && p[0].Trim().Length > 0 && p[1].Trim().Length > 0)
            .Select(p => (Name: p[0].Trim().TrimStart('/').ToLowerInvariant(), Text: p[1].Trim()))
            .ToList();

    /// <summary>"/nome resto" with a template: the text to send ({testo} replaced by the rest, or the rest appended).</summary>
    internal string? ExpandTemplate(string command, string rest)
    {
        var name = command.TrimStart('/');
        var template = Templates.FirstOrDefault(t => t.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (template.Name is null)
        {
            return null;
        }

        return template.Text.Contains("{testo}", StringComparison.OrdinalIgnoreCase)
            ? template.Text.Replace("{testo}", rest, StringComparison.OrdinalIgnoreCase).Trim()
            : rest.Length > 0 ? $"{template.Text}\n\n{rest}" : template.Text;
    }

    /// <summary>"/scorciatoie" (once /modelli): lists them; "/modelli nome = testo" adds (or replaces) one; "/modelli -nome" removes it.</summary>
    private void TemplatesCommand(string input, string argument)
    {
        var list = _options.Value.Assistant.Templates;
        if (argument.StartsWith('-') && argument.Length > 1)
        {
            var name = argument[1..].Trim().TrimStart('/');
            var removed = list.RemoveAll(t => t.Split('=', 2)[0].Trim().TrimStart('/').Equals(name, StringComparison.OrdinalIgnoreCase));
            Instant(input, removed > 0 ? $"Tolto il modello `/{name}`." : $"Non c'è un modello `/{name}`.");
            Notify(nameof(Templates));
            return;
        }

        if (argument.Contains('='))
        {
            var (name, text) = (argument.Split('=', 2)[0].Trim().TrimStart('/').ToLowerInvariant(), argument.Split('=', 2)[1].Trim());
            if (name.Length == 0 || name.Contains(' ') || text.Length == 0)
            {
                Instant(input, "Scrivi `/scorciatoie nome = testo` (il nome senza spazi; nel testo `{testo}` è quello che scriverai dopo il comando).");
                return;
            }

            if (Commands.Find("/" + name) is not null)
            {
                Instant(input, $"`/{name}` è già un comando del Buddy: scegli un altro nome.");
                return;
            }

            list.RemoveAll(t => t.Split('=', 2)[0].Trim().TrimStart('/').Equals(name, StringComparison.OrdinalIgnoreCase));
            list.Add($"{name} = {text}");
            Instant(input, $"Salvato: `/{name}` → {text}");
            Notify(nameof(Templates));
            return;
        }

        var templates = Templates;
        Instant(input, templates.Count == 0
            ? "Nessun modello di richiesta. Creane una: `/scorciatoie stack = Spiegami questo stack trace e la causa probabile: {testo}`, poi usalo con `/stack …`."
            : "**I tuoi modelli di richiesta**\n\n" + string.Join('\n', templates.Select(t => $"- `/{t.Name}` → {t.Text}"))
              + "\n\nAggiungi con `/scorciatoie nome = testo`, togli con `/scorciatoie -nome`.");
    }

    /// <summary>A suggestion of the buddy with buttons (each sends its command), e.g. "passo a Sonnet?" [Sì].</summary>
    public void Suggest(string text, params ChatAction[] actions) =>
        Add(new ChatEntry(Speaker.System, text) { Actions = actions });

    /// <summary>A clicked action button: its command is sent like a typed one; the buttons of that message go away.</summary>
    /// <summary>
    /// Takes the replies proposed by the model out of the message (<see cref="QuickReplies"/>) and shows them as buttons
    /// that send that text; the line is removed even when the setting is off, so it never shows.
    /// </summary>
    private void ApplyQuickReplies(ChatEntry entry)
    {
        // Risks, decisions and choices proposed by Claude (/decidi, /premortem): buttons, written only when clicked.
        var (withoutProposals, proposals) = StrategyProposals.Extract(entry.Text);
        if (proposals.Count > 0)
        {
            entry.Text = withoutProposals;
            entry.Actions = [.. entry.Actions, .. proposals];
        }

        var (text, replies) = QuickReplies.Extract(entry.Text);
        if (text == entry.Text)
        {
            return;
        }

        entry.Text = text;
        if (_options.Value.Assistant.QuickReplies && replies.Count > 0)
        {
            entry.Actions = [.. entry.Actions, .. replies.Select(r => new ChatAction(r, r, "Rispondi così (o scrivi la tua risposta)"))];
        }
    }

    public Task RunActionAsync(ChatEntry entry, ChatAction action)
    {
        var (command, rest) = SplitCommand(action.Command);
        if (command is not null && Commands.Find(command) is { Command.Quiet: true } quiet)
        {
            entry.Actions = entry.Actions.Where(a => !a.Command.StartsWith(command + " ", StringComparison.Ordinal) && a.Command != command).ToList();
            return quiet.Run(new CommandCall(command, rest, action.Command, null));
        }

        entry.Actions = [];
        return SendAsync(action.Command);
    }

    /// <summary>Raised with the command (e.g. "/pillola") each time one of the buddy's commands or Claude's skills is run: the usage counts.</summary>
    public event Action<string>? FeatureUsed;
}
