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
        var project = ActiveProjectName ?? Path.GetFileName(_settings.ProjectPath.TrimEnd('/', '\\'));
        var sections = BoardReport.Build(_board, today, CardActivity.Update(_board, today));
        var downloads = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Esporta lo stato del progetto",
            SuggestedFileName = string.Concat($"Stato {project} {today:yyyy-MM-dd}".Split(Path.GetInvalidFileNameChars())),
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
