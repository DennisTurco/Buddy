using Avalonia.Interactivity;

namespace Buddy.App.Settings;

/// <summary>
/// Tracker connections (Jira, Azure DevOps): testing the credentials typed in the window.
/// </summary>
public partial class SettingsWindow
{
    /// <summary>The token typed in the box, or the saved one when the box was left empty.</summary>
    private string? JiraTokenTyped => JiraTokenBox.Text?.Trim() is { Length: > 0 } typed ? typed : Buddy.Core.Tracker.JiraToken.Read(SettingsStore.Folder);

    private async void OnJiraTestClick(object? sender, RoutedEventArgs e)
    {
        if (!_settings.Jira.IsConfigured || JiraTokenTyped is not { } token)
        {
            JiraTestResult.Text = "Scrivi l'indirizzo di Jira e il token.";
            return;
        }

        JiraTestResult.Text = "Provo…";
        try
        {
            using var http = Buddy.Core.SharedHttp.Create(TimeSpan.FromSeconds(20));
            var issues = await new Buddy.Core.Tracker.JiraClient(http).AssignedAsync(_settings.Jira, token, _settings.JiraProject);
            JiraTestResult.Text = issues.Count == 0
                ? "✓ Collegato: nessuna card aperta assegnata a te."
                : $"✓ Collegato: {issues.Count} card aperte assegnate a te (es. {issues[0].Key} · {issues[0].Summary}).";
        }
        catch (Exception ex) when (ex is Buddy.Core.Tracker.JiraException or HttpRequestException or TaskCanceledException or UriFormatException or InvalidOperationException)
        {
            JiraTestResult.Text = $"✗ {ex.Message}";
        }
    }

    /// <summary>Work items and PRs read with the token typed (or saved), on the project from the settings or the git remote.</summary>
    private async void OnAzureTestClick(object? sender, RoutedEventArgs e)
    {
        var token = AzureTokenBox.Text?.Trim() is { Length: > 0 } typed ? typed : Buddy.Core.Tracker.AzureToken.Read(SettingsStore.Folder);
        var repo = new Buddy.Core.Repo.GitRepo(Microsoft.Extensions.Options.Options.Create(_settings), TimeProvider.System);
        var remote = repo.IsAvailable ? await repo.GetRemoteUrlAsync() : null;
        var project = Buddy.Core.Tracker.AzureProject.FromSettings(_settings.AzureDevOps, _settings.AzureProject)
                      ?? Buddy.Core.Tracker.AzureProject.FromRemote(remote);
        if (token is null || project is null)
        {
            AzureTestResult.Text = token is null ? "Scrivi il token (PAT)." : "Il repository non è su Azure Repos: scrivi organizzazione e progetto.";
            return;
        }

        AzureTestResult.Text = "Provo…";
        try
        {
            using var http = Buddy.Core.SharedHttp.Create(TimeSpan.FromSeconds(20));
            var items = await new Buddy.Core.Tracker.AzureDevOpsClient(http, token).AssignedAsync(project);
            AzureTestResult.Text = $"✓ Collegato a {project.Project}: {items.Count} work item aperti assegnati a te"
                                   + (items.Count > 0 ? $" (es. {items[0].Key} · {items[0].Summary})." : ".");
        }
        catch (Exception ex) when (ex is Buddy.Core.Tracker.TrackerException or HttpRequestException or TaskCanceledException or UriFormatException
                                       or InvalidOperationException or System.Text.Json.JsonException or KeyNotFoundException)
        {
            AzureTestResult.Text = $"✗ {ex.Message}";
        }
    }
}
