using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Buddy.Core.Vault;

namespace Buddy.App.Project;

/// <summary>"📄 Esporta lo stato": the project's state in a file (markdown or Word) to send, saved where the user picks.</summary>
public partial class ProjectWindow
{
    private async void OnExportStateClick(object? sender, RoutedEventArgs e)
    {
        if (_board is null)
        {
            return;
        }

        var today = DateOnly.FromDateTime(DateTime.Today);
        await SaveReportAsync("Esporta lo stato del progetto", "Stato", BoardReport.Build(_board, today, CardActivity.Update(_board, today)));
    }

    /// <summary>The status report for who you answer to: colour and trend, done, risks, decisions needed, help, next steps.</summary>
    private async Task ExportStatusReportAsync()
    {
        if (_board is null)
        {
            return;
        }

        var today = DateOnly.FromDateTime(DateTime.Today);
        IReadOnlyList<SaidEntry> commitments;
        try
        {
            commitments = _vault.IsAvailable ? Said.All(_vault, _settings.ProjectPath) : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            commitments = [];
        }

        var trend = HealthHistory.Record(_settings.ProjectPath, ProjectHealth.Level(_health), today);
        await SaveReportAsync("Report di stato per i responsabili", "Report",
            StatusReport.Build(_board, today, _health, trend, LoadRisks(), LoadPending(), commitments, Me));
    }

    /// <summary>Asks where (Word or markdown, Downloads first) and writes the report there, then shows the folder.</summary>
    private async Task SaveReportAsync(string title, string prefix, IReadOnlyList<BoardReport.Section> sections)
    {
        var today = DateOnly.FromDateTime(DateTime.Today);
        var project = ActiveProjectName ?? Path.GetFileName(_settings.ProjectPath.TrimEnd('/', '\\'));
        var downloads = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = title,
            SuggestedFileName = string.Concat($"{prefix} {project} {today:yyyy-MM-dd}".Split(Path.GetInvalidFileNameChars())),
            DefaultExtension = "docx",
            SuggestedStartLocation = Directory.Exists(downloads) ? await StorageProvider.TryGetFolderFromPathAsync(new Uri(downloads)) : null,
            FileTypeChoices =
            [
                new FilePickerFileType("Documento Word") { Patterns = ["*.docx"] },
                new FilePickerFileType("Markdown") { Patterns = ["*.md"] },
            ],
        });
        if (file is null || file.TryGetLocalPath() is not { } path)
        {
            return;
        }

        try
        {
            if (path.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
            {
                await File.WriteAllTextAsync(path, BoardReport.Markdown(project, today, sections));
            }
            else
            {
                BoardReport.Word(path, project, today, sections);
            }

            Shell.Open(Path.GetDirectoryName(path)!);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await Settings.Dialogs.ShowMessageAsync(this, $"Non riesco a salvare il file: {ex.Message}");
        }
    }
}
