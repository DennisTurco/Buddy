namespace Buddy.Core;

/// <summary>
/// User-editable settings, bound from the "Buddy" section of appsettings.json and of the per-user
/// override file written by the settings window.
/// </summary>
public sealed class BuddySettings
{
    public const string SectionName = "Buddy";

    /// <summary>Vault folder of the active project (read-only for the buddy).</summary>
    public string ProjectPath { get; set; } = "";

    /// <summary>
    /// A folder of notes shared with other projects (e.g. the company's people, glossary and decisions, common to its
    /// products): searched with the vault and labelled "comune"; read-only for the buddy like the vault. Saved with the
    /// project, so each company's projects share their own folder. Empty: none.
    /// </summary>
    public string SharedNotesPath { get; set; } = "";

    /// <summary>Notes always added to the local model context, relative to <see cref="ProjectPath"/>.</summary>
    public List<string> AlwaysIncludedNotes { get; set; } = [];

    /// <summary>Regex that recognises task IDs inside a question (e.g. NUSR-1234, or T-001 for tasks without a tracker card).</summary>
    public string TaskIdPattern { get; set; } = @"\b[A-Z]{1,10}-\d+\b";

    /// <summary>Jira project key of the current project (e.g. ABC), used by "⬇ Importa"; empty: every card assigned to you.</summary>
    public string JiraProject { get; set; } = "";

    /// <summary>Azure DevOps project of the current project; empty: the one of the repository's git remote.</summary>
    public string AzureProject { get; set; } = "";

    /// <summary>
    /// Guided mode for the current project: Claude may not edit the code (only the notes) and teaches instead,
    /// /lavora becomes /guidami. Saved with the project.
    /// </summary>
    public bool GuidedMode { get; set; }

    /// <summary>The preferred behaviours switched away from the skills' own (key → on), see <see cref="Claude.Behaviors"/>.</summary>
    public Dictionary<string, bool> Behaviors { get; set; } = [];

    /// <summary>Other preferences for Claude, in your words: added to its instructions as they are.</summary>
    public string BehaviorNotes { get; set; } = "";

    /// <summary>
    /// Upper bound for the vault text passed to the local model. Keep it well below the model's context window
    /// (Ollama defaults to 4096 tokens and silently drops the overflow); prompt size also drives latency.
    /// </summary>
    public int MaxContextChars { get; set; } = 6_000;

    public OllamaSettings Ollama { get; set; } = new();

    /// <summary>The local model's jobs besides the chat (router, card form, titles, drafts, search…).</summary>
    public LocalAiSettings LocalAi { get; set; } = new();

    public ClaudeSettings Claude { get; set; } = new();

    public AppearanceSettings Appearance { get; set; } = new();

    public PetSettings Pet { get; set; } = new();

    public PhraseSettings Phrases { get; set; } = new();

    public RepoSettings Repo { get; set; } = new();

    public AssistantSettings Assistant { get; set; } = new();

    public MentorSettings Mentor { get; set; } = new();

    public VoiceSettings Voice { get; set; } = new();

    public JiraSettings Jira { get; set; } = new();

    public AzureDevOpsSettings AzureDevOps { get; set; } = new();

    /// <summary>Saved project setups; switching copies one into the fields above (see <see cref="ProjectPreset.ApplyTo"/>).</summary>
    public List<ProjectPreset> Presets { get; set; } = [];

    /// <summary>Name of the preset currently applied, for the menu check mark; empty when none.</summary>
    public string ActivePreset { get; set; } = "";

    /// <summary>
    /// Folder of a personal copy of the flow template, used instead of the one built into Buddy when a new project's
    /// vault is created. Empty: the built-in template.
    /// </summary>
    public string FlowTemplatePath { get; set; } = "";

    /// <summary>False until the first-run wizard (name, interests, personality, journal) has been completed.</summary>
    public bool FirstRunCompleted { get; set; }
}

/// <summary>Local speech-to-text with Whisper.</summary>
public sealed class VoiceSettings
{
    public bool Enabled { get; set; } = true;

    /// <summary>Whisper ggml model file; empty uses &lt;app data&gt;/Buddy/models/ggml-small.bin.</summary>
    public string ModelPath { get; set; } = "";

    public string Language { get; set; } = "it";

    /// <summary>Transcribe while speaking (the text appears in the box as you talk) instead of only at the end.</summary>
    public bool Live { get; set; } = true;
}

/// <summary>
/// The buddy as a mentor: daily check-in/out, breaks and focus, weekly retrospective, knowledge pills,
/// friendly chats and "how would you do it?" before delegating. What you answer is written by Claude into
/// <see cref="JournalPath"/> (diary, profile, pills log); the buddy itself never writes there.
/// </summary>
public sealed class MentorSettings
{
    public bool Enabled { get; set; } = true;

    /// <summary>How the buddy calls the user.</summary>
    public string UserName { get; set; } = "";

    /// <summary>The user's interests (music, films, chess...): topics of the off-topic chats that keep company.</summary>
    public List<string> Interests { get; set; } = [];

    /// <summary>Key of a built-in personality (see <see cref="Mentor.Personalities"/>) or "custom".</summary>
    public string Personality { get; set; } = "mentore";

    /// <summary>Description of the personality when <see cref="Personality"/> is "custom".</summary>
    public string CustomPersonality { get; set; } = "";

    /// <summary>Folder of the journal, profile and pills log (e.g. a "Personale/Buddy" folder of the vault).</summary>
    public string JournalPath { get; set; } = "";

    /// <summary>Working days, e.g. "Monday,Tuesday,Wednesday,Thursday,Friday".</summary>
    public string WorkDays { get; set; } = "Monday,Tuesday,Wednesday,Thursday,Friday";

    /// <summary>Morning check-in time (HH:mm); empty disables it. Proactive messages only come between check-in and check-out.</summary>
    public string CheckInTime { get; set; } = "09:00";

    /// <summary>End-of-day check-out time (HH:mm); empty disables it.</summary>
    public string CheckOutTime { get; set; } = "17:30";

    /// <summary>Suggest a break after this many minutes of continuous activity at the PC; 0 disables it.</summary>
    public int BreakAfterMinutes { get; set; } = 90;

    /// <summary>Default length of /focus.</summary>
    public int FocusMinutes { get; set; } = 50;

    /// <summary>Weekly retrospective day and time; empty time disables it.</summary>
    public string RetroDay { get; set; } = "Friday";
    public string RetroTime { get; set; } = "16:00";

    /// <summary>Knowledge pills, method tips and "explain it to me" questions per working day.</summary>
    public int PillsPerDay { get; set; } = 1;

    /// <summary>
    /// Spaced reviews per working day: a quick question on a pill given days ago (intervals 2, 7, 21, 60 days;
    /// a wrong answer brings it back after 2 days). Nothing is asked when no pill is due.
    /// </summary>
    public int ReviewsPerDay { get; set; } = 1;

    /// <summary>
    /// No mentor messages while you are in a call (microphone used by another app), in full screen or presenting,
    /// or with Windows "do not disturb" on: they wait until you are free.
    /// </summary>
    public bool QuietWhenBusy { get; set; } = true;

    /// <summary>
    /// Pills, reviews and friendly chats wait until the chat has been quiet this long (minutes): right after working
    /// with Claude or the local model you are still on the task. 0 = no wait. Check-in, check-out, retro and breaks
    /// are not held.
    /// </summary>
    public int QuietAfterChatMinutes { get; set; } = 20;

    /// <summary>
    /// Friendly questions per working day: growth (books, what you are learning), off-topic on your interests just
    /// for company, and questions to get to know you better.
    /// </summary>
    public int ChatsPerDay { get; set; } = 2;

    /// <summary>Before sending a task action to Claude, ask how you would approach it and have Claude review your idea.</summary>
    public bool AskApproachBeforeDelegating { get; set; } = true;

    /// <summary>
    /// Commands that delegate real work, for which the approach is asked (comma separated, e.g. "/lavora").
    /// Others, like /contesto or /analisi, go straight to Claude.
    /// </summary>
    public string ApproachCommands { get; set; } = "/lavora";

    /// <summary>True when <paramref name="action"/> (e.g. "/lavora NUSR-1 autonomo") starts with one of <see cref="ApproachCommands"/>.</summary>
    public bool AsksApproachFor(string action)
    {
        var command = action.Trim().Split(' ', 2)[0];
        return Enabled && AskApproachBeforeDelegating
            && ApproachCommands.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Any(c => command.Equals(c.StartsWith('/') ? c : "/" + c, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Topics the pills draw from (empty uses <see cref="DefaultTopics"/>); your profile adds more.
    /// No default list here: the configuration binder would append to it instead of replacing it.
    /// </summary>
    public List<string> Topics { get; set; } = [];

    public static IReadOnlyList<string> DefaultTopics { get; } =
    [
        "reti e protocolli", "database e SQL", "C# e .NET", "architettura del software", "sicurezza applicativa",
        "testing", "git", "frontend e Angular", "stime e pianificazione", "comunicazione nel team", "code review",
        "produttività e focus",
    ];

    /// <summary>Claude model for mentor messages (cheap and fast is fine).</summary>
    public string Model { get; set; } = "haiku";

    /// <summary>
    /// When a conversation is closed (or replaced by a new one), the mentor proposes what is worth remembering from it
    /// (decisions, context, ideas, open points, terms, facts learned): nothing is written without a click. /ricorda
    /// works anyway. When on, what was saved is also given to Claude at the start of each session.
    /// </summary>
    public bool RememberConversations { get; set; } = true;

    /// <summary>Days after which a fact the AI wrote (dated "_(call 2026-11-20)_") is listed as "da riconfermare"; 0 = never.</summary>
    public int StaleFactDays { get; set; } = 180;
}

/// <summary>
/// Everything that changes from one project to another: vault folder, repository, Claude's folders, task id
/// format, guideline docs, groups, commit/PR conventions and task buttons. Appearance and models stay global.
/// </summary>
public sealed class ProjectPreset
{
    public string Name { get; set; } = "";
    public string ProjectPath { get; set; } = "";

    /// <summary>The shared notes folder of this project; null in presets saved before it was per project (kept as is).</summary>
    public string? SharedNotesPath { get; set; }

    public List<string> AlwaysIncludedNotes { get; set; } = [];
    public string TaskIdPattern { get; set; } = "";
    public string ClaudeWorkingDirectory { get; set; } = "";
    public List<string> ClaudeAdditionalDirectories { get; set; } = [];
    public RepoSettings Repo { get; set; } = new();
    public List<string> TaskActions { get; set; } = [];

    /// <summary>Jira project key whose cards this project imports (empty: every card assigned to you).</summary>
    public string JiraProject { get; set; } = "";

    /// <summary>Azure DevOps project whose work items this project imports (empty: the one of the git remote).</summary>
    public string AzureProject { get; set; } = "";

    /// <summary>Guided mode: Claude teaches and does not edit this project's code.</summary>
    public bool GuidedMode { get; set; }

    public static ProjectPreset From(BuddySettings settings, string name) => new()
    {
        GuidedMode = settings.GuidedMode,
        JiraProject = settings.JiraProject,
        AzureProject = settings.AzureProject,
        Name = name,
        ProjectPath = settings.ProjectPath,
        SharedNotesPath = settings.SharedNotesPath,
        AlwaysIncludedNotes = [.. settings.AlwaysIncludedNotes],
        TaskIdPattern = settings.TaskIdPattern,
        ClaudeWorkingDirectory = settings.Claude.WorkingDirectory,
        ClaudeAdditionalDirectories = [.. settings.Claude.AdditionalDirectories],
        Repo = new RepoSettings
        {
            Path = settings.Repo.Path,
            KnowledgePaths = [.. settings.Repo.KnowledgePaths],
            Groups = [.. settings.Repo.Groups],
            CommitInstructions = settings.Repo.CommitInstructions,
            PullRequestInstructions = settings.Repo.PullRequestInstructions,
            PullRequestTemplatePattern = settings.Repo.PullRequestTemplatePattern,
        },
        TaskActions = [.. settings.Assistant.TaskActions],
    };

    public void ApplyTo(BuddySettings settings)
    {
        settings.ProjectPath = ProjectPath;
        if (SharedNotesPath is not null)
        {
            settings.SharedNotesPath = SharedNotesPath;
        }

        settings.AlwaysIncludedNotes = [.. AlwaysIncludedNotes];
        if (!string.IsNullOrWhiteSpace(TaskIdPattern))
        {
            settings.TaskIdPattern = TaskIdPattern;
        }

        settings.Claude.WorkingDirectory = ClaudeWorkingDirectory;
        settings.Claude.AdditionalDirectories = [.. ClaudeAdditionalDirectories];
        settings.Repo = new RepoSettings
        {
            Path = Repo.Path,
            KnowledgePaths = [.. Repo.KnowledgePaths],
            Groups = [.. Repo.Groups],
            CommitInstructions = Repo.CommitInstructions,
            PullRequestInstructions = Repo.PullRequestInstructions,
            PullRequestTemplatePattern = Repo.PullRequestTemplatePattern,
        };
        settings.Assistant.TaskActions = [.. TaskActions];
        settings.JiraProject = JiraProject;
        settings.AzureProject = AzureProject;
        settings.GuidedMode = GuidedMode;
        settings.ActivePreset = Name;
    }

    private static bool SharesParent(string shared, string vault)
    {
        if (string.IsNullOrWhiteSpace(shared) || string.IsNullOrWhiteSpace(vault))
        {
            return false;
        }

        static string? Parent(string path) => System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path).TrimEnd('/', '\\'));
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return Parent(shared) is { } a && Parent(vault) is { } b && string.Equals(a, b, comparison);
    }

    /// <summary>Notes of the flow template included in the local model's context when they exist in the vault.</summary>
    public static readonly string[] FlowNotes = ["Stato attuale.md", "To-Do.md", "Da controllare.md"];

    /// <summary>
    /// A new project: its own vault and repository, the conventions (ID format, commit and PR instructions) taken from
    /// the current settings, and the flow notes the vault has as always-included notes. The current shared notes are
    /// kept only when they sit next to the new vault (Shard/Comune for Shard/SupportTool): another company's are not.
    /// </summary>
    public static ProjectPreset New(string name, string vault, string repo, BuddySettings current) => new()
    {
        Name = name.Trim(),
        ProjectPath = vault,
        SharedNotesPath = SharesParent(current.SharedNotesPath, vault) ? current.SharedNotesPath : "",
        AlwaysIncludedNotes = FlowNotes.Where(n => File.Exists(System.IO.Path.Combine(vault, n))).ToList(),
        TaskIdPattern = current.TaskIdPattern,
        ClaudeWorkingDirectory = repo,
        Repo = new RepoSettings
        {
            Path = repo,
            CommitInstructions = current.Repo.CommitInstructions,
            PullRequestInstructions = current.Repo.PullRequestInstructions,
            PullRequestTemplatePattern = current.Repo.PullRequestTemplatePattern,
        },
    };
}

public static class ProjectSwitching
{
    /// <summary>
    /// Makes <paramref name="preset"/> the current project. The project being left is saved first into its own preset
    /// (created from the folder name when it had none), so switching back restores it as it was.
    /// </summary>
    public static void SwitchTo(this BuddySettings settings, ProjectPreset preset)
    {
        if (string.Equals(preset.Name, settings.ActivePreset, StringComparison.OrdinalIgnoreCase))
        {
            preset.ApplyTo(settings);
            return;
        }

        var leaving = settings.ActivePreset;
        if (string.IsNullOrWhiteSpace(leaving) && !string.IsNullOrWhiteSpace(settings.ProjectPath))
        {
            leaving = Path.GetFileName(settings.ProjectPath.TrimEnd('/', '\\'));
        }

        if (!string.IsNullOrWhiteSpace(leaving) && !string.Equals(leaving, preset.Name, StringComparison.OrdinalIgnoreCase))
        {
            var saved = ProjectPreset.From(settings, leaving);
            var index = settings.Presets.FindIndex(p => string.Equals(p.Name, leaving, StringComparison.OrdinalIgnoreCase));
            if (index >= 0)
            {
                settings.Presets[index] = saved;
            }
            else
            {
                settings.Presets.Add(saved);
            }
        }

        var existing = settings.Presets.FindIndex(p => string.Equals(p.Name, preset.Name, StringComparison.OrdinalIgnoreCase));
        if (existing >= 0)
        {
            settings.Presets[existing] = preset;
        }
        else
        {
            settings.Presets.Add(preset);
        }

        preset.ApplyTo(settings);
    }
}

/// <summary>The code repository the buddy watches (read-only: it never commits or changes files).</summary>
public sealed class RepoSettings
{
    /// <summary>Repository folder; empty uses <see cref="ClaudeSettings.WorkingDirectory"/>.</summary>
    public string Path { get; set; } = "";

    /// <summary>
    /// Files or folders (relative to the repo) searched to answer questions about conventions, e.g.
    /// "docs/guidelines", "AGENTS.md". Only markdown files are read.
    /// </summary>
    public List<string> KnowledgePaths { get; set; } = [];

    /// <summary>
    /// How /modifiche groups changed files: "Name=prefix1;prefix2" (path prefixes relative to the repo, first match wins).
    /// Files matching no group are shown under "Altro".
    /// </summary>
    public List<string> Groups { get; set; } = [];

    /// <summary>Instructions sent to Claude with the diff for /commit; describe the team's convention here.</summary>
    public string CommitInstructions { get; set; } =
        "Scrivi un messaggio di commit per queste modifiche. Prima riga: [ID] descrizione breve in italiano. " +
        "Poi, se serve, un elenco puntato dei cambiamenti principali.";

    /// <summary>Instructions sent to Claude with the diff and the PR template for /pr.</summary>
    public string PullRequestInstructions { get; set; } =
        "Scrivi titolo e descrizione della pull request per queste modifiche, compilando il template. " +
        "Titolo: [ID] descrizione in italiano.";

    /// <summary>File-name pattern of the PR template, searched under .github.</summary>
    public string PullRequestTemplatePattern { get; set; } = "*pull_request_template*";
}

public sealed class AssistantSettings
{
    /// <summary>The models propose 2–3 replies at the end of a message that asks something; shown as buttons.</summary>
    public bool QuickReplies { get; set; } = true;

    /// <summary>
    /// Buttons shown in the bubble when a task is known (from the question or the current branch); {id} is replaced
    /// with the task id. Each is sent to Claude, so skills like /lavora work.
    /// </summary>
    public List<string> TaskActions { get; set; } = [];

    /// <summary>
    /// Your request templates, "nome = testo" (e.g. "stack = Spiegami questo stack trace e la causa probabile: {testo}"):
    /// "/nome …" sends the text with {testo} replaced by what follows (or appended). Managed with /modelli.
    /// </summary>
    public List<string> Templates { get; set; } = [];

    /// <summary>Global shortcut that opens the bubble with the clipboard as attachment, e.g. "Ctrl+Alt+B". Empty disables it.</summary>
    public string Hotkey { get; set; } = "Ctrl+Alt+B";

    /// <summary>A Windows notification is shown when a Claude answer took longer than this and the bubble is not in focus.</summary>
    public int NotifyAfterSeconds { get; set; } = 20;

    /// <summary>Largest attachment text (characters) sent with a question; longer text is truncated.</summary>
    public int MaxAttachmentChars { get; set; } = 20_000;

    /// <summary>
    /// Commands switched off in the settings (e.g. "/pillola", "/lavora"): not suggested, and typing one only says that
    /// it is off. Covers the buddy's commands and Claude's skills alike.
    /// </summary>
    public List<string> DisabledCommands { get; set; } = [];

    public bool IsDisabled(string command) => DisabledCommands.Contains(command, StringComparer.OrdinalIgnoreCase);
}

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

public sealed class ClaudeSettings
{
    /// <summary>Claude Code CLI executable: claude.cmd (npm) or claude.exe on Windows, claude elsewhere.</summary>
    public string Executable { get; set; } = OperatingSystem.IsWindows() ? "claude.cmd" : "claude";

    /// <summary>Folder Claude Code runs in, so its CLAUDE.md, skills and settings apply.</summary>
    public string WorkingDirectory { get; set; } = "";

    /// <summary>Extra folders Claude may access (passed as --add-dir). The project vault folder is added automatically.</summary>
    public List<string> AdditionalDirectories { get; set; } = [];

    /// <summary>Optional model alias or id; empty uses the CLI default.</summary>
    public string Model { get; set; } = "";

    /// <summary>
    /// Picks the model per message: Haiku for short questions, Opus for the flow's task skills (/lavora, /analisi…),
    /// <see cref="Model"/> for the rest. The session is the same (resumed), only the model changes.
    /// </summary>
    public bool AutoModel { get; set; }

    /// <summary>Daily Claude spend (dollars) after which the buddy says so and offers a lighter model; 0 = no limit.</summary>
    public decimal DailyBudgetUsd { get; set; } = 5;

    /// <summary>Skills that get the strongest model when <see cref="AutoModel"/> is on; empty = /lavora, /analisi, /analisi-spike.</summary>
    public List<string> HeavyCommands { get; set; } = [];

    internal static readonly string[] DefaultHeavyCommands = ["/lavora", "/analisi", "/analisi-spike"];

    /// <summary>Stands for "no command" in <see cref="HeavyCommands"/>, since an empty list means the defaults.</summary>
    public const string NoHeavyCommand = "-";

    /// <summary>Files that must never be committed (e.g. local config), relative to the repo; /commit warns about them.</summary>
    public List<string> DoNotCommit { get; set; } = [];

    /// <summary>
    /// Tools Claude may use without asking (passed as --allowedTools), e.g. "Read", "Grep", "Bash(git status:*)".
    /// Everything else still goes through the permission prompt in the bubble.
    /// </summary>
    public List<string> AutoAllowTools { get; set; } = [];

    /// <summary>
    /// Claude Code's permission mode (--permission-mode): "default" asks for every tool not in
    /// <see cref="AutoAllowTools"/>; "acceptEdits" also lets it edit files without asking (commands still ask);
    /// "auto" lets Claude Code's classifier decide, asking only for risky actions; "bypassPermissions" never asks.
    /// </summary>
    public string PermissionMode { get; set; } = "default";

    /// <summary>
    /// The permission table: tools Claude may use without asking (allow, passed as --allowedTools) or may never use
    /// (deny, passed as --disallowedTools). A rule switched off stays in the table but is not passed.
    /// </summary>
    public List<ToolRule> ToolRules { get; set; } = [];

    /// <summary>What Claude may do without asking: the table's active allow rules, plus the older plain list.</summary>
    public IReadOnlyList<string> AllowedTools() =>
        Clean(AutoAllowTools.Concat(ToolRules.Where(r => r.Enabled && r.Allow).Select(r => r.Tool)));

    /// <summary>What Claude may never do: the table's active deny rules.</summary>
    public IReadOnlyList<string> DeniedTools() => Clean(ToolRules.Where(r => r.Enabled && !r.Allow).Select(r => r.Tool));

    /// <summary>The commands that get the strongest model when <see cref="AutoModel"/> is on.</summary>
    public IReadOnlyList<string> EffectiveHeavyCommands() => HeavyCommands.Count > 0 ? HeavyCommands : DefaultHeavyCommands;

    private static List<string> Clean(IEnumerable<string> tools) =>
        tools.Where(t => !string.IsNullOrWhiteSpace(t)).Select(t => t.Trim()).Distinct().ToList();

    /// <summary>
    /// Rules offered in the permission table, switched off until chosen: the read-only tools, and the blocks of the
    /// flow (no commit, push, merge or PR by Claude, see "Configurazione Claude" in the template).
    /// </summary>
    public static IReadOnlyList<ToolRule> SuggestedRules { get; } =
    [
        new() { Tool = "Read", Note = "leggere file" },
        new() { Tool = "Glob", Note = "cercare file per nome" },
        new() { Tool = "Grep", Note = "cercare testo nei file" },
        new() { Tool = "WebSearch", Note = "ricerche sul web" },
        new() { Tool = "WebFetch", Note = "leggere pagine web" },
        new() { Tool = "TodoWrite", Note = "tenere la lista dei passi" },
        new() { Tool = "Edit", Note = "modificare file" },
        new() { Tool = "Write", Note = "creare file" },
        new() { Tool = "Bash(git status:*)", Note = "vedere lo stato del repo" },
        new() { Tool = "Bash(git diff:*)", Note = "vedere le modifiche" },
        new() { Tool = "Bash(git log:*)", Note = "vedere la storia" },
        new() { Tool = "Bash(dotnet build:*)", Note = "compilare" },
        new() { Tool = "Bash(dotnet test:*)", Note = "eseguire i test" },
        new() { Tool = "Bash(git commit:*)", Allow = false, Note = "il commit lo fai tu" },
        new() { Tool = "Bash(git push:*)", Allow = false, Note = "il push lo fai tu" },
        new() { Tool = "Bash(git merge:*)", Allow = false, Note = "niente merge" },
        new() { Tool = "Bash(git rebase:*)", Allow = false, Note = "niente rebase" },
        new() { Tool = "Bash(git reset --hard:*)", Allow = false, Note = "non buttare via modifiche" },
        new() { Tool = "Bash(gh pr create:*)", Allow = false, Note = "la PR la apri tu" },
        new() { Tool = "Bash(gh pr merge:*)", Allow = false, Note = "niente merge di PR" },
        new() { Tool = "Bash(rm -rf:*)", Allow = false, Note = "niente cancellazioni ricorsive" },
    ];
}

/// <summary>One row of the permission table: a Claude Code tool rule (e.g. "Read", "Bash(git commit:*)").</summary>
public sealed class ToolRule
{
    /// <summary>The rule, in the --allowedTools syntax.</summary>
    public string Tool { get; set; } = "";

    /// <summary>True: Claude may use it without asking. False: Claude may never use it.</summary>
    public bool Allow { get; set; } = true;

    /// <summary>Off: kept in the table, not passed to Claude.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>What the rule is for, in your words.</summary>
    public string Note { get; set; } = "";
}

public sealed class AppearanceSettings
{
    /// <summary>The character's name, shown in the bubble header and the tooltip: Bruce, the greyhound, unless changed.</summary>
    public string Name { get; set; } = "Bruce";

    public string FontFamily { get; set; } = "Segoe UI";
    public double FontSize { get; set; } = 13;

    /// <summary>Zoom of the chat's messages (Ctrl+ / Ctrl- / Ctrl+0 in the bubble), 1 = as designed.</summary>
    public double ChatZoom { get; set; } = 1;

    public ThemeColors Theme { get; set; } = ThemeColors.Light();

    /// <summary>
    /// The app's icon (windows, tray, board header): "levriero", a greyhound's face drawn like an illustration,
    /// "moderno", the vector speech bubble, or "pixel", the face of the pixel-art character. The character on the desk
    /// is the same either way.
    /// </summary>
    public string Logo { get; set; } = "levriero";

    /// <summary>Colour sets saved by the user from Impostazioni → Aspetto, next to the built-in ones (<see cref="ThemeColors.BuiltIn"/>).</summary>
    public List<NamedTheme> CustomThemes { get; set; } = [];

    /// <summary>
    /// With the system in dark mode the windows use <see cref="DarkThemeName"/> instead of <see cref="Theme"/>, and switch
    /// back when it turns light again, while running. <see cref="Theme"/> stays the one chosen for the light mode.
    /// </summary>
    public bool FollowSystemTheme { get; set; }

    /// <summary>The theme (built-in or saved) used while the system is dark, with <see cref="FollowSystemTheme"/>.</summary>
    public string DarkThemeName { get; set; } = "Scuro";

    /// <summary>The colours to draw with: the dark theme when following a dark system, the chosen one otherwise.</summary>
    public ThemeColors Effective(bool systemIsDark)
    {
        if (!FollowSystemTheme || !systemIsDark)
        {
            return Theme;
        }

        return ThemeColors.BuiltIn.FirstOrDefault(t => string.Equals(t.Name, DarkThemeName, StringComparison.OrdinalIgnoreCase)).Create?.Invoke()
               ?? CustomThemes.FirstOrDefault(t => string.Equals(t.Name, DarkThemeName, StringComparison.OrdinalIgnoreCase))?.Colors
               ?? ThemeColors.Dark();
    }
}

/// <summary>A colour set with a name: a built-in theme or one saved by the user.</summary>
public sealed class NamedTheme
{
    public string Name { get; set; } = "";

    public ThemeColors Colors { get; set; } = new();
}

/// <summary>Bubble colours as #RRGGBB strings.</summary>
public sealed class ThemeColors
{
    public string Background { get; set; } = "";
    public string Border { get; set; } = "";
    public string Text { get; set; } = "";
    public string MutedText { get; set; } = "";
    public string UserBubble { get; set; } = "";
    public string LocalBubble { get; set; } = "";
    public string LocalAccent { get; set; } = "";
    public string ClaudeBubble { get; set; } = "";
    public string ClaudeAccent { get; set; } = "";
    public string Input { get; set; } = "";
    public string MentorBubble { get; set; } = "";
    public string MentorAccent { get; set; } = "";

    public static ThemeColors Light() => new()
    {
        Background = "#FFFDF7",
        Border = "#241F36",
        Text = "#241F36",
        MutedText = "#6B6680",
        UserBubble = "#E9E6F2",
        LocalBubble = "#E3F6EC",
        LocalAccent = "#7FD1AE",
        ClaudeBubble = "#EFE8FF",
        ClaudeAccent = "#B99BF5",
        Input = "#FFFFFF",
        MentorBubble = "#FFF4DC",
        MentorAccent = "#F2B544",
    };

    /// <summary>The six built-in themes, in the order they are offered.</summary>
    public static IReadOnlyList<(string Name, Func<ThemeColors> Create)> BuiltIn { get; } =
    [
        ("Chiaro", Light),
        ("Scuro", Dark),
        ("Notte blu", NightBlue),
        ("Foresta", Forest),
        ("Smeraldo", Emerald),
        ("Tramonto", Sunset),
    ];

    public ThemeColors Clone() => (ThemeColors)MemberwiseClone();

    /// <summary>Same colours, ignoring case and spaces: tells which theme the current colours come from.</summary>
    public bool SameAs(ThemeColors other) =>
        typeof(ThemeColors).GetProperties().Where(p => p.PropertyType == typeof(string))
            .All(p => string.Equals(((string?)p.GetValue(this))?.Trim(), ((string?)p.GetValue(other))?.Trim(), StringComparison.OrdinalIgnoreCase));

    public static ThemeColors NightBlue() => new()
    {
        Background = "#141B2D",
        Border = "#6B7A99",
        Text = "#E6ECF7",
        MutedText = "#97A3BA",
        UserBubble = "#26324D",
        LocalBubble = "#173A36",
        LocalAccent = "#5ED3B8",
        ClaudeBubble = "#2B2E5C",
        ClaudeAccent = "#8EA8FF",
        Input = "#1C2540",
        MentorBubble = "#3A3220",
        MentorAccent = "#F2C14E",
    };

    public static ThemeColors Forest() => new()
    {
        Background = "#18221C",
        Border = "#7E9A86",
        Text = "#E7F0E9",
        MutedText = "#9DB3A3",
        UserBubble = "#2A3A30",
        LocalBubble = "#1E3F2E",
        LocalAccent = "#86D6A0",
        ClaudeBubble = "#33304A",
        ClaudeAccent = "#C3A6F2",
        Input = "#202C25",
        MentorBubble = "#3B3520",
        MentorAccent = "#E8C15A",
    };

    /// <summary>
    /// Green through and through, and dark: a forest-green paper (not black), brighter greens for the bubbles and the
    /// text box, green borders and secondary text, a vivid emerald-lime accent (buttons, links, focus), lime for the
    /// local model and a green-gold for the mentor. Foresta is the quiet grey-green one, with violet.
    /// </summary>
    public static ThemeColors Emerald() => new()
    {
        Background = "#123A28",
        Border = "#7CC79C",
        Text = "#F0FFF5",
        MutedText = "#A9DABD",
        UserBubble = "#1D5A3D",
        LocalBubble = "#235C2C",
        LocalAccent = "#B5E655",
        ClaudeBubble = "#175843",
        ClaudeAccent = "#4ADE80",
        Input = "#18493A",
        MentorBubble = "#47481C",
        MentorAccent = "#E3D55A",
    };

    public static ThemeColors Sunset() => new()
    {
        Background = "#FFF6EE",
        Border = "#3A2A2A",
        Text = "#3A2A2A",
        MutedText = "#7A5F57",
        UserBubble = "#F5E3D8",
        LocalBubble = "#E4F4E6",
        LocalAccent = "#6CC28C",
        ClaudeBubble = "#F7E4F0",
        ClaudeAccent = "#D98BB8",
        Input = "#FFFFFF",
        MentorBubble = "#FFEBC7",
        MentorAccent = "#F0A33A",
    };

    public static ThemeColors Dark() => new()
    {
        Background = "#1F1C2C",
        Border = "#8A84A3",
        Text = "#ECE9F5",
        MutedText = "#A29DB8",
        UserBubble = "#3A3550",
        LocalBubble = "#1F3B31",
        LocalAccent = "#7FD1AE",
        ClaudeBubble = "#352B52",
        ClaudeAccent = "#B99BF5",
        Input = "#2A2639",
        MentorBubble = "#3D3320",
        MentorAccent = "#F2B544",
    };
}

/// <summary>
/// Jira: the cards assigned to you, imported into To-Do from the board ("⬇ Jira"). The API token is not here but in
/// its own file readable only by you (see Tracker.JiraToken).
/// </summary>
public sealed class JiraSettings
{
    /// <summary>The Jira site, e.g. https://azienda.atlassian.net (Cloud) or the address of Jira Server/Data Center.</summary>
    public string BaseUrl { get; set; } = "";

    /// <summary>The Atlassian account's email, for Jira Cloud. Empty on Server/Data Center, where the token is a personal access token.</summary>
    public string Email { get; set; } = "";

    /// <summary>Your own JQL instead of "assigned to me and not done" (the project filter is not added then).</summary>
    public string Jql { get; set; } = "";

    public bool IsConfigured => BaseUrl.Trim().Length > 0;
}

/// <summary>
/// Azure DevOps: work items assigned to you ("⬇ Importa") and your pull requests with their CI. Organization and project
/// come from the repository's git remote when it is on Azure Repos; these fields are for boards used with a repository
/// elsewhere. The token (PAT) is in its own private file (see Tracker.AzureToken).
/// </summary>
public sealed class AzureDevOpsSettings
{
    /// <summary>https://dev.azure.com/organizzazione, or just the organization's name.</summary>
    public string Organization { get; set; } = "";
}

public sealed class PetSettings
{
    /// <summary>Size of the character on screen, in pixels.</summary>
    public double DisplaySize { get; set; } = 96;

    /// <summary>Milliseconds per animation frame.</summary>
    public int FrameMilliseconds { get; set; } = 220;

    public bool AlwaysOnTop { get; set; } = true;

    public bool StartWithWindows { get; set; }

    /// <summary>Reopen where it was left instead of the bottom-right corner.</summary>
    public bool RememberPosition { get; set; } = true;

    /// <summary>Now and then the pet strolls left or right along the screen (only when idle and the chat is closed).</summary>
    public bool Walk { get; set; } = true;

    /// <summary>Walking speed in pixels per second.</summary>
    public double WalkSpeed { get; set; } = 40;

    /// <summary>Average pause between two walks, in seconds.</summary>
    public int WalkPauseSeconds { get; set; } = 20;

    /// <summary>
    /// The built-in character: "bruce", a fawn greyhound in pixel art, 48 px with fine details (his collar takes the chat
    /// mode's colour); "bruce32", the same in classic 32 px; or "slime", the round character of the first versions
    /// (coloured with <see cref="LocalColor"/> / <see cref="ClaudeColor"/>).
    /// A <see cref="SpriteFolder"/> overrides either.
    /// </summary>
    public string Character { get; set; } = "bruce";

    /// <summary>Body colours of the slime character, per chat mode.</summary>
    public string LocalColor { get; set; } = "#7FD1AE";
    public string ClaudeColor { get; set; } = "#B99BF5";

    /// <summary>
    /// Optional folder with custom pixel art: one PNG per state (idle, think, work, alert, error), each a horizontal
    /// strip of square frames; "claude-&lt;state&gt;.png" overrides it in Claude mode. Missing files use the built-in art.
    /// </summary>
    public string SpriteFolder { get; set; } = "";
}

public sealed class PhraseSettings
{
    /// <summary>Shown once when the app starts; empty for none.</summary>
    public string Greeting { get; set; } = "Ciao! Chiedimi qualcosa sul progetto, o scrivi /c per passare a Claude.";
    public string SwitchedToClaude { get; set; } = "Ora parli con Claude.";
    public string SwitchedToLocal { get; set; } = "Ora parli con il modello locale.";
    public string NewConversation { get; set; } = "Nuova conversazione.";
    public string ClaudeBusy { get; set; } = "Claude sta ancora rispondendo: aspetta o scrivi /stop.";
}
