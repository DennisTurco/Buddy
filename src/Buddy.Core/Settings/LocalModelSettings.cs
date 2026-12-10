namespace Buddy.Core;

/// <summary>
/// What the local model (Ollama) does besides answering in the chat: each job can be switched off. They are short,
/// well-defined tasks with a JSON or plain-text answer, which a small model does well; anything that needs to read
/// the code stays with Claude.
/// </summary>
public sealed class LocalAiSettings
{
    /// <summary>Model for these jobs; empty = the chat's local model. A 7B one (qwen2.5:7b) is more reliable than a 3B.</summary>
    public string Model { get; set; } = "";

    /// <summary>Reads each message first: an action of the buddy, a question for the notes, or a job for Claude.</summary>
    public bool Router { get; set; } = true;

    /// <summary>In Claude mode too, a message that asks to note something is caught (always with a confirmation).</summary>
    public bool RouterInClaudeMode { get; set; } = true;

    /// <summary>"✨ Sistema" in the card form: pasted text (Jira, PDF) tidied up and split into the form's fields.</summary>
    public bool FormAssist { get; set; } = true;

    /// <summary>Saved conversations get a short title written by the local model.</summary>
    public bool ConversationTitles { get; set; } = true;

    /// <summary>"/suggerisci": where each appunto of To-do Appunti could go, proposed without moving anything.</summary>
    public bool SortSuggestions { get; set; } = true;

    /// <summary>/commit and /pr drafted by the local model when the changes are small ("/commit claude" to use Claude).</summary>
    public bool LocalDrafts { get; set; } = true;

    /// <summary>Largest prompt (characters, diff included) drafted locally; bigger ones go to Claude.</summary>
    public int LocalDraftMaxChars { get; set; } = 8000;

    /// <summary>A long attachment (log, stack trace) is condensed locally before it goes to Claude.</summary>
    public bool CondenseAttachments { get; set; } = true;

    /// <summary>Attachments longer than this (characters) are condensed.</summary>
    public int CondenseAboveChars { get; set; } = 8000;

    /// <summary>/cerca and the local answers also find notes by meaning (Ollama embeddings), not only by words.</summary>
    public bool SemanticSearch { get; set; } = true;

    /// <summary>Embedding model in Ollama (ollama pull nomic-embed-text).</summary>
    public string EmbeddingModel { get; set; } = "nomic-embed-text";

    /// <summary>Dictation cleaned up (punctuation, "ehm", repetitions) before it lands in the box or the appunti.</summary>
    public bool CleanDictation { get; set; } = true;
}

public sealed class OllamaSettings
{
    public string BaseUrl { get; set; } = "http://localhost:11434";
    public string Model { get; set; } = "llama3.2:3b";

    /// <summary>How long Ollama keeps the model in memory after a reply (Ollama duration syntax).</summary>
    public string KeepAlive { get; set; } = "30m";

    /// <summary>
    /// Context window of the local model (Ollama's num_ctx), the same for every request so the model is never reloaded.
    /// Longer prompts are cut by the buddy (oldest history first, long attachments in pieces) instead of by Ollama.
    /// More = more memory and a slower first token.
    /// </summary>
    public int ContextTokens { get; set; } = 8192;

    /// <summary>Personality and rules of the local model; empty uses the built-in prompt.</summary>
    public string SystemPrompt { get; set; } = "";
}
