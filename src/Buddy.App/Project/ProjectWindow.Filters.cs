using Avalonia.Controls;
using Avalonia.Interactivity;
using Buddy.Core.Vault;

namespace Buddy.App.Project;

/// <summary>
/// Saved filters of the Bacheca: a search with its shorthands ("#bug p1", "@Gino") kept under a name, one click to
/// apply it again. Kept per project in Buddy's data folder (<c>board-filters.json</c>), not in the vault.
/// </summary>
public partial class ProjectWindow
{
    private const string FiltersFile = "board-filters.json";

    /// <summary>A saved filter: its name on the chip and what goes in the filter box.</summary>
    public sealed record SavedFilter(string Name, string Query);

    private List<SavedFilter> SavedFilters() =>
        DataFile.Load<Dictionary<string, List<SavedFilter>>>(FiltersFile).GetValueOrDefault(_settings.ProjectPath) ?? [];

    private void SaveFilters(List<SavedFilter> filters)
    {
        var all = DataFile.Load<Dictionary<string, List<SavedFilter>>>(FiltersFile);
        all[_settings.ProjectPath] = filters;
        DataFile.Save(FiltersFile, all);
    }

    /// <summary>The chips of the saved filters (lit when the box holds one) and "Salva filtro" while a new one is typed.</summary>
    private void RenderSavedFilters()
    {
        var query = Filter.Text?.Trim() ?? "";
        var saved = SavedFilters();
        SavedFilterBar.ItemsSource = saved.Select(f => new TagOption(f.Name, (Avalonia.Media.IBrush)Resources["Muted"]!,
            string.Equals(f.Query, query, StringComparison.OrdinalIgnoreCase))).ToList();
        SaveFilterButton.IsVisible = query.Length > 0 && !saved.Any(f => string.Equals(f.Query, query, StringComparison.OrdinalIgnoreCase));
    }

    private void OnSavedFilterClick(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is TagOption { Name: var name } chip
            && SavedFilters().FirstOrDefault(f => f.Name == name) is { } filter)
        {
            Filter.Text = chip.IsSelected ? "" : filter.Query; // the lit one again: back to every card
        }
    }

    private async void OnSaveFilterClick(object? sender, RoutedEventArgs e)
    {
        var query = Filter.Text?.Trim() ?? "";
        if (query.Length == 0)
        {
            return;
        }

        var name = await Settings.Dialogs.AskAsync(this, "Salva filtro", $"Un nome per «{query}» (es. Bug urgenti, Di Gino):", query);
        if (string.IsNullOrWhiteSpace(name))
        {
            return;
        }

        var filters = SavedFilters().Where(f => f.Name != name.Trim()).Append(new SavedFilter(name.Trim(), query)).ToList();
        SaveFilters(filters);
        RenderSavedFilters();
    }

    /// <summary>Right click on a saved filter: removed (it is only a shortcut, nothing in the vault).</summary>
    private void OnSavedFilterRemove(object? sender, RoutedEventArgs e)
    {
        if ((sender as MenuItem)?.DataContext is TagOption { Name: var name })
        {
            SaveFilters(SavedFilters().Where(f => f.Name != name).ToList());
            RenderSavedFilters();
        }
    }
}
