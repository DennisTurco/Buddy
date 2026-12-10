using Avalonia.Controls;
using Avalonia.Interactivity;
using Buddy.Core.Vault;

namespace Buddy.App.Project;

/// <summary>
/// 🏠 Panoramica: its panels side by side or stacked, the vault's health (broken links, missing notes) and the
/// periodic checks to launch.
/// </summary>
public partial class ProjectWindow
{
    /// <summary>Below this width the Panoramica's pairs of panels go one under the other instead of side by side.</summary>
    private const double OverviewNarrow = 880;

    private void OnOverviewSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        var narrow = e.NewSize.Width < OverviewNarrow;
        StackPanels(OverviewTop, narrow);
        StackPanels(OverviewBottom, narrow);
    }

    /// <summary>A "3*,16,2*" grid of two panels: side by side, or (narrow) the second under the first.</summary>
    private static void StackPanels(Grid grid, bool narrow)
    {
        if (grid.Children.Count < 2 || (grid.RowDefinitions.Count > 1) == narrow)
        {
            return;
        }

        grid.ColumnDefinitions = narrow ? new ColumnDefinitions("*") : new ColumnDefinitions("3*,16,2*");
        grid.RowDefinitions = narrow ? new RowDefinitions("Auto,16,Auto") : new RowDefinitions("Auto");
        var second = grid.Children[1];
        Grid.SetColumn(second, narrow ? 0 : 2);
        Grid.SetRow(second, narrow ? 2 : 0);
    }

    // ---- Vault health -----------------------------------------------------------------------------------------

    private IReadOnlySet<string>? _elsewhere;

    private void RenderHealth(DateOnly today)
    {
        if (_board is null || _graph is null)
        {
            HealthPanel.IsVisible = false;
            return;
        }

        var checklists = TestNotes.ManualTests(_vault, _settings.TaskIdPattern);
        // The rest of the Obsidian vault is read once per window: links resolved there are not broken.
        _elsewhere ??= VaultHealth.TitlesElsewhere(_settings.ProjectPath);
        var all = VaultHealth.Check(_board, _graph, checklists, today, int.MaxValue, _elsewhere, _settings.ProjectPath, _settings.Mentor.StaleFactDays);
        HealthPanel.IsVisible = true;
        HealthList.ItemsSource = all.Take(8).ToList();
        HealthOk.IsVisible = all.Count == 0;
        HealthTitle.Label = all.Count == 0 ? "🩺 Salute del vault"
            : all.Count > 8 ? $"🩺 Salute del vault · {all.Count} cose da sistemare (le prime 8)"
            : $"🩺 Salute del vault · {all.Count} cos{(all.Count == 1 ? "a" : "e")} da sistemare";
    }

    /// <summary>"Crea la nota": an empty note with the linked name, next to the project's notes, then opened.</summary>
    private async void OnCreateMissingNoteClick(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is not HealthIssue { MissingTitle: { } title })
        {
            return;
        }

        var relative = title.Replace('\\', '/').Trim('/') + ".md";
        if (await WriteAsync(() => VaultWriter.CreateNote(FullPath(relative), Path.GetFileName(title))))
        {
            AfterEdit();
            OpenInNotesView(relative);
        }
    }

    /// <summary>"Collega a «X»": the broken link in its note now points at the existing note with a near-identical name.</summary>
    private async void OnRelinkClick(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is HealthIssue { MissingTitle: { } missing, Suggestion: { } suggestion, Target: { } note }
            && await WriteAsync(() => VaultWriter.ReplaceLink(FullPath(note), missing, suggestion)))
        {
            AfterEdit();
        }
    }

    // ---- Periodic checks --------------------------------------------------------------------------------------

    private void RenderChecks(DateOnly today)
    {
        var log = _vault.Notes.FirstOrDefault(n => n.Title.Equals(ProjectChecks.NoteTitle, StringComparison.OrdinalIgnoreCase));
        var checks = ProjectChecks.Status(log?.Content, _skills, today).Select(s => new PeriodicCheckView(s)).ToList();
        ChecksList.ItemsSource = checks;
        var due = checks.Count(c => c.IsDue);
        ChecksTitle.Label = due == 0 ? "🔁 Controlli periodici" : $"🔁 Controlli periodici · {due} da fare";
    }

    /// <summary>«Lancia»: the request (with the log line Claude adds at the end) in the chat, to review and send.</summary>
    private void OnLaunchCheckClick(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is PeriodicCheckView { CanRun: true } check)
        {
            AskRequested?.Invoke(ProjectChecks.Request(check.Status.Check, DateOnly.FromDateTime(DateTime.Today)));
        }
    }

    private void OnChecksTitleClick(object? sender, RoutedEventArgs e)
    {
        if (!OpenInNotesView(ProjectChecks.NoteTitle))
        {
            _ = Settings.Dialogs.ShowMessageAsync(this,
                "La nota «Controlli» non c'è ancora: la crea Claude al primo controllo lanciato da qui, con lo storico dei lanci.");
        }
    }

    private void OnHealthIssueClick(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is HealthIssue { Target: { } target })
        {
            OpenInNotesView(target);
        }
    }
}
