namespace Buddy.Core;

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
