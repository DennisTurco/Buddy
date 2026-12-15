namespace Buddy.Core;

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

    /// <summary>Strategy, execution or everything (<see cref="WorkModes"/>).</summary>
    public string WorkMode { get; set; } = WorkModes.All;

    /// <summary>Hours a week given to this project (<see cref="BuddySettings.WeeklyHours"/>); 0 in presets saved before it existed.</summary>
    public double WeeklyHours { get; set; }

    /// <summary>The project's own image (<see cref="BuddySettings.ProjectIcon"/>); empty: the buddy.</summary>
    public string ProjectIcon { get; set; } = "";

    public static ProjectPreset From(BuddySettings settings, string name) => new()
    {
        GuidedMode = settings.GuidedMode,
        WorkMode = settings.WorkMode,
        WeeklyHours = settings.WeeklyHours,
        ProjectIcon = settings.ProjectIcon,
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
        settings.WorkMode = WorkMode;
        settings.WeeklyHours = WeeklyHours > 0 ? WeeklyHours : 30;
        settings.ProjectIcon = ProjectIcon;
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
