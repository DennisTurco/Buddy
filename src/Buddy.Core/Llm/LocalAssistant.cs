using System.Runtime.CompilerServices;
using System.Text;
using Buddy.Core.Context;
using Microsoft.Extensions.Options;

namespace Buddy.Core.Llm;

/// <summary>
/// Quick answers from the local model, grounded only on the vault excerpt.
/// Keeps a short rolling history so follow-up questions work.
/// </summary>
public sealed class LocalAssistant(OllamaClient ollama, ContextBuilder contextBuilder, IOptions<BuddySettings> options,
    SemanticIndex? semantic = null)
{
    private const int MaxHistoryMessages = 8;

    /// <summary>Tokens kept free in the context window for the answer.</summary>
    private const int AnswerTokens = 700;

    public static string DefaultSystemPrompt => Prompts.PromptLibrary.Render("Local/assistant");

    private readonly List<LlmMessage> _history = [];

    public BuiltContext? LastContext { get; private set; }

    /// <summary>The configured prompt, or the default one with the personality chosen at first run.</summary>
    private string SystemPrompt =>
        (string.IsNullOrWhiteSpace(options.Value.Ollama.SystemPrompt)
            ? $"{DefaultSystemPrompt}\nTono: {Mentor.Personalities.Describe(options.Value.Mentor)}"
            : options.Value.Ollama.SystemPrompt)
        + Philosophy.Instruction
        + (options.Value.Assistant.QuickReplies ? "\n" + Chat.QuickReplies.Instruction : "");

    public async IAsyncEnumerable<string> AskAsync(
        string question,
        string? currentTaskId = null,
        string? attachment = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        // Notes, journal and past conversations about it, by words and by meaning (the meaning only once the index is
        // ready, so an answer never waits for it); the branch task's pieces come up first.
        var related = semantic is null ? [] : await RelatedAsync(semantic, question, currentTaskId, cancellationToken);
        LastContext = contextBuilder.Build(question, currentTaskId, attachment, related);

        var messages = new List<LlmMessage>
        {
            LlmMessage.System($"{SystemPrompt}\nCONTESTO:\n{LastContext.Text}"),
        };
        // The oldest exchanges go first when everything would not fit the context window (Ollama would cut the
        // system prompt instead, with the notes in it).
        var room = options.Value.Ollama.ContextTokens - AnswerTokens - TokenBudget.Tokens([messages[0], LlmMessage.User(question)]);
        var history = _history.ToList();
        while (history.Count >= 2 && TokenBudget.Tokens(history) > room)
        {
            history.RemoveRange(0, 2);
        }

        messages.AddRange(history);
        messages.Add(LlmMessage.User(question));

        var answer = new StringBuilder();
        await foreach (var delta in ollama.ChatAsync(messages, cancellationToken))
        {
            answer.Append(delta);
            yield return delta;
        }

        _history.Add(LlmMessage.User(question));
        _history.Add(LlmMessage.Assistant(answer.ToString()));
        if (_history.Count > MaxHistoryMessages)
        {
            _history.RemoveRange(0, _history.Count - MaxHistoryMessages);
        }
    }

    public void Reset() => _history.Clear();

    /// <summary>A question this short, after another one, is probably a follow-up ("e chi l'ha deciso?").</summary>
    internal const int FollowUpWords = 10;

    /// <summary>
    /// The pieces for the question. A short follow-up alone often has nothing to search for ("e quando?"): it is also
    /// searched together with the previous question, and the two lists merged, best first.
    /// </summary>
    private async Task<IReadOnlyList<SemanticHit>> RelatedAsync(SemanticIndex index, string question, string? taskId, CancellationToken cancellationToken)
    {
        const int max = 3;
        var hits = await index.SearchAsync(question, max, onlyIfReady: true, cancellationToken, taskId);
        if (FollowUpQuery(question, _history) is not { } combined)
        {
            return hits;
        }

        var more = await index.SearchAsync(combined, max, onlyIfReady: true, cancellationToken, taskId);
        return hits.Concat(more)
            .GroupBy(h => (h.Key, h.Heading, h.Text))
            .Select(g => g.MaxBy(h => h.Score)!)
            .OrderByDescending(h => h.Score)
            .Take(max)
            .ToList();
    }

    /// <summary>The previous question and this one, when this one is short enough to be a follow-up; null otherwise.</summary>
    internal static string? FollowUpQuery(string question, IReadOnlyList<LlmMessage> history)
    {
        if (question.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length > FollowUpWords)
        {
            return null;
        }

        return history.LastOrDefault(m => m.Role == "user") is { } previous ? $"{previous.Content} {question}" : null;
    }
}
