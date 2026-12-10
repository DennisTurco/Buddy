using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Buddy.App.Pet;
using Buddy.Core;
using Buddy.Core.Llm;
using Buddy.Core.Mentor;

namespace Buddy.App.Settings;

/// <summary>
/// Edits a copy of the settings; "Salva e riavvia" writes the user's appsettings.json and restarts the app,
/// which is simpler and more reliable than re-wiring every component live.
/// </summary>
public partial class SettingsWindow : Window
{
    private static readonly (string Key, string Label, string Hint)[] PermissionModes =
    [
        ("default", "Chiedi (tranne gli strumenti qui sotto)",
            "Ogni modifica, comando o strumento non elencato sotto passa dalla richiesta nella nuvoletta."),
        ("acceptEdits", "Modifiche ai file senza chiedere",
            "Claude crea e modifica file da solo; per i comandi (Bash) e gli strumenti non elencati chiede ancora."),
        ("auto", "Automatica (chiede solo per le azioni rischiose)",
            "Claude Code valuta ogni azione da solo e chiede solo quelle rischiose (cancellazioni, push, comandi distruttivi). Serve una versione recente di Claude Code e un piano che la preveda."),
        ("bypassPermissions", "Non chiedere mai",
            "Claude fa tutto senza chiedere, comandi compresi (anche cancellare file o fare push). Usala solo se ti fidi delle richieste che gli fai; le regole \"deny\" delle impostazioni di Claude Code valgono comunque."),
    ];

    private static readonly (string Label, DayOfWeek Day)[] RetroDays =
    [
        ("Lunedì", DayOfWeek.Monday), ("Martedì", DayOfWeek.Tuesday), ("Mercoledì", DayOfWeek.Wednesday),
        ("Giovedì", DayOfWeek.Thursday), ("Venerdì", DayOfWeek.Friday),
    ];

    private readonly BuddySettings _settings;
    private readonly OllamaClient _ollama;
    private readonly List<Personality> _personalities;
    private bool _saved;

    /// <summary>For the XAML previewer (see <see cref="DesignData"/>).</summary>
    public SettingsWindow() : this(DesignData.Settings.Value, DesignData.Ollama)
    {
    }

    /// <param name="commands">The buddy's commands, for the command table (none: the table shows only the skills).</param>
    public SettingsWindow(BuddySettings current, OllamaClient ollama, IReadOnlyList<Buddy.Core.Chat.ChatCommand>? commands = null)
    {
        InitializeComponent();
        Appearance.Form(this, current.Appearance);
        _settings = SettingsStore.Clone(current);
        _ollama = ollama;
        DataContext = _settings;

        FontCombo.ItemsSource = FontManager.Current.SystemFonts.Select(f => f.Name).Distinct().Order().ToList();
        (string.Equals(_settings.Pet.Character, "slime", StringComparison.OrdinalIgnoreCase) ? CharacterSlime
            : string.Equals(_settings.Pet.Character, "bruce32", StringComparison.OrdinalIgnoreCase) ? CharacterBruceClassic
            : CharacterBruce).IsChecked = true;
        (Logo.UsesPixelArt(_settings.Appearance) ? LogoPixel
            : string.Equals(_settings.Appearance.Logo, Logo.Greyhound, StringComparison.OrdinalIgnoreCase) ? LogoGreyhound
            : LogoModern).IsChecked = true;
        DarkThemeCombo.ItemsSource = Buddy.Core.ThemeColors.BuiltIn.Select(t => t.Name)
            .Concat(_settings.Appearance.CustomThemes.Select(t => t.Name)).Distinct().ToList();
        BuildThemeRows();
        BuildThemePresets();
        BuildPetColorRows();
        if (Buddy.Core.Tracker.JiraToken.Read(SettingsStore.Folder) is not null)
        {
            JiraTokenBox.PlaceholderText = "Token salvato: lascia vuoto per tenerlo, o scrivine uno nuovo";
        }

        if (Buddy.Core.Tracker.AzureToken.Read(SettingsStore.Folder) is not null)
        {
            AzureTokenBox.PlaceholderText = "Token salvato: lascia vuoto per tenerlo, o scrivine uno nuovo";
        }


        SystemPrompt.Text = string.IsNullOrWhiteSpace(_settings.Ollama.SystemPrompt) ? LocalAssistant.DefaultSystemPrompt : _settings.Ollama.SystemPrompt;

        PermissionModeCombo.ItemsSource = PermissionModes.Select(m => m.Label).ToList();
        PermissionModeCombo.SelectionChanged += (_, _) =>
            PermissionModeHint.Text = PermissionModeCombo.SelectedIndex >= 0 ? PermissionModes[PermissionModeCombo.SelectedIndex].Hint : "";
        PermissionModeCombo.SelectedIndex = Math.Max(0, Array.FindIndex(PermissionModes, m => m.Key == _settings.Claude.PermissionMode));

        BuildRuleTable();
        BuildDirectoryTable();
        BuildCommandTable(commands ?? []);
        BuildRecommendedSkills();
        BuildBehaviorTable();
        ShowTemplateStatus();

        LoadProjectLists();
        RefreshPresetList();
        Topics.Text = string.Join(Environment.NewLine, _settings.Mentor.Topics);
        DoNotCommit.Text = string.Join(Environment.NewLine, _settings.Claude.DoNotCommit);
        Interests.Text = string.Join(", ", _settings.Mentor.Interests);

        _personalities = Personalities.All.Append(new Personality(Personalities.Custom, "Personalizzata", "")).ToList();
        PersonalityCombo.ItemsSource = _personalities;
        PersonalityCombo.SelectedItem = _personalities.FirstOrDefault(p => p.Key == _settings.Mentor.Personality) ?? _personalities[0];

        RetroDayCombo.ItemsSource = RetroDays.Select(d => d.Label).ToList();
        RetroDayCombo.SelectedIndex = Math.Max(0, Array.FindIndex(RetroDays, d => d.Day.ToString() == _settings.Mentor.RetroDay));

        Opened += async (_, _) => await RefreshModelsAsync();
    }

    /// <summary>Shows the window and completes with true once the settings were saved (false if cancelled).</summary>
    public Task<bool> ShowAndWaitAsync()
    {
        var closed = new TaskCompletionSource<bool>();
        Closed += (_, _) => closed.TrySetResult(_saved);
        Show();
        Activate();
        return closed.Task;
    }

    /// <summary>Fills the project text boxes that are edited as one item per line.</summary>
    private void LoadProjectLists()
    {
        AlwaysIncludedNotes.Text = string.Join(Environment.NewLine, _settings.AlwaysIncludedNotes);
        TaskActions.Text = string.Join(Environment.NewLine, _settings.Assistant.TaskActions);
        KnowledgePaths.Text = string.Join(Environment.NewLine, _settings.Repo.KnowledgePaths);
        Groups.Text = string.Join(Environment.NewLine, _settings.Repo.Groups);
    }

    /// <summary>Copies the one-item-per-line text boxes back into the settings.</summary>
    private void CollectProjectLists()
    {
        _settings.AlwaysIncludedNotes = Lines(AlwaysIncludedNotes.Text);
        _settings.Assistant.TaskActions = Lines(TaskActions.Text);
        _settings.Repo.KnowledgePaths = Lines(KnowledgePaths.Text);
        _settings.Repo.Groups = Lines(Groups.Text);
    }

    /// <summary>
    /// "Esporta backup…": the data folder and the journal in a zip, where the user chooses (Downloads by default), or
    /// locked with a password (.buddybackup) when one is given. Uses the journal set here (also before saving); the
    /// tokens and the Whisper models stay out.
    /// </summary>
    private async void OnBackupClick(object? sender, RoutedEventArgs e)
    {
        var secret = await Dialogs.FormAsync(this, "Backup di Buddy",
            new Dialogs.Field("Password (vuota: zip normale). Il backup contiene diario e note sui colleghi: con una password nessuno li legge, ma se la perdi non si recupera.", Prepare: Hide),
            new Dialogs.Field("Ripeti la password", Prepare: Hide));
        if (secret is null)
        {
            return;
        }

        if (secret[0] != secret[1])
        {
            BackupResult.Text = "Le due password non coincidono.";
            return;
        }

        var password = secret[0];
        var locked = password.Length > 0;
        var downloads = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        var name = Buddy.Core.Backup.FileName(DateTime.Now);
        var file = await StorageProvider.SaveFilePickerAsync(new Avalonia.Platform.Storage.FilePickerSaveOptions
        {
            Title = "Salva il backup di Buddy",
            SuggestedFileName = locked ? Path.ChangeExtension(name, BackupCrypto.Extension) : name,
            DefaultExtension = locked ? BackupCrypto.Extension.TrimStart('.') : "zip",
            SuggestedStartLocation = Directory.Exists(downloads) ? await StorageProvider.TryGetFolderFromPathAsync(new Uri(downloads)) : null,
            FileTypeChoices = [locked
                ? new Avalonia.Platform.Storage.FilePickerFileType("Backup protetto") { Patterns = ["*" + BackupCrypto.Extension] }
                : new Avalonia.Platform.Storage.FilePickerFileType("Archivio zip") { Patterns = ["*.zip"] }],
        });
        if (file is null || Avalonia.Platform.Storage.StorageProviderExtensions.TryGetLocalPath(file) is not { } path)
        {
            return;
        }

        BackupButton.IsEnabled = false;
        BackupResult.Text = locked ? "Preparo e cifro il backup…" : "Preparo il backup…";
        try
        {
            var journal = _settings.Mentor.JournalPath;
            var result = await Task.Run(() =>
            {
                if (!locked)
                {
                    return Buddy.Core.Backup.Create(SettingsStore.Folder, journal, path);
                }

                var zip = Path.Combine(Path.GetTempPath(), $"buddy-backup-{Guid.NewGuid():N}.zip");
                try
                {
                    var made = Buddy.Core.Backup.Create(SettingsStore.Folder, journal, zip);
                    BackupCrypto.Encrypt(zip, path, password);
                    return made;
                }
                finally
                {
                    File.Delete(zip);
                }
            });
            BackupResult.Text = $"✓ {result.Files} file, {result.Bytes / 1024.0 / 1024.0:0.#} MB{(locked ? ", con password" : "")}";
            ToolTip.SetTip(BackupResult, path);
            Shell.Open(Path.GetDirectoryName(path)!);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            BackupResult.Text = $"Non riesco a scrivere il backup: {ex.Message}";
        }
        finally
        {
            BackupButton.IsEnabled = true;
        }
    }

    private static void Hide(TextBox box) => box.PasswordChar = '•';

    /// <summary>
    /// "Ripristina…": a backup made here (zip or with password) replaces the data and the journal at the next start;
    /// the buddy restarts at once, and keeps a zip of the data it had before.
    /// </summary>
    private async void OnRestoreClick(object? sender, RoutedEventArgs e)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new Avalonia.Platform.Storage.FilePickerOpenOptions
        {
            Title = "Scegli il backup di Buddy",
            FileTypeFilter = [new Avalonia.Platform.Storage.FilePickerFileType("Backup di Buddy") { Patterns = ["*.zip", "*" + BackupCrypto.Extension] }],
        });
        if (files.Count == 0 || Avalonia.Platform.Storage.StorageProviderExtensions.TryGetLocalPath(files[0]) is not { } path)
        {
            return;
        }

        string? password = null;
        if (BackupCrypto.IsEncrypted(path))
        {
            password = (await Dialogs.FormAsync(this, "Backup protetto", new Dialogs.Field("Password del backup", Required: true, Prepare: Hide)))?[0];
            if (password is null)
            {
                return;
            }
        }

        if (!await Dialogs.ConfirmAsync(this, "Il backup sostituisce impostazioni, conversazioni, memoria e diario con quelli salvati. "
                                              + "I dati di adesso restano in uno zip nella cartella dati. Buddy si riavvia: le modifiche non salvate in questa finestra si perdono.",
                "Ripristina e riavvia"))
        {
            return;
        }

        try
        {
            var count = await Task.Run(() => Buddy.Core.Backup.StageRestore(path, password, SettingsStore.Folder));
            BackupResult.Text = $"✓ {count} file pronti: riavvio…";
            _saved = true; // the app restarts, and the restore is applied before anything reads the data
            Close();
        }
        catch (System.Security.Cryptography.CryptographicException)
        {
            BackupResult.Text = "Password sbagliata, o file rovinato.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            BackupResult.Text = $"Non riesco a leggere il backup: {ex.Message}";
        }
    }

    /// <summary>The router's learned corrections removed (routes.jsonl); the built-in examples stay. Applies after the restart.</summary>
    private void OnForgetRoutesClick(object? sender, RoutedEventArgs e)
    {
        var file = Path.Combine(SettingsStore.Folder, "routes.jsonl");
        try
        {
            File.Delete(file);
            LocalModelsResult.Text = "Correzioni dimenticate: valgono dal prossimo avvio.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LocalModelsResult.Text = $"Non riesco a cancellarle: {ex.Message}";
        }
    }

    private async void OnRefreshModelsClick(object? sender, RoutedEventArgs e) => await RefreshModelsAsync();

    private async Task RefreshModelsAsync()
    {
        var current = _settings.Ollama.Model;
        var models = await _ollama.ListModelsAsync(_settings.Ollama.BaseUrl);
        OllamaModels.ItemsSource = models;
        OllamaModels.Text = current;
        ToolTip.SetTip(OllamaModels, models.Count == 0 ? "Ollama non raggiungibile a questo indirizzo" : null);
    }

    private async void OnBrowseProjectClick(object? sender, RoutedEventArgs e) =>
        await BrowseFolderAsync(_settings.ProjectPath, path => _settings.ProjectPath = path);

    private async void OnBrowseSharedNotesClick(object? sender, RoutedEventArgs e) =>
        await BrowseFolderAsync(_settings.SharedNotesPath, path => _settings.SharedNotesPath = path);

    private async void OnBrowseClaudeDirClick(object? sender, RoutedEventArgs e) =>
        await BrowseFolderAsync(_settings.Claude.WorkingDirectory, path => _settings.Claude.WorkingDirectory = path);

    /// <summary>Saves everything with the first-run flag cleared: after the restart the wizard opens again.</summary>
    private void OnRedoFirstRunClick(object? sender, RoutedEventArgs e)
    {
        _settings.FirstRunCompleted = false;
        OnSaveClick(sender, e);
    }

    private async void OnBrowseJournalClick(object? sender, RoutedEventArgs e) =>
        await BrowseFolderAsync(_settings.Mentor.JournalPath, path => _settings.Mentor.JournalPath = path);

    private async void OnBrowseWhisperClick(object? sender, RoutedEventArgs e)
    {
        if (await Dialogs.PickFileAsync(this, _settings.Voice.ModelPath, "Modelli Whisper", "*.bin") is { } path)
        {
            _settings.Voice.ModelPath = path;
            RefreshBindings();
        }
    }

    private async void OnBrowseRepoClick(object? sender, RoutedEventArgs e) =>
        await BrowseFolderAsync(_settings.Repo.Path, path => _settings.Repo.Path = path);

    private async void OnBrowseSpriteFolderClick(object? sender, RoutedEventArgs e) =>
        await BrowseFolderAsync(_settings.Pet.SpriteFolder, path => _settings.Pet.SpriteFolder = path);

    private async void OnBrowseClaudeExeClick(object? sender, RoutedEventArgs e)
    {
        string[] patterns = OperatingSystem.IsWindows() ? ["*.exe", "*.cmd"] : ["claude", "*"];
        if (await Dialogs.PickFileAsync(this, _settings.Claude.Executable, "Eseguibili", patterns) is { } path)
        {
            _settings.Claude.Executable = path;
            RefreshBindings();
        }
    }

    private void OnExportSpritesClick(object? sender, RoutedEventArgs e)
    {
        var folder = string.IsNullOrWhiteSpace(_settings.Pet.SpriteFolder)
            ? Path.Combine(SettingsStore.Folder, "sprites")
            : _settings.Pet.SpriteFolder;

        // Export the built-in art (ignore any custom folder) with the colours currently chosen.
        var builtIn = SettingsStore.Clone(_settings).Pet;
        builtIn.SpriteFolder = "";
        new PetSprites(builtIn).ExportTemplate(folder);

        _settings.Pet.SpriteFolder = folder;
        RefreshBindings();
        Shell.Open(folder);
    }

    private void OnResetPromptClick(object? sender, RoutedEventArgs e) => SystemPrompt.Text = LocalAssistant.DefaultSystemPrompt;

    private async Task BrowseFolderAsync(string current, Action<string> set)
    {
        if (await Dialogs.PickFolderAsync(this, current) is { } path)
        {
            set(path);
            RefreshBindings();
        }
    }

    /// <summary>Plain settings classes do not notify changes: rebind after editing them from code.</summary>
    private void RefreshBindings()
    {
        DataContext = null;
        DataContext = _settings;
    }

    private async void OnSaveClick(object? sender, RoutedEventArgs e)
    {
        CollectProjectLists();
        if (JiraTokenBox.Text?.Trim() is { Length: > 0 } jiraToken)
        {
            Buddy.Core.Tracker.JiraToken.Write(SettingsStore.Folder, jiraToken);
        }

        if (AzureTokenBox.Text?.Trim() is { Length: > 0 } azureToken)
        {
            Buddy.Core.Tracker.AzureToken.Write(SettingsStore.Folder, azureToken);
        }

        _settings.Mentor.Topics = Lines(Topics.Text);
        _settings.Claude.DoNotCommit = Lines(DoNotCommit.Text);
        _settings.Mentor.Interests = (Interests.Text ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        if (PersonalityCombo.SelectedItem is Personality personality)
        {
            _settings.Mentor.Personality = personality.Key;
        }

        if (RetroDayCombo.SelectedIndex >= 0)
        {
            _settings.Mentor.RetroDay = RetroDays[RetroDayCombo.SelectedIndex].Day.ToString();
        }

        var prompt = SystemPrompt.Text?.Trim() ?? "";
        _settings.Ollama.SystemPrompt = prompt == LocalAssistant.DefaultSystemPrompt.Trim() ? "" : prompt;

        if (PermissionModeCombo.SelectedIndex >= 0)
        {
            _settings.Claude.PermissionMode = PermissionModes[PermissionModeCombo.SelectedIndex].Key;
        }

        CollectTables();

        // Edits to the project fields also update the active preset, so switching away and back keeps them.
        var active = _settings.Presets.FindIndex(p => p.Name == _settings.ActivePreset);
        if (active >= 0)
        {
            _settings.Presets[active] = ProjectPreset.From(_settings, _settings.ActivePreset);
        }

        try
        {
            SettingsStore.Save(_settings);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await Dialogs.ShowMessageAsync(this, $"Non riesco a salvare le impostazioni: {ex.Message}");
            return;
        }

        _saved = true;
        Close();
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close();

    private static List<string> Lines(string? text) =>
        (text ?? "").Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
}
