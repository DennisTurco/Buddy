using System.Text.Json;
using Microsoft.Extensions.Options;

namespace Buddy.Core.Llm;

/// <summary>What the router made of a message.</summary>
public enum RouteKind
{
    /// <summary>A question for the notes: the local model answers.</summary>
    Local,

    /// <summary>Work on the code, analysis, long explanations: Claude's.</summary>
    Claude,

    /// <summary>One of the buddy's own actions (<see cref="LocalAi.Actions"/>).</summary>
    Action,
}

/// <param name="Action">For <see cref="RouteKind.Action"/>: appunto, stato, cerca, oggi or modifiche.</param>
/// <param name="Text">What the action needs: the appunto's text, the task id, the words to search.</param>
public sealed record RouteDecision(RouteKind Kind, string? Action = null, string Text = "")
{
    /// <summary>What decided it: a fixed rule, the examples (also the user's corrections) or the local model.</summary>
    public RouteSource Source { get; init; } = RouteSource.Model;

    /// <summary>Why, in a few words, for the badge's tooltip; empty when the model gave no reason.</summary>
    public string Reason { get; init; } = "";
}

public enum RouteSource
{
    Rule,
    Examples,
    Model,
}

/// <summary>A card's fields as the local model filled them from pasted text; empty when not found.</summary>
public sealed record CardDraft(
    string Title, string DoneWhen, string Context, string Where, string Details,
    IReadOnlyList<string> Tags, string Priority, string Estimate);

/// <summary>Where an appunto could go: <paramref name="Column"/> is To-Do, Da valutare, In attesa or Rifiutare.</summary>
public sealed record SortProposal(int Number, string Column, string Reason);

/// <summary>
/// The local model's jobs besides the chat (see <see cref="LocalAiSettings"/>): short, well-defined tasks that a small
/// model does well when its answer is constrained (JSON) and checked. Each method returns null when the job is off,
/// Ollama is not reachable or the answer is unusable: the caller then does what it did before.
/// </summary>
public sealed class LocalAi
{
    /// <summary>The buddy's actions the router can pick.</summary>
    public static readonly string[] Actions = ["appunto", "stato", "cerca", "oggi", "modifiche"];

    public static readonly string[] SortColumns = ["To-Do", "Da valutare", "In attesa", "Rifiutare"];

    /// <summary>The model: messages, the output's shape (null = free text, "" = any JSON, else a JSON Schema), cancellation.</summary>
    private readonly Func<IReadOnlyList<LlmMessage>, string?, CancellationToken, Task<string>> _complete;
    private readonly IOptions<BuddySettings> _options;

    public LocalAi(OllamaClient ollama, IOptions<BuddySettings> options)
        : this((messages, format, ct) => ollama.CompleteAsync(messages, format is not null, Model(options.Value), ct,
            string.IsNullOrEmpty(format) ? null : format), options, real: true)
    {
    }

    /// <summary>With a stand-in for the model (tests): it only learns whether JSON is asked.</summary>
    internal LocalAi(Func<IReadOnlyList<LlmMessage>, bool, CancellationToken, Task<string>> complete, IOptions<BuddySettings> options)
        : this((messages, format, ct) => complete(messages, format is not null, ct), options, real: false)
    {
    }

    /// <param name="real">Only tells this constructor apart from the test one (both take a lambda).</param>
    private LocalAi(Func<IReadOnlyList<LlmMessage>, string?, CancellationToken, Task<string>> complete, IOptions<BuddySettings> options, bool real)
    {
        _complete = complete;
        _options = options;
        IsReal = real;
    }

    /// <summary>False with a stand-in model (tests).</summary>
    internal bool IsReal { get; }

    /// <summary>Input characters a job may send, leaving room for the system prompt and the answer.</summary>
    private int InputChars(string system, int answerTokens = 1024) =>
        Math.Max(2000, TokenBudget.Chars(_options.Value.Ollama.ContextTokens, answerTokens) - system.Length - 200);

    public LocalAiSettings Settings => _options.Value.LocalAi;

    private static string Model(BuddySettings settings) =>
        string.IsNullOrWhiteSpace(settings.LocalAi.Model) ? settings.Ollama.Model : settings.LocalAi.Model;

    // ---- Router -----------------------------------------------------------------------------------------------

    private static string RouterPrompt => Prompts.PromptLibrary.Render("Local/router");

    /// <summary>The examples the router compares a message with, and the user's corrections; null: only rules and model.</summary>
    public RouteMemory? Routes { get; set; }

    /// <summary>
    /// Where a message goes; null when the router is off or the model's answer is unusable. Plain cases are decided by
    /// <see cref="RouteShortcuts"/> at once, close matches of the examples by <see cref="Routes"/> in milliseconds;
    /// only the rest waits for the local model, which also sees the user's latest corrections.
    /// </summary>
    public async Task<RouteDecision?> RouteAsync(string message, CancellationToken cancellationToken = default)
    {
        if (!Settings.Router || string.IsNullOrWhiteSpace(message))
        {
            return null;
        }

        if (RouteShortcuts.Match(message, _options.Value.TaskIdPattern) is { } shortcut)
        {
            return shortcut;
        }

        if (Routes is not null && await Routes.ClassifyAsync(message, cancellationToken) is { } known)
        {
            return known;
        }

        var prompt = Routes?.Corrections(6) is { Length: > 0 } learned
            ? $"{RouterPrompt}\n\nCorrezioni dell'utente (seguile per messaggi simili):\n{learned}"
            : RouterPrompt;
        using var json = await AskJsonAsync(prompt, message, cancellationToken, Schemas.Router);
        if (json is null)
        {
            return null;
        }

        var root = json.RootElement;
        var kind = Str(root, "tipo").ToLowerInvariant();
        var action = Str(root, "azione").ToLowerInvariant();
        var text = Str(root, "testo");
        return kind switch
        {
            "azione" when Actions.Contains(action) && (action != "appunto" || text.Length > 0) => new RouteDecision(RouteKind.Action, action, text),
            "claude" => new RouteDecision(RouteKind.Claude),
            _ => new RouteDecision(RouteKind.Local),
        };
    }

    // ---- Card form --------------------------------------------------------------------------------------------

    private static string CardPrompt => Prompts.PromptLibrary.Render("Local/card");

    /// <summary>The form's fields filled from what was written or pasted in it; null when off or unusable.</summary>
    public async Task<CardDraft?> DraftCardAsync(string text, CancellationToken cancellationToken = default)
    {
        if (!Settings.FormAssist || string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var input = text.Length > InputChars(CardPrompt) ? text[..InputChars(CardPrompt)] : text;
        using var json = await AskJsonAsync(CardPrompt, input, cancellationToken, Schemas.Card);
        if (json is null)
        {
            return null;
        }

        var root = json.RootElement;
        var tags = root.TryGetProperty("tag", out var t) && t.ValueKind == JsonValueKind.Array
            ? t.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!.Trim().ToLowerInvariant())
                .Where(x => x.Length is > 0 and <= 20 && !x.Contains(' ')).Distinct().Take(3).ToList()
            : [];
        var priority = Str(root, "priorita").ToUpperInvariant();
        var draft = new CardDraft(Str(root, "titolo"), Str(root, "fatto_quando"), Str(root, "contesto"), Str(root, "dove"),
            Str(root, "dettagli"), tags, priority is "P1" or "P2" or "P3" ? priority : "", Str(root, "stima"));
        return draft.Title.Length + draft.DoneWhen.Length + draft.Details.Length + draft.Context.Length == 0 ? null : draft;
    }

    // ---- Small texts ------------------------------------------------------------------------------------------

    private static string TitlePrompt => Prompts.PromptLibrary.Render("Local/title");

    /// <summary>A short title for a saved conversation; null when off or unusable.</summary>
    public async Task<string?> TitleAsync(IEnumerable<string> messages, CancellationToken cancellationToken = default)
    {
        if (!Settings.ConversationTitles)
        {
            return null;
        }

        var text = string.Join("\n---\n", messages.Select(m => m.Length > 400 ? m[..400] + "…" : m).Take(6));
        var title = (await AskTextAsync(TitlePrompt, text, cancellationToken))?.Split('\n')[0].Trim().Trim('"', '«', '»', '*', '#', ' ', '.');
        return title is { Length: > 2 and <= 80 } ? title : null;
    }

    private static string SortPrompt => Prompts.PromptLibrary.Render("Local/sort");

    /// <summary>Where each appunto could go (nothing is moved); null when off or unusable.</summary>
    public async Task<IReadOnlyList<SortProposal>?> SortAsync(IReadOnlyList<string> appunti, CancellationToken cancellationToken = default)
    {
        if (!Settings.SortSuggestions || appunti.Count == 0)
        {
            return null;
        }

        // Each appunto shortened so that all of them fit the context window (the numbers must stay right).
        var each = Math.Clamp(InputChars(SortPrompt, answerTokens: 40 * appunti.Count + 200) / appunti.Count - 8, 60, 300);
        var list = string.Join('\n', appunti.Select((a, i) => $"{i + 1}. {(a.Length > each ? a[..each] + "…" : a)}"));
        using var json = await AskJsonAsync(SortPrompt, list, cancellationToken, Schemas.Sort);
        if (json is null || !json.RootElement.TryGetProperty("proposte", out var items) || items.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var proposals = new List<SortProposal>();
        foreach (var item in items.EnumerateArray())
        {
            var number = item.TryGetProperty("n", out var n) && n.TryGetInt32(out var value) ? value : proposals.Count + 1;
            var column = SortColumns.FirstOrDefault(c => c.Equals(Str(item, "colonna"), StringComparison.OrdinalIgnoreCase));
            if (column is not null && number >= 1 && number <= appunti.Count && proposals.All(p => p.Number != number))
            {
                proposals.Add(new SortProposal(number, column, Str(item, "perche")));
            }
        }

        return proposals.Count == 0 ? null : proposals.OrderBy(p => p.Number).ToList();
    }

    /// <summary>
    /// The /commit or /pr draft written locally from the same prompt Claude would get; null when off, the prompt is
    /// too big for a small model, or the answer is unusable.
    /// </summary>
    public async Task<string?> DraftAsync(string prompt, CancellationToken cancellationToken = default)
    {
        if (!Settings.LocalDrafts || prompt.Length > Math.Min(Settings.LocalDraftMaxChars, InputChars("", 600)))
        {
            return null;
        }

        var draft = await AskTextAsync("Sei un assistente che scrive messaggi di commit e descrizioni di PR. Segui le istruzioni.", prompt, cancellationToken);
        return draft is { Length: > 10 } ? draft.Trim() : null;
    }

    /// <summary>
    /// A turn of a conversation the caller keeps (system prompt first, then the exchanges): the model's next message,
    /// or null when Ollama does not answer. Used by the mentor's reflections on episodes.
    /// </summary>
    public async Task<string?> ChatAsync(IReadOnlyList<LlmMessage> messages, CancellationToken cancellationToken = default)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(Timeout);
        try
        {
            return await _complete(messages, null, timeout.Token) is { } answer && answer.Trim().Length > 0 ? StripFence(answer.Trim()) : null;
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or JsonException
                                   || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            return null;
        }
    }

    private static string CondensePrompt => Prompts.PromptLibrary.Render("Local/condense");

    private static string CondenseDocumentPrompt => Prompts.PromptLibrary.Render("Local/condense-document");

    /// <summary>Most pieces a long attachment is condensed in; beyond them the middle is left out (said in the text).</summary>
    internal const int MaxCondensePieces = 5;

    /// <summary>
    /// A long attachment condensed for Claude; null when off, short enough, or unusable. Longer than the context window
    /// it is condensed in pieces cut at line ends (Ollama would otherwise drop the start without saying), and past
    /// <see cref="MaxCondensePieces"/> pieces the first and last ones are kept: errors are usually at the end.
    /// </summary>
    /// <param name="document">True for documentation or notes (kept: headings, requirements, decisions), false for a
    /// log, a stack trace or code (kept: errors, files, lines).</param>
    public async Task<string?> CondenseAsync(string text, bool document = false, CancellationToken cancellationToken = default)
    {
        if (!Settings.CondenseAttachments || text.Length <= Settings.CondenseAboveChars)
        {
            return null;
        }

        var prompt = document ? CondenseDocumentPrompt : CondensePrompt;
        var pieces = Pieces(text, InputChars(prompt, answerTokens: 1500));
        var skipped = 0;
        if (pieces.Count > MaxCondensePieces)
        {
            skipped = pieces.Count - MaxCondensePieces;
            pieces = [pieces[0], .. pieces[^(MaxCondensePieces - 1)..]];
        }

        var parts = new List<string>();
        for (var i = 0; i < pieces.Count; i++)
        {
            if (await AskTextAsync(prompt, pieces[i], cancellationToken) is not { } part)
            {
                return null;
            }

            parts.Add(part.Trim());
            if (i == 0 && skipped > 0)
            {
                parts.Add($"[… {skipped} parti centrali non riassunte …]");
            }
        }

        var condensed = string.Join("\n\n", parts);
        return condensed.Length > 40 && condensed.Length < text.Length / 2 ? condensed : null;
    }

    /// <summary>The text cut in pieces of at most <paramref name="size"/> characters, at line ends when there are any.</summary>
    internal static List<string> Pieces(string text, int size)
    {
        var pieces = new List<string>();
        var start = 0;
        while (start < text.Length)
        {
            var end = Math.Min(text.Length, start + size);
            if (end < text.Length && text.LastIndexOf('\n', end - 1, end - start) is var cut && cut > start + size / 2)
            {
                end = cut + 1;
            }

            pieces.Add(text[start..end]);
            start = end;
        }

        return pieces;
    }

    private static string DictationPrompt => Prompts.PromptLibrary.Render("Local/dictation");

    /// <summary>The dictation tidied up; null when off or when the model changed it too much to trust.</summary>
    public async Task<string?> CleanDictationAsync(string text, CancellationToken cancellationToken = default)
    {
        if (!Settings.CleanDictation || text.Trim().Length < 12)
        {
            return null;
        }

        if (text.Length > InputChars(DictationPrompt, answerTokens: TokenBudget.Tokens(text) + 100))
        {
            return null; // too long to be given back whole
        }

        var cleaned = (await AskTextAsync(DictationPrompt, text, cancellationToken))?.Trim().Trim('"', '«', '»');

        // A rewrite, an answer or a summary is not a clean-up: the original is kept.
        return cleaned is { Length: > 0 } && cleaned.Length >= text.Length * 0.6 && cleaned.Length <= text.Length * 1.3 + 10 ? cleaned : null;
    }

    /// <summary>A JSON object asked with a one-off request (the episode's fields after a reflection); null when unusable.</summary>
    public Task<JsonDocument?> JsonAsync(string system, string user, CancellationToken cancellationToken = default) =>
        AskJsonAsync(system, user.Length > InputChars(system) ? user[^InputChars(system)..] : user, cancellationToken);

    // ---- Calls ------------------------------------------------------------------------------------------------

    private async Task<JsonDocument?> AskJsonAsync(string system, string user, CancellationToken cancellationToken, string? schema = null)
    {
        if (await AskAsync(system, user, schema ?? "", cancellationToken) is not { } answer)
        {
            return null;
        }

        // Small models sometimes wrap the object in a sentence or a code fence.
        var start = answer.IndexOf('{');
        var end = answer.LastIndexOf('}');
        if (start < 0 || end <= start)
        {
            return null;
        }

        try
        {
            var document = JsonDocument.Parse(answer[start..(end + 1)]);
            if (document.RootElement.ValueKind == JsonValueKind.Object)
            {
                return document;
            }

            document.Dispose();
            return null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private async Task<string?> AskTextAsync(string system, string user, CancellationToken cancellationToken) =>
        await AskAsync(system, user, format: null, cancellationToken) is { } answer && answer.Trim().Length > 0
            ? StripFence(answer.Trim())
            : null;

    /// <summary>Longest wait for one job (a cold model takes ~10 s to load): after that the caller goes on without it.</summary>
    internal TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(90);

    private async Task<string?> AskAsync(string system, string user, string? format, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(Timeout);
        try
        {
            return await _complete([LlmMessage.System(system), LlmMessage.User(user)], format, timeout.Token);
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or JsonException
                                   || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            return null; // Ollama off, the model missing or too slow: the caller does what it did before
        }
    }

    private static string StripFence(string text)
    {
        if (!text.StartsWith("```", StringComparison.Ordinal))
        {
            return text;
        }

        var lines = text.Split('\n').Skip(1).ToList();
        if (lines.Count > 0 && lines[^1].TrimStart().StartsWith("```", StringComparison.Ordinal))
        {
            lines.RemoveAt(lines.Count - 1);
        }

        return string.Join('\n', lines).Trim();
    }

    private static string Str(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()!.Trim() : "";

    /// <summary>
    /// JSON Schemas of the answers (Ollama's structured outputs): the model can only write an object of that shape,
    /// so a small model no longer wraps it in sentences or drops a field. The parsing above still checks each value.
    /// </summary>
    internal static class Schemas
    {
        public const string Router = """
            {"type":"object","properties":{
              "tipo":{"type":"string","enum":["azione","locale","claude"]},
              "azione":{"type":"string","enum":["appunto","stato","cerca","oggi","modifiche",""]},
              "testo":{"type":"string"}},
             "required":["tipo","azione","testo"]}
            """;

        public const string Card = """
            {"type":"object","properties":{
              "titolo":{"type":"string"},"fatto_quando":{"type":"string"},"contesto":{"type":"string"},
              "dove":{"type":"string"},"dettagli":{"type":"string"},
              "tag":{"type":"array","items":{"type":"string"}},
              "priorita":{"type":"string","enum":["P1","P2","P3",""]},"stima":{"type":"string"}},
             "required":["titolo","fatto_quando","contesto","dove","dettagli","tag","priorita","stima"]}
            """;

        public const string Sort = """
            {"type":"object","properties":{
              "proposte":{"type":"array","items":{"type":"object","properties":{
                "n":{"type":"integer"},
                "colonna":{"type":"string","enum":["To-Do","Da valutare","In attesa","Rifiutare"]},
                "perche":{"type":"string"}},"required":["n","colonna","perche"]}}},
             "required":["proposte"]}
            """;
    }
}
