using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Buddy.Core;
using Buddy.Core.Chat;

namespace Buddy.App.Chat;

/// <summary>
/// The chat with the buddy's AI: messages, search (Ctrl+F), the working strip with ■ Ferma, attachments, "/"
/// suggestions, the input box with 🎤 and 📎, zoom (Ctrl+/-), pins and the model picker. The bubble and the project
/// board host one each, attached to the same <see cref="Conversation"/>: both show the same messages and state.
/// </summary>
public partial class ChatView : UserControl
{
    private const string MicIdleTip = "Detta (click per iniziare, click per finire). Shift+click: appunto diretto in To-do Appunti. Trascrizione locale con Whisper.";

    private Conversation _conversation = null!;
    private BuddySettings _settings = null!;
    private Buddy.Core.Claude.ClaudeUsage? _usage;
    /// <summary>The full panel of the plan limits is open (the header always shows the mini bar).</summary>
    private bool _limitsOpen;
    private readonly DispatcherTimer _workingTimer = new() { Interval = TimeSpan.FromSeconds(1) };

    /// <summary>The messages sent, kept across restarts for ↑ (one JSON string per line, the newest last).</summary>
    private static string HistoryPath => HistoryFile ?? Path.Combine(SettingsStore.Folder, "chat-history.jsonl");

    /// <summary>Another file for the history (tests), instead of the one in the user's data folder.</summary>
    internal static string? HistoryFile { get; set; }

    /// <summary>How the chat saves the settings (model, zoom); tests replace it so the user's file is never written.</summary>
    internal static Action<BuddySettings> SaveSettings { get; set; } = SettingsStore.Save;

    /// <summary>The zoom changed in one chat: the others on screen follow.</summary>
    private static event Action? ZoomChanged;

    private const int MaxHistory = 200;

    private static List<string>? _sharedSent;
    private static string? _sharedSentPath;

    /// <summary>One history for every chat on screen: what is sent from the board comes back with ↑ in the bubble.</summary>
    private static List<string> Sent
    {
        get
        {
            if (_sharedSent is null || _sharedSentPath != HistoryPath)
            {
                _sharedSentPath = HistoryPath;
                _sharedSent = LoadHistory();
            }

            return _sharedSent;
        }
    }

    private static List<string> LoadHistory()
    {
        try
        {
            return File.Exists(HistoryPath)
                ? File.ReadLines(HistoryPath).Select(l => System.Text.Json.JsonSerializer.Deserialize<string>(l) ?? "").Where(l => l.Length > 0).TakeLast(MaxHistory).ToList()
                : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            return [];
        }
    }

    private static void SaveHistory()
    {
        try
        {
            Directory.CreateDirectory(SettingsStore.Folder);
            File.WriteAllLines(HistoryPath, Sent.TakeLast(MaxHistory).Select(s => System.Text.Json.JsonSerializer.Serialize(s)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // not worth bothering the user: the history is a convenience
        }
    }

    private bool _scrollPending;

    /// <summary>The chat follows new text only while the user is at the bottom; scrolled up, it stays put.</summary>
    private bool _stickToEnd = true;

    /// <summary>Position in <see cref="Sent"/> while browsing with ↑/↓; -1 when not browsing.</summary>
    private int _historyIndex = -1;

    private string _draft = "";
    private IReadOnlySet<string>? _skills;
    private List<SuggestionView> _suggestions = [];
    private int _suggestion;

    public ChatView()
    {
        InitializeComponent();

        // Tunnel: Enter must be seen before the text box handles it; the wheel before the markdown viewers eat it.
        Input.AddHandler(KeyDownEvent, OnInputKeyDown, RoutingStrategies.Tunnel);
        AddHandler(DragDrop.DragOverEvent, (_, e) => e.DragEffects = DragDropEffects.Copy);
        AddHandler(DragDrop.DropEvent, OnDrop);
        AddHandler(PointerWheelChangedEvent, OnWheel, RoutingStrategies.Tunnel);
        Input.TextChanged += (_, _) => OnInputTextChanged();
        Scroller.ScrollChanged += OnScrollChanged;
        _workingTimer.Tick += (_, _) => UpdateWorking();
        SearchBox.TextChanged += (_, _) => UpdateSearch();
        MicButton.AddHandler(PointerPressedEvent, (_, e) => _shiftOnMic = e.KeyModifiers.HasFlag(KeyModifiers.Shift), RoutingStrategies.Tunnel);
        SearchBox.AddHandler(KeyDownEvent, OnSearchKeyDown, RoutingStrategies.Tunnel);
        _zoomSave.Tick += (_, _) =>
        {
            _zoomSave.Stop();
            Save(_conversation, _settings); // saves the whole settings, the zoom with them
        };
        KeyDown += (_, e) => HandleKey(e);
        SizeChanged += (_, e) => FitMessages(e.NewSize.Width);
    }

    /// <summary>The host's own buttons in the header, on the right (the bubble: ⛶ and ✕).</summary>
    public Avalonia.Controls.Controls HeaderButtons => HeaderExtras.Children;

    /// <summary>Whether <see cref="Attach"/> was called (and not undone by <see cref="Detach"/>).</summary>
    public bool IsAttached { get; private set; }

    /// <summary>Shows <paramref name="conversation"/>; the host calls it once, after applying the appearance to its window.</summary>
    public void Attach(Conversation conversation, BuddySettings settings, Buddy.Core.Claude.ClaudeUsage? usage = null)
    {
        _conversation = conversation;
        _settings = settings;
        _usage = usage;
        IsAttached = true;
        if (usage is not null)
        {
            // Today's Claude cost and the 5-hour limit next to the title; details in the tooltip and with /uso.
            usage.Changed += OnUsageChanged;
            ShowUsage();
        }

        EntriesList.ItemsSource = conversation.VisibleEntries;
        conversation.Entries.CollectionChanged += OnEntriesChanged;
        conversation.SideEntries.CollectionChanged += OnEntriesChanged;
        conversation.PropertyChanged += OnConversationChanged;
        SaveChoices(conversation, settings);
        ZoomChanged += OnZoomChanged;

        ApplyZoom();
        UpdateSideButton();
        UpdateModeText();
        UpdateTaskStrip();
        UpdateAttachment();
        UpdatePlaceholder();
        UpdatePinned();
        UpdateWorking();
        UpdateEmptyState();
        MicButton.IsVisible = settings.Voice.Enabled;
    }

    /// <summary>Stops following the conversation (the board's chat, when its window closes).</summary>
    public void Detach()
    {
        if (!IsAttached)
        {
            return;
        }

        IsAttached = false;
        _workingTimer.Stop();
        _zoomSave.Stop();
        ZoomChanged -= OnZoomChanged;
        if (_usage is not null)
        {
            _usage.Changed -= OnUsageChanged;
        }

        _conversation.Entries.CollectionChanged -= OnEntriesChanged;
        _conversation.SideEntries.CollectionChanged -= OnEntriesChanged;
        _conversation.PropertyChanged -= OnConversationChanged;
        foreach (var entry in _conversation.Entries.Concat(_conversation.SideEntries))
        {
            entry.PropertyChanged -= OnEntryChanged;
        }

        CloseSearch();
        EntriesList.ItemsSource = null;
    }

    private void OnUsageChanged() => Dispatcher.UIThread.Post(ShowUsage);

    private void ShowUsage()
    {
        if (_usage is not { } usage)
        {
            return;
        }

        var limits = usage.Limits.Select(Project.LimitView.From).ToList();
        UsageText.Text = usage.ShortText() + (usage.LimitsProblem is { } problem ? "\n⚠ " + problem : "");
        LimitsList.ItemsSource = limits;
        LimitsButton.IsVisible = usage.TodayTurns > 0 || limits.Count > 0;
        LimitsPanel.IsVisible = _limitsOpen && LimitsButton.IsVisible;

        // The mini bar: the first limit with a percentage (the 5-hour one), or just today's cost.
        var first = limits.FirstOrDefault(l => l.HasPercent);
        LimitsMiniBar.IsVisible = first is not null;
        LimitsMiniBar.Value = first?.Percent ?? 0;
        LimitsMiniBar.Classes.Set("warning", first?.IsWarning == true);
        LimitsMiniText.Text = first?.PercentText ?? usage.ShortText();
        ToolTip.SetTip(LimitsButton, usage.Describe().Replace("**", "") + "\n\nClick: " + (_limitsOpen ? "chiudi i limiti" : "tutti i limiti"));
    }

    private void OnZoomChanged() => ApplyZoom();

    private void OnEntryChanged(object? sender, PropertyChangedEventArgs e) => ScrollToEnd();

    /// <summary>The chat came into sight: the mentor's news counts as seen and the current task is read again.</summary>
    public async void OnShown()
    {
        if (!IsAttached)
        {
            return;
        }

        _conversation.AcknowledgeMentor();
        await _conversation.RefreshCurrentTaskAsync();
    }

    /// <summary>Puts the keyboard in the input box, with the latest messages in view.</summary>
    public void FocusInput()
    {
        Input.Focus();
        ScrollToEnd();
    }

    /// <summary><paramref name="text"/> in the input box, ready to edit and send.</summary>
    public void SetDraft(string text)
    {
        Input.Text = text;
        Input.CaretIndex = text.Length;
        Input.Focus();
    }

    /// <summary>Sends <paramref name="text"/> as if typed here, bringing the chat to its latest messages.</summary>
    public async Task SendAsync(string text)
    {
        ScrollToEnd(force: true);
        await _conversation.SendAsync(text);
    }

    /// <summary>Brings the chat back to its latest messages.</summary>
    public void ScrollToLatest() => ScrollToEnd(force: true);

    /// <summary>
    /// The chat's keys: Ctrl+/Ctrl-/Ctrl+0 zoom, Ctrl+F search, Esc closes the search or the suggestions. Also called
    /// by the host for keys that reach its window without passing here (nothing focused). True when handled.
    /// </summary>
    internal bool HandleKey(KeyEventArgs e)
    {
        if (e.Handled || !IsAttached)
        {
            return e.Handled;
        }

        var ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        if (ctrl && e.Key is Key.OemPlus or Key.Add)
        {
            Zoom(ZoomStep);
        }
        else if (ctrl && e.Key is Key.OemMinus or Key.Subtract)
        {
            Zoom(-ZoomStep);
        }
        else if (ctrl && e.Key is Key.D0 or Key.NumPad0)
        {
            Zoom(0);
        }
        else if (e.Key == Key.F && ctrl && !e.KeyModifiers.HasFlag(KeyModifiers.Shift))
        {
            OpenSearch();
        }
        else if (e.Key == Key.Escape && SearchBar.IsVisible)
        {
            CloseSearch();
        }
        else if (e.Key == Key.Escape && SuggestionsPanel.IsVisible)
        {
            CloseSuggestions();
        }
        else
        {
            return false;
        }

        e.Handled = true;
        return true;
    }

    /// <summary>Long lines are hard to read: messages follow the chat's width but stop at about 110 characters.</summary>
    private void FitMessages(double width)
    {
        // The chat sits 44 px inside the bubble's window; the widths were tuned on the window's.
        var text = Math.Min(width + 44 - 120, 1000);
        Resources["UserMaxWidth"] = Math.Max(290, text * 0.8);
        Resources["AssistantMaxWidth"] = Math.Max(320, text);
    }

    private IBrush Brush(string key) => this.TryFindResource(key, ActualThemeVariant, out var value) && value is IBrush brush ? brush : Brushes.Gray;

    // ---- Working strip and stop -------------------------------------------------------------------------------

    private void UpdateWorking()
    {
        var answering = _conversation.IsAnswering;
        WorkingStrip.IsVisible = answering;
        ModeDot.Classes.Set("busy", answering);
        if (!answering)
        {
            _workingTimer.Stop();
            return;
        }

        if (!_workingTimer.IsEnabled)
        {
            _workingTimer.Start();
        }

        var who = _conversation.Answering == Speaker.Claude ? "Claude sta lavorando"
            : _conversation.IsRouting ? "Il modello locale legge il messaggio"
            : "Il modello locale sta rispondendo";
        var elapsed = _conversation.AnswerStarted is { } started ? DateTimeOffset.Now - started : TimeSpan.Zero;
        WorkingText.Text = elapsed.TotalSeconds < 1
            ? $"⏳ {who}…"
            : $"⏳ {who}… {(elapsed.TotalMinutes >= 1 ? $"{(int)elapsed.TotalMinutes}m {elapsed.Seconds:00}s" : $"{elapsed.Seconds}s")}";
    }

    private async void OnStopClick(object? sender, RoutedEventArgs e) => await _conversation.StopAsync();

    private async Task NewConversationAsync()
    {
        await _conversation.SendAsync("/nuova");
        Input.Focus();
    }

    /// <summary>An empty chat shows the buddy and a few ways to start (see <see cref="OnStarterClick"/>).</summary>
    private void UpdateEmptyState() => EmptyState.IsVisible = _conversation.VisibleEntries.Count == 0;

    private async void OnStarterClick(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.Tag is string command)
        {
            await _conversation.SendAsync(command);
            Input.Focus();
        }
    }

    /// <summary>
    /// The "⋯" menu: a new conversation, the saved ones (newest first; picking one reopens it and Claude resumes its
    /// session) and search in the chat.
    /// </summary>
    private void OnMoreClick(object? sender, RoutedEventArgs e)
    {
        var fresh = new MenuItem { Header = "Nuova conversazione", Icon = Icons.Of("IconNewChat", size: 13) };
        ToolTip.SetTip(fresh, "/nuova: quella attuale resta salvata");
        fresh.Click += async (_, _) => await NewConversationAsync();

        var history = new MenuItem { Header = "Conversazioni precedenti", Icon = Icons.Of("IconHistory", size: 13), ItemsSource = HistoryItems() };
        var search = new MenuItem { Header = "Cerca nella chat", Icon = Icons.Of("IconSearch", size: 13), InputGesture = new KeyGesture(Key.F, KeyModifiers.Control) };
        search.Click += (_, _) => OpenSearch();

        var menu = new ContextMenu
        {
            ItemsSource = new Control[] { fresh, history, search },
            Placement = Avalonia.Controls.PlacementMode.BottomEdgeAlignedRight,
            PlacementTarget = MoreButton,
        };
        MoreButton.ContextMenu = menu;
        menu.Open(MoreButton);
    }

    /// <summary>Copies an answer's markdown; the button shows a tick for a moment.</summary>
    private async void OnCopyEntryClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: ChatEntry entry } button || TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard)
        {
            return;
        }

        await clipboard.SetTextAsync(entry.Text);
        var icon = button.Content;
        button.Content = Icons.Of("IconCheck", size: 13);
        await Task.Delay(1200);
        button.Content = icon;
    }

    private void OnEntriesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (!ReferenceEquals(sender, _conversation.VisibleEntries))
        {
            return; // the other chat: the ☕ button counts what is new there
        }

        UpdateEmptyState();

        if (e.Action is NotifyCollectionChangedAction.Reset or NotifyCollectionChangedAction.Remove || e.NewItems?.OfType<ChatEntry>().Any(n => n.IsPinned) == true)
        {
            UpdatePinned(); // a conversation reopened, or cleared
        }

        if (e.NewItems is not null)
        {
            foreach (ChatEntry entry in e.NewItems)
            {
                entry.PropertyChanged += OnEntryChanged;
            }
        }

        ScrollToEnd();
    }

    private void OnConversationChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(Conversation.Mode):
                UpdateModeText();
                UpdatePlaceholder();
                break;
            case nameof(Conversation.Pinned):
                UpdatePinned();
                break;
            case nameof(Conversation.ClaudeModel) or nameof(Conversation.LocalModel):
                UpdateModeText();
                UpdatePlaceholder();
                break;
            case nameof(Conversation.CurrentTask) or nameof(Conversation.TaskActions):
                UpdateTaskStrip();
                break;
            case nameof(Conversation.PendingAttachment):
                UpdateAttachment();
                break;
            case nameof(Conversation.HasPendingReply):
                UpdatePlaceholder();
                break;
            case nameof(Conversation.IsAnswering):
                UpdateWorking();
                break;
            case nameof(Conversation.ShowingSide):
                EntriesList.ItemsSource = _conversation.VisibleEntries;
                UpdateEmptyState();
                UpdateSideButton();
                UpdateModeText();
                UpdatePlaceholder();
                UpdateSearch();
                ScrollToEnd(force: true);
                break;
            case nameof(Conversation.UnreadSide):
                UpdateSideButton();
                break;
        }
    }

    /// <summary>☕ opens the mentor's side chat (with how many messages are new there), 💬 goes back to the work chat.</summary>
    private void OnSideClick(object? sender, RoutedEventArgs e)
    {
        _conversation.ShowingSide = !_conversation.ShowingSide;
        Input.Focus();
    }

    private void UpdateSideButton()
    {
        var side = _conversation.ShowingSide;
        var unread = _conversation.UnreadSide;
        SideButton.Content = side ? Icons.Of("IconChat") : Icons.Of("IconCoffee", unread > 0 ? unread.ToString() : null);
        if (!side && unread > 0)
        {
            SideButton.Foreground = Brush("MentorAccent");
        }
        else
        {
            SideButton.ClearValue(ForegroundProperty); // the header's muted colour
        }
        ToolTip.SetTip(SideButton, side
            ? "Torna alla chat di lavoro"
            : "Chiacchiere del mentore: pillole, ripassi e chiacchierate, fuori dalla chat di lavoro"
              + (unread > 0 ? $" ({unread} nuovi)" : ""));
    }

    private void UpdateModeText()
    {
        var claude = _conversation.Mode == ChatMode.Claude;
        var name = string.IsNullOrWhiteSpace(_settings.Appearance.Name) ? "Bruce" : _settings.Appearance.Name;
        // Claude or local is said by the dot's colour and the model button: the name alone leaves them room.
        ModeText.Text = _conversation.ShowingSide ? $"{name} · Chiacchiere" : name;
        ToolTip.SetTip(ModeText, _conversation.ShowingSide ? "Chat del mentore" : claude ? "Stai parlando con Claude" : "Stai parlando con il modello locale");
        ModelButton.IsVisible = !_conversation.ShowingSide;
        ModeDot.Fill = Brush(claude ? "ClaudeAccent" : "LocalAccent");
        ModelButton.Content = (claude ? Conversation.ClaudeModelLabel(_conversation.ClaudeModel) : _conversation.LocalModel) + " ▾";
    }
}
