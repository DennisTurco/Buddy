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

    /// <summary>
    /// How the current project is looked at (<see cref="WorkModes"/>): "" everything, "strategy" or "execution".
    /// Switched from the project window; saved with the project.
    /// </summary>
    public string WorkMode { get; set; } = WorkModes.All;

    /// <summary>Hours a week you can give the current project: what the promised work is weighed against. Saved with the project.</summary>
    public double WeeklyHours { get; set; } = 30;

    /// <summary>The current project's own image (its logo), shown in the project window instead of the buddy; empty: the buddy. Saved with the project.</summary>
    public string ProjectIcon { get; set; } = "";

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

    /// <summary>Most tasks In corso before the column warns (several at once slow each one down); 0 = no limit.</summary>
    public int LimitInProgress { get; set; } = 2;

    /// <summary>Most items in Da controllare before the column warns (reviews piling up); 0 = no limit.</summary>
    public int LimitToReview { get; set; } = 3;

    /// <summary>Most tasks in Da fare before the column warns (time to sort or reject some); 0 = no limit.</summary>
    public int LimitTodo { get; set; }

    /// <summary>False until the first-run wizard (name, interests, personality, journal) has been completed.</summary>
    public bool FirstRunCompleted { get; set; }

    /// <summary>A copy installed from a release asks GitHub once a day whether a newer one is out (see <see cref="ReleaseCheck"/>).</summary>
    public bool CheckForUpdates { get; set; } = true;
}
