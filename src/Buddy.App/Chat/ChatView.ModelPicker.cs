using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Buddy.Core;
using Buddy.Core.Chat;

namespace Buddy.App.Chat;

/// <summary>
/// The model picker (Claude's and the local models), the plan limits panel, the saved conversations in the "⋯" menu
/// and saving the choices.
/// </summary>
public partial class ChatView
{
    // ---- Model picker -----------------------------------------------------------------------------------------

    /// <summary>Lists the models installed in Ollama (set by the app); null hides the local section.</summary>
    public Func<Task<IReadOnlyList<string>>>? LocalModelsSource { get; set; }

    private ContextMenu? _modelMenu;

    /// <summary>
    /// The model menu: Claude's aliases, then the local models installed in Ollama. Picking one switches to that
    /// model and its mode; the choice is saved in the settings. A ContextMenu, not a flyout: flyouts did not open on X11.
    /// </summary>
    private async void OnModelClick(object? sender, RoutedEventArgs e)
    {
        var items = new List<Control> { Header("Claude") };
        foreach (var (alias, label) in Conversation.ClaudeModels)
        {
            var current = _conversation.Mode == ChatMode.Claude && string.Equals(_conversation.ClaudeModel, alias, StringComparison.OrdinalIgnoreCase);
            items.Add(Item(label, current, async () => await _conversation.SetClaudeModelAsync(alias)));
        }

        if (!Conversation.ClaudeModels.Any(m => string.Equals(m.Alias, _conversation.ClaudeModel, StringComparison.OrdinalIgnoreCase)))
        {
            items.Add(Item(_conversation.ClaudeModel, _conversation.Mode == ChatMode.Claude,
                async () => await _conversation.SetClaudeModelAsync(_conversation.ClaudeModel)));
        }

        items.Add(Item("Scelta automatica (Haiku / Opus)", _conversation.AutoModel, () =>
        {
            _conversation.SetAutoModel(!_conversation.AutoModel);
            return Task.CompletedTask;
        }));

        if (LocalModelsSource is { } source)
        {
            items.Add(new Separator());
            items.Add(Header("Locale (Ollama)"));
            IReadOnlyList<string> local;
            try
            {
                local = await source();
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException)
            {
                local = [];
            }

            if (!local.Contains(_conversation.LocalModel, StringComparer.OrdinalIgnoreCase))
            {
                local = [_conversation.LocalModel, .. local];
            }

            foreach (var model in local)
            {
                var current = _conversation.Mode == ChatMode.Local && string.Equals(_conversation.LocalModel, model, StringComparison.OrdinalIgnoreCase);
                items.Add(Item(model, current, () =>
                {
                    _conversation.SetLocalModel(model);
                    return Task.CompletedTask;
                }));
            }

            if (local.Count <= 1)
            {
                items.Add(new MenuItem { Header = "(Ollama non risponde o nessun altro modello installato)", IsEnabled = false });
            }
        }

        _modelMenu?.Close();
        _modelMenu = new ContextMenu
        {
            ItemsSource = items,
            Placement = Avalonia.Controls.PlacementMode.BottomEdgeAlignedLeft,
            PlacementTarget = ModelButton,
        };
        ModelButton.ContextMenu = _modelMenu;
        _modelMenu.Open(ModelButton);

        static MenuItem Header(string text) => new() { Header = text, IsEnabled = false, FontWeight = FontWeight.SemiBold };

        MenuItem Item(string label, bool current, Func<Task> pick)
        {
            var item = new MenuItem { Header = (current ? "✓ " : "    ") + label };
            item.Click += async (_, _) =>
            {
                await pick();
                Input.Focus();
            };
            return item;
        }
    }

    private void OnLimitsClick(object? sender, RoutedEventArgs e)
    {
        _limitsOpen = !_limitsOpen;
        ShowUsage();
    }

    /// <summary>Click on the open panel of the plan limits: closes it.</summary>
    private void OnLimitsPressed(object? sender, Avalonia.Input.PointerPressedEventArgs e)
    {
        _limitsOpen = false;
        ShowUsage();
        e.Handled = true;
    }

    /// <summary>The saved conversations, newest first, and their folder: the submenu of "⋯".</summary>
    private List<Control> HistoryItems()
    {
        var saved = _conversation.Archive?.List() ?? [];
        var items = new List<Control>();
        if (saved.Count == 0)
        {
            items.Add(new MenuItem { Header = "Nessuna conversazione salvata", IsEnabled = false });
        }

        foreach (var conversation in saved)
        {
            var item = new MenuItem { Header = conversation.Label };
            ToolTip.SetTip(item, $"{conversation.Entries.Count} messaggi");
            item.Click += async (_, _) =>
            {
                if (await _conversation.OpenSavedAsync(conversation))
                {
                    ScrollToEnd(force: true);
                    Input.Focus();
                }
            };
            items.Add(item);
        }

        if (_conversation.Archive is { } archive)
        {
            items.Add(new Separator());
            var folder = new MenuItem { Header = "Apri la cartella" };
            folder.Click += (_, _) =>
            {
                Directory.CreateDirectory(archive.Folder);
                Shell.Open(archive.Folder);
            };
            items.Add(folder);
        }

        return items;
    }

    /// <summary>
    /// A model picked here or with /modello (and the templates) is remembered for the next start: one listener per
    /// conversation, however many chats show it, so the settings are written once.
    /// </summary>
    private static void SaveChoices(Conversation conversation, BuddySettings settings)
    {
        if (SavingConversations.TryGetValue(conversation, out _))
        {
            return;
        }

        SavingConversations.Add(conversation, settings);
        conversation.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(Conversation.Templates) or nameof(Conversation.ClaudeModel) or nameof(Conversation.LocalModel))
            {
                Save(conversation, settings);
            }
        };
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Conversation, BuddySettings> SavingConversations = new();

    private static void Save(Conversation conversation, BuddySettings settings)
    {
        try
        {
            SaveSettings(settings);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            conversation.Entries.Add(new ChatEntry(Speaker.System, $"Non riesco a salvare la scelta del modello: {ex.Message}"));
        }
    }
}
