namespace Buddy.Core;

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
