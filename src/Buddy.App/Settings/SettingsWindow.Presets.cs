using Avalonia.Interactivity;
using Buddy.Core;

namespace Buddy.App.Settings;

/// <summary>
/// Settings presets: saving the current settings under a name, loading, renaming and deleting them.
/// </summary>
public partial class SettingsWindow
{
    private void RefreshPresetList()
    {
        PresetList.ItemsSource = null;
        PresetList.ItemsSource = _settings.Presets;
        PresetList.SelectedItem = _settings.Presets.FirstOrDefault(p => p.Name == _settings.ActivePreset);
    }

    private async void OnPresetSaveCurrentClick(object? sender, RoutedEventArgs e)
    {
        var suggested = string.IsNullOrWhiteSpace(_settings.ActivePreset) ? Path.GetFileName(_settings.ProjectPath) : _settings.ActivePreset;
        if (await Dialogs.AskAsync(this, "Nuovo preset", "Nome del progetto:", suggested) is not { } name)
        {
            return;
        }

        CollectProjectLists();
        var preset = ProjectPreset.From(_settings, name);
        var existing = _settings.Presets.FindIndex(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
        if (existing >= 0)
        {
            _settings.Presets[existing] = preset;
        }
        else
        {
            _settings.Presets.Add(preset);
        }

        _settings.ActivePreset = name;
        RefreshPresetList();
    }

    private void OnPresetLoadClick(object? sender, RoutedEventArgs e)
    {
        if (PresetList.SelectedItem is not ProjectPreset preset)
        {
            return;
        }

        CollectProjectLists(); // edits in the other tabs belong to the project being left
        _settings.SwitchTo(preset);
        RefreshBindings();
        LoadProjectLists();
        RefreshPresetList();
        ShowPresetHint($"Premi Salva: Buddy si riavvia su «{preset.Name}».");
    }

    private async void OnPresetNewClick(object? sender, RoutedEventArgs e)
    {
        if (await new NewProjectWindow(_settings).ShowAndWaitAsync(this) is not { } preset)
        {
            return;
        }

        CollectProjectLists();
        _settings.SwitchTo(preset);
        RefreshBindings();
        LoadProjectLists();
        RefreshPresetList();
        ShowPresetHint($"Progetto «{preset.Name}» creato. Controlla le altre schede e premi Salva: Buddy si riavvia su di lui.");
    }

    private void ShowPresetHint(string text)
    {
        PresetHint.Text = text;
        PresetHint.IsVisible = true;
    }

    private async void OnPresetRenameClick(object? sender, RoutedEventArgs e)
    {
        if (PresetList.SelectedItem is not ProjectPreset preset
            || await Dialogs.AskAsync(this, "Rinomina preset", "Nuovo nome:", preset.Name) is not { } name)
        {
            return;
        }

        if (_settings.ActivePreset == preset.Name)
        {
            _settings.ActivePreset = name;
        }

        preset.Name = name;
        RefreshPresetList();
    }

    private void OnPresetDeleteClick(object? sender, RoutedEventArgs e)
    {
        if (PresetList.SelectedItem is not ProjectPreset preset)
        {
            return;
        }

        _settings.Presets.Remove(preset);
        if (_settings.ActivePreset == preset.Name)
        {
            _settings.ActivePreset = "";
        }

        RefreshPresetList();
    }
}
