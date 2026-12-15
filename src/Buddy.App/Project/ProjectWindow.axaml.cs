using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Buddy.App.Chat;
using Buddy.Core;
using Buddy.Core.Claude;
using Buddy.Core.Context;
using Buddy.Core.Vault;
using Microsoft.Extensions.Options;

namespace Buddy.App.Project;

/// <summary>
/// The project window: overview, board, archive and notes of the vault, with a side panel for one item. It follows the
/// vault (a change saved in Obsidian shows up after a moment); items and notes can be edited here too, through
/// <see cref="VaultWriter"/>, which refuses to overwrite a note changed meanwhile. The flow's Claude skills
/// (/lavora, /chiudi, /rifiuta, /valuta, /smista…) are one click away; the app sends them to the chat.
/// </summary>
public partial class ProjectWindow : Window
{
    private static readonly CultureInfo Italian = CultureInfo.GetCultureInfo("it-IT");

    /// <summary>
    /// Every page, in the side bar's order. The pages with tabs (see <see cref="TabbedPages"/>) come first with one entry
    /// each; their tabs follow, kept here for their titles and for Ctrl+K, which opens a tab directly.
    /// </summary>
    private static readonly (string Key, string Label, string Title)[] Views =
    [
        ("overview", "🏠  Panoramica", "Panoramica"),
        ("work", "📋  Bacheca", "Bacheca"),
        ("objectives", "🎯  Obiettivi", "Obiettivi"),
        ("tests", "🧪  Test", "Test"),
        ("progress", "📈  Andamento", "Andamento"),
        ("persons", "👥  Persone", "Persone"),
        ("talks", "💬  Conversazioni", "Conversazioni"),
        ("notes", "📚  Note", "Note"),
        ("reference", "⚖  Decisioni e rischi", "Decisioni, rischi e glossario"),
        ("cleanup", "🧹  Da riordinare", "File da riordinare"),
        ("graph", "🕸  Grafo", "Grafo delle note"),
        ("aichanges", "🤖  Modifiche dell'AI", "Modifiche dell'AI"),
        ("features", "🧭  Funzioni", "Le funzioni del buddy"),

        ("goals", "🎯  Obiettivi", "Obiettivi"),
        ("company", "🏢  Azienda", "Azienda"),
        ("board", "📋  Bacheca", "Bacheca"),
        ("archive", "🗄  Archivio", "Archivio"),
        ("calendar", "📅  Calendario", "Calendario"),
        ("manualtests", "🧪  Test manuali", "Test manuali"),
        ("webtests", "🌐  Test web", "Test web"),
        ("week", "📅  Settimana", "Settimana"),
        ("flow", "📈  Flusso", "Flusso del lavoro"),
        ("costs", "💳  Costi", "Costi di Claude"),
        ("profile", "🪞  Il mio profilo", "Il mio profilo"),
        ("people", "👥  Persone", "Persone"),
        ("episodes", "📓  Episodi", "Episodi"),
        ("calls", "🎙  Trascrizioni", "Trascrizioni delle call"),
        ("registry", "📒  Registro", "Registro: cosa ci si è detti"),
        ("commitments", "✅  Impegni", "Impegni"),
        ("decisions", "⚖  Decisioni", "Decisioni"),
        ("pending", "❓  Da decidere", "Decisioni in sospeso"),
        ("risks", "⚠  Rischi", "Rischi"),
        ("notdoing", "🚫  Non facciamo", "Non facciamo"),
        ("health", "🚦  Stato del progetto", "Stato del progetto"),
        ("glossary", "📖  Glossario", "Glossario"),
    ];

    /// <summary>The side bar's page labels (for tests: each emoji must be drawn as a line icon).</summary>
    internal static IEnumerable<string> PageLabels => Views.Select(v => v.Label);

    private NoteGraph? _graph;

    private readonly VaultIndex _vault;
    private readonly BuddySettings _settings;
    private readonly ClaudeUsage? _usage;
    private readonly ContextMenu _projectMenu;
    private readonly IReadOnlySet<string> _skills;
    private readonly DispatcherTimer _reload;
    private readonly DispatcherTimer _quickNoteDone;
    private ProjectBoard? _board;
    private readonly DispatcherTimer _notePreview;

    /// <summary>The board as last read from the vault (for tests).</summary>
    internal ProjectBoard? Board => _board;

    private List<NoteView> _notes = [];
    private List<CardView> _cards = [];
    private string _view = "overview";

    /// <summary>The page on screen (for tests).</summary>
    internal string CurrentView => _view;
    private CardView? _selected;
    private bool _editingCard;
    private bool _reloadPending; // the vault changed while a card was being edited
    private NoteView? _editedNote;

    /// <summary>The text the note editor opened with: what is typed is "unsaved" only when it differs.</summary>
    private string _editedNoteOriginal = "";
    private bool _switchingView;
    private string? _tagFilter;
    private List<ManualDocView> _manualDocs = [];

    /// <summary>All the manual tests documents, read once per render (see <see cref="Render"/>).</summary>
    private IReadOnlyList<ManualTestDoc> _allManualTests = [];
    private ManualDocView? _shownManual;
    private List<CheckView> _shownChecks = [];
    private List<ManualTestLine> _shownLines = [];
    private readonly Dictionary<string, (DateTime Stamp, Avalonia.Media.Imaging.Bitmap? Image)> _thumbnails = [];

    /// <summary>For the XAML previewer.</summary>
    public ProjectWindow() : this(new VaultIndex(DesignData.Settings), DesignData.Settings)
    {
    }

    public ProjectWindow(VaultIndex vault, IOptions<BuddySettings> settings, ClaudeUsage? usage = null, Avalonia.Media.IImage? mascot = null)
    {
        InitializeComponent();
        _vault = vault;
        _settings = settings.Value;
        ShowWorkMode();
        _usage = usage;
        _buddyMascot = mascot;
        _buddyIcon = Icon;
        ApplyProjectIcon(); // the project's own image when it has one, else the buddy
        // A context menu, like the pet's: a MenuFlyout on this button did not open on the user's desktop (X11).
        _projectMenu = new ContextMenu { Placement = PlacementMode.BottomEdgeAlignedLeft, PlacementTarget = ProjectSwitcher };
        ProjectSwitcher.ContextMenu = _projectMenu;
        ProjectSwitcher.Click += OnProjectSwitcherClick;
        ApplyPanelsCollapsed();
        _skills = ClaudeSkills.Installed(_settings);

        Appearance.Apply(this, _settings.Appearance, font: false);
        RequestedThemeVariant = Appearance.Variant(_settings.Appearance);

        Appearance.ApplyControls(this, _settings.Appearance);

        var name = string.IsNullOrWhiteSpace(_settings.ActivePreset) ? Path.GetFileName(_settings.ProjectPath.TrimEnd('/', '\\')) : _settings.ActivePreset;
        ProjectName.Text = name;
        // The folder's last two parts ("…/Progetti/GestioPro", "~" for home): the whole path, cut in the middle of a
        // name, said nothing. The full one is in the tooltip.
        ProjectPath.Text = ShortPath(_settings.ProjectPath);
        ToolTip.SetTip(ProjectPath, _settings.ProjectPath);
        ToolTip.SetTip(ProjectPath, _settings.ProjectPath);
        Title = $"{name} · Progetto";

        // The vault raises one event per file touched: wait for the burst to end, then read once.
        _reload = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        _reload.Tick += (_, _) =>
        {
            _reload.Stop();
            if (_editingCard)
            {
                _reloadPending = true; // rebuilding would throw away the card being typed: done when the editor closes
            }
            else
            {
                Reload(); // a note being edited is kept: the notes list stays as it is until the editor closes
            }
        };
        _quickNoteDone = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.5) };
        _quickNoteDone.Tick += (_, _) =>
        {
            _quickNoteDone.Stop();
            QuickNoteDone.IsVisible = false;
        };
        _vault.Changed += OnVaultChanged;
        Closing += OnWindowClosing;
        Closed += (_, _) =>
        {
            _vault.Changed -= OnVaultChanged;
            _reload.Stop();
            _run?.Cancel(); // closing the window stops a running test
        };

        Filter.TextChanged += (_, _) => Render();
        Graph.NoteActivated += OnGraphNoteActivated;
        Graph.NoteContextRequested += OnGraphNoteContext;
        PageFindBox.TextChanged += (_, _) => UpdatePageFind();
        PageFindBox.AddHandler(KeyDownEvent, OnPageFindKeyDown, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        NoteEditor.AddHandler(KeyDownEvent, OnNoteEditorKeyDown, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        // Images pasted (Ctrl+V) or dropped into the note and card editors are saved in Allegati and embedded.
        CardEditor.AddHandler(KeyDownEvent, OnCardEditorPasteKey, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        foreach (var editor in new[] { NoteEditor, CardEditor })
        {
            DragDrop.SetAllowDrop(editor, true);
            editor.AddHandler(DragDrop.DragOverEvent, OnEditorDragOver, Avalonia.Interactivity.RoutingStrategies.Tunnel);
            editor.AddHandler(DragDrop.DropEvent, OnEditorDrop, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        }
        _notePreview = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _notePreview.Tick += (_, _) =>
        {
            _notePreview.Stop();
            UpdateNotePreview();
        };
        NoteEditor.TextChanged += (_, _) =>
        {
            _notePreview.Stop();
            _notePreview.Start();
            OnNoteEditorTextChanged();
        };
        NoteEditor.TemplateApplied += (_, e) =>
        {
            if (e.NameScope.Find<ScrollViewer>("PART_ScrollViewer") is { } editorScroller)
            {
                // Only real scrolls: the preview redrawn while typing changes its height, and must not move the editor.
                editorScroller.ScrollChanged += (_, args) =>
                {
                    if (args.OffsetDelta.Y != 0)
                    {
                        SyncScroll(editorScroller, NotePreviewScroller);
                    }
                };
                NotePreviewScroller.ScrollChanged += (_, args) =>
                {
                    if (args.OffsetDelta.Y != 0 && NotePreviewScroller.IsPointerOver)
                    {
                        SyncScroll(NotePreviewScroller, editorScroller);
                    }
                };
            }
        };
        NotesList.SelectionChanged += (_, e) =>
        {
            if (_buildingNotes)
            {
                return;
            }

            if (NotesList.SelectedItem is NoteFolderHeader header)
            {
                // A heading is not a note: it folds or unfolds its folder, and the note being read stays selected.
                ToggleNotesFolder(header.Folder, e.RemovedItems.OfType<NoteView>().FirstOrDefault());
                return;
            }

            if (NotesList.SelectedItem is VaultFileView file)
            {
                ShowVaultFile(file);
                return;
            }

            OnNoteSelectionChanged();
        };
        SetUpHistory();
        SetUpExplorer();
        ManualDocsList.SelectionChanged += (_, _) =>
        {
            if (!_refillingManualDocs)
            {
                ShowManualDoc(ManualDocsList.SelectedItem as ManualDocView);
            }
        };
        Nav.SelectionChanged += (_, _) =>
        {
            if (_switchingView || Nav.SelectedItem is not NavItem item)
            {
                return;
            }

            if (item.IsHeader)
            {
                ToggleNavGroup(item.Key); // a heading is not a page: it folds or unfolds its group
            }
            else
            {
                ShowView(item.Key);
            }
        };
        KeyDown += OnWindowKeyDown;
        TextInput += OnWindowTextInput;
        BoardView.SizeChanged += (_, _) => FitColumns();
        PageScroller.SizeChanged += (_, _) => FitPageCards();
        SetUpBoardDrag();

        SetUpPalette();

        Reload();
        ShowView("overview");
    }

    /// <summary>"Chiedi in chat": the question to put in the chat's input.</summary>
    public event Action<string>? AskRequested;

    /// <summary>A skill button: the command to send to Claude (e.g. "/lavora T-003").</summary>
    public event Action<string>? ClaudeRequested;

    /// <summary>Generates ideas for "💡 Nuove idee" (set by the app: Claude or the local model).</summary>
    public IdeaSource? IdeaSource { get; set; }

    /// <summary>The local model, for "✨ Sistema" in the card form.</summary>
    public Buddy.Core.Llm.LocalAi? LocalAi { get; set; }

    /// <summary>Project switcher: the project to switch to, or null for "Nuovo progetto…".</summary>
    public event Action<string?>? PresetRequested;

    /// <summary>Every card currently shown (board and archive), for the snapshot tool.</summary>
    internal IReadOnlyList<CardView> Cards => _cards;

    internal IReadOnlyList<ScriptView> Scripts => (ScriptsList.ItemsSource as IReadOnlyList<ScriptView>) ?? [];

    internal void CloseProjectMenu() => _projectMenu.Close();

    /// <summary>Opens the project switcher, for the snapshot tool: the open state and the entries.</summary>
    internal string OpenProjectMenu()
    {
        OnProjectSwitcherClick(null, new RoutedEventArgs());
        return $"open={_projectMenu.IsOpen} items={_projectMenu.Items.Count}: "
               + string.Join(", ", _projectMenu.Items.OfType<MenuItem>().Select(i => $"{i.Header}{(i.IsChecked ? " ✓" : "")}"));
    }

    public void Reload()
    {
        if (!_vault.IsAvailable)
        {
            _board = null;
            _notes = [];
            Render();
            ViewSubtitle.Text = $"Cartella del progetto non trovata: {_settings.ProjectPath}";
            return;
        }

        _reloadPending = false;
        _board = ProjectBoard.Load(_vault, _settings.TaskIdPattern);
        var selectedNote = (NotesList.SelectedItem as NoteView)?.Note.RelativePath;
        _notes = _board.Notes.Select(n => new NoteView(n, _settings.ProjectPath)).ToList();
        ScanVaultFiles();
        _graph = NoteGraph.Build(_board.Notes, _settings.TaskIdPattern);
        ApplyGraph();
        Render();
        OpenTaskAfterSwitch();

        // Keep the note being read selected across reloads (while one is edited the list is left alone, see Render).
        if (_editedNote is not null)
        {
            return;
        }

        SelectNoteQuietly(_notes.FirstOrDefault(n => n.Note.RelativePath == selectedNote)
                          ?? NotesList.Items.OfType<NoteView>().FirstOrDefault());
    }

    /// <summary>Set by the app: counts the pages opened (and Ctrl+K) for /funzioni and the tip of the day.</summary>
    internal Action<string>? FeatureUsed { get; set; }

    internal void ShowView(string key)
    {
        if (key == NewPageKey)
        {
            _ = CreatePageAsync(); // "＋ Nuova pagina…": asks the name, then shows the new page
            return;
        }

        key = TabToShow(key); // a page with tabs opens on the tab shown last

        FeatureUsed?.Invoke("page:" + NavKeyOf(key));
        RememberBeforeView(key);
        _lastRealView = key;
        _view = key;
        if (key != _view)
        {
            ClosePageDetail(); // a card of another page
        }

        GenericView.IsVisible = IsGeneric(key);
        OverviewView.IsVisible = key == "overview";
        BoardPage.IsVisible = key == "board";
        ArchiveView.IsVisible = key == "archive";
        CalendarView.IsVisible = key == "calendar";
        if (key == "calendar")
        {
            RenderCalendar();
        }

        NotesView.IsVisible = key == "notes";
        GraphView.IsVisible = key == "graph";
        if (PageFindBar.IsVisible && !(key is "notes" or "manualtests"))
        {
            ClosePageFind();
        }
        else
        {
            RefreshPageFind();
        }
        if (key == "graph")
        {
            Graph.Resume();
        }

        if (key == "board")
        {
            _ = LoadPullRequestsAsync();
        }
        ManualTestsView.IsVisible = key == "manualtests";
        WebTestsView.IsVisible = key == "webtests";
        ViewTitle.Text = TitleOf(key);
        ShowPageTabs();
        UpdateSubtitle();
        if (IsGeneric(key))
        {
            _ = RenderPageAsync(key);
        }

        _switchingView = true;
        OpenGroupOf(key); // the page's group opens if it was folded (Ctrl+K, Ctrl+1…9, links)
        BuildNav();
        _switchingView = false;
    }

    private void OnVaultChanged() => Dispatcher.UIThread.Post(() =>
    {
        _reload.Stop();
        _reload.Start();
    });

    // ---- Rendering --------------------------------------------------------------------------------------------

    private void Render()
    {
        if (_view == "board")
        {
            _ = LoadPullRequestsAsync(); // CI of the open PRs on the cards; cached, re-renders when it changes
        }

        var filter = Filter.Text?.Trim() ?? "";
        var today = DateOnly.FromDateTime(DateTime.Today);
        var columns = _board?.Columns ?? [];

        // The manual tests, read once: their progress goes on the cards, the documents on the Test manuali page.
        _allManualTests = _vault.IsAvailable ? TestNotes.ManualTests(_vault, _settings.TaskIdPattern) : [];
        var manualByTask = _allManualTests.Where(d => d.TaskId is not null).GroupBy(d => d.TaskId!)
            .ToDictionary(g => g.Key, g => (Done: g.Sum(d => d.Done), Total: g.Sum(d => d.Total)));

        var unchanged = _board is { } activityBoard ? CardActivity.Update(activityBoard, today) : new Dictionary<string, DateOnly>();
        var context = new CardContext(
            columns.Where(c => c.Key is not ("fatti" or "rifiutati")).SelectMany(c => c.Items).Select(i => i.Id).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase),
            WorkTimer.Running(),
            DayPlan.Today(_settings.ProjectPath, today).ToHashSet(StringComparer.Ordinal),
            columns.Where(c => c.Key != "rifiutati").SelectMany(c => c.Items.Select(i => (Column: c.Key, Item: i)))
                .Where(x => x.Item.Parent is not null).GroupBy(x => x.Item.Parent!, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => (g.Count(x => x.Column == "fatti"), g.Count()), StringComparer.OrdinalIgnoreCase));

        List<CardView> CardsOf(string key)
        {
            if (columns.FirstOrDefault(c => c.Key == key) is not { } column)
            {
                return [];
            }

            var cards = column.Items.Where(i => QuickNotes.Matches(i, filter))
                .Where(i => _tagFilter is null || !Flow.Active.Contains(key) || i.TagList.Contains(_tagFilter, StringComparer.OrdinalIgnoreCase))
                .Select(i => new CardView(i, column, today, PullRequestOf(i),
                    i.Id is { } id && manualByTask.TryGetValue(id, out var manual) ? manual : null,
                    i.Id is { } seenId && unchanged.TryGetValue(seenId, out var since) ? since : null, context) { Root = _settings.ProjectPath });
            return key switch
            {
                "todo" or "corso" => cards.OrderBy(c => c.Priority).ThenBy(c => c.Item.Date ?? DateOnly.MaxValue).ToList(),
                "valutare" or "attesa" => cards.OrderBy(c => c.Item.Due ?? DateOnly.MaxValue).ToList(),
                "fatti" or "rifiutati" => cards.OrderByDescending(c => c.Item.Date ?? DateOnly.MinValue).ToList(),
                _ => cards.ToList(),
            };
        }

        var byKey = columns.ToDictionary(c => c.Key, c => CardsOf(c.Key));
        _cards = byKey.Values.SelectMany(c => c).ToList();
        RestoreMarks();
        int Total(string key) => columns.FirstOrDefault(c => c.Key == key)?.Items.Count ?? 0;
        List<CardView> Shown(string key) => byKey.GetValueOrDefault(key) ?? [];

        // Board
        // Da fare also shows the ⏸ tasks, after the others and with a band: In attesa has no column of its own.
        var waiting = columns.FirstOrDefault(c => c.Key == "attesa");
        BoardColumns.ItemsSource = columns.Where(c => Flow.Board.Contains(c.Key))
            .Select(c => c.Key == "todo" && waiting is not null
                ? new ColumnView(c with { Items = c.Items.Concat(waiting.Items).ToList() }, Shown("todo").Concat(Shown("attesa")).ToList(), Flow.ColumnActions(c.Key, _skills), _settings.LimitTodo)
                : new ColumnView(c, Shown(c.Key), Flow.ColumnActions(c.Key, _skills),
                    c.Key switch { "corso" => _settings.LimitInProgress, "controllare" => _settings.LimitToReview, _ => 0 }))
            .ToList();

        FitColumns();

        RenderSavedFilters();

        // Tag filter bar: every tag on the board, with its count.
        var boardTags = columns.Where(c => Flow.Active.Contains(c.Key)).SelectMany(c => c.Items)
            .SelectMany(i => i.TagList)
            .GroupBy(t => t, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(g => g.Count()).ThenBy(g => g.Key)
            .Select(g => new TagOption(g.Key, Tags.Brush(g.Key), string.Equals(g.Key, _tagFilter, StringComparison.OrdinalIgnoreCase), g.Count()))
            .ToList();
        TagBar.ItemsSource = boardTags.Count == 0
            ? []
            : boardTags.Prepend(new TagOption("Tutti", (Avalonia.Media.IBrush)Resources["Muted"]!, _tagFilter is null)).ToList();

        // Archive: the period picked on top narrows both lists (by the date on the card).
        var done = Shown("fatti");
        static string MonthOf(CardView c) => c.Item.Date is { } d ? $"{d:yyyy-MM}" : "";
        bool InPeriod(CardView c, int days) => (days == 0 || c.Item.Date is { } d && today.DayNumber - d.DayNumber < days)
                                               && (_archiveMonth is null || MonthOf(c) == _archiveMonth);
        var archived = done.Concat(Shown("rifiutati")).ToList();
        ArchivePeriods.ItemsSource = ArchivePeriodDays
            .Select(x => new TagOption(x.Label, (Avalonia.Media.IBrush)Resources["Muted"]!, x.Days == _archiveDays && _archiveMonth is null,
                archived.Count(c => (x.Days == 0 || c.Item.Date is { } d && today.DayNumber - d.DayNumber < x.Days))))
            .ToList();
        // The last twelve months with something closed, each with its totals.
        ArchiveMonths.ItemsSource = done.Where(c => c.Item.Date is not null).GroupBy(MonthOf).OrderByDescending(g => g.Key).Take(12)
            .Select(g =>
            {
                var first = g.First().Item.Date!.Value;
                var hours = g.Sum(c => WorkTimer.Hours(c.Item.Worked) ?? 0);
                var spent = g.Sum(c => c.Item.Cost ?? 0);
                return new MonthChip(g.Key, $"{first.ToString("MMM yyyy", Italian)} · {g.Count()}",
                    $"{g.Count()} task chiusi a {first.ToString("MMMM yyyy", Italian)}"
                    + (hours > 0 ? $" · {WorkTimer.Format(TimeSpan.FromHours(hours))} misurate" : "")
                    + (spent > 0 ? $" · {spent.ToString("0.00", Italian)} $ con Claude" : ""),
                    g.Key == _archiveMonth);
            }).ToList();
        DoneList.ItemsSource = done.Where(c => InPeriod(c, _archiveDays)).ToList();
        var cost = columns.FirstOrDefault(c => c.Key == "fatti")?.Items.Sum(i => i.Cost ?? 0) ?? 0;
        var reworks = columns.FirstOrDefault(c => c.Key == "fatti")?.Items.Sum(i => i.Rework) ?? 0;
        DoneSummary.Text = Total("fatti") == 0
            ? "Ancora nessun task chiuso"
            : $"{Total("fatti")} task chiusi · costo Claude {cost.ToString("0.00", Italian)} $ · {reworks} rifacimenti";
        RejectedList.ItemsSource = Shown("rifiutati").Where(c => InPeriod(c, _archiveDays)).ToList();
        RejectedSummary.Text = Total("rifiutati") == 0 ? "Nessuna idea scartata" : $"{Total("rifiutati")} idee scartate: Claude non le riproporrà";

        // Overview: what needs you today, one line each; the counts are on the board and in Andamento.
        RenderAttention(today, Shown, done);
        RenderHealth(today);
        RenderChecks(today);
        var taskIds = _cards.Select(c => c.Item.Id).OfType<string>().ToHashSet(StringComparer.Ordinal);
        StatusList.ItemsSource = (_board?.Status ?? []).Select(s => new StatusView(s.Label, s.Value, taskIds)).ToList();
        StatusPanel.IsVisible = _board?.Status.Count > 0;
        RenderWorkModeOverview();

        // Notes: not while one is edited, replacing the list would change the selection and close the editor.
        // StopEditingNote reloads.
        if (_editedNote is null)
        {
            var notes = filter.Length == 0
                ? _notes
                : _notes.Where(n => n.Note.RelativePath.Contains(filter, StringComparison.CurrentCultureIgnoreCase)
                                    || n.Note.Content.Contains(filter, StringComparison.CurrentCultureIgnoreCase)).ToList();
            _shownNotes = notes;
            _notesFiltered = filter.Length > 0;
            _notesFilter = filter;
            BuildNotesList(NotesList.SelectedItem as NoteView);
        }

        RenderTests(filter);
        Graph.Search = filter;

        // Side bar
        var open = Flow.Active.Sum(Total);
        string Badge(string key) => key switch
        {
            "board" when open > 0 => open.ToString(CultureInfo.InvariantCulture),
            "notes" => _notes.Count.ToString(CultureInfo.InvariantCulture),
            "cleanup" when StaleFiles() is { Count: > 0 } stale => stale.Count.ToString(CultureInfo.InvariantCulture),
            "manualtests" when _manualDocs.Count > 0 => $"{_manualDocs.Count(d => d.IsComplete)}/{_manualDocs.Count}",
            "webtests" when ScriptsList.ItemCount > 0 => ScriptsList.ItemCount.ToString(CultureInfo.InvariantCulture),
            _ when TabsOf(key) is { } tabs => tabs.Select(t => Badge(t.Key)).FirstOrDefault(b => b.Length > 0) ?? "",
            _ => "",
        };

        // One entry per page with tabs, shown while one of its tabs may be (simple mode, work mode, Nascondi).
        _navPages = Views.Where(v => !IsTab(v.Key) && PageAllowed(v.Key)
                                     && (v.Key == NavKeyOf(_view) || !SettingsStore.PageHidden(v.Key)))
            .Select(v => new NavItem(v.Key, v.Label, Badge(v.Key))).Concat(CustomPageNav()).ToList();
        _switchingView = true;
        BuildNav();
        if (IsGeneric(_view))
        {
            _ = RenderPageAsync(_view); // the vault changed, or the filter: the page follows
        }
        _switchingView = false;
        UpdateSubtitle();

        // The item in the side panel, rebuilt with the board.
        if (_selected is { } selected && !_editingCard)
        {
            if (_cards.FirstOrDefault(c => c.SameAs(selected)) is { } again)
            {
                Select(again);
            }
            else if (filter.Length == 0)
            {
                CloseDetail(); // gone from the vault (closed, moved, deleted)
            }
        }
    }

    /// <summary>
    /// Columns share the board's width, never narrower than <see cref="ColumnMinWidth"/> (then it scrolls); empty ones
    /// are narrow strips (<c>EmptyColumnWidth</c>) and leave their room to the others.
    /// </summary>
    private void FitColumns()
    {
        var columns = BoardColumns.ItemsSource as IReadOnlyCollection<ColumnView> ?? [];
        var empty = columns.Count(c => c.IsEmpty);
        var full = columns.Count - empty;
        if (full > 0 && BoardView.Bounds.Width > 0)
        {
            var room = BoardView.Bounds.Width - columns.Count * 10 - empty * EmptyColumnWidth;
            Resources["ColumnWidth"] = Math.Max(ColumnMinWidth, Math.Floor(room / full));
        }
    }

    private const double EmptyColumnWidth = 54;

    private const double ColumnMinWidth = 200;

    private void UpdateSubtitle()
    {
        if (_board is null)
        {
            return;
        }

        var today = DateTime.Today.ToString("dddd d MMMM", Italian);
        ViewSubtitle.Text = _view switch
        {
            "overview" => $"{Greeting()} · {today} · cosa c'è da fare e cosa aspetta te",
            "board" => "Il flusso, da sinistra a destra. Click su una voce per i dettagli e le azioni con Claude.",
            "archive" => "Task chiusi e idee scartate",
            "calendar" => "Scadenze, promemoria e revisioni del mese: trascina una voce su un altro giorno per spostarne la data",
            "manualtests" => "Le checklist da provare a mano: spunta i casi qui, finiscono nel file come - [x]",
            "webtests" => "Gli script del browser e gli screenshot delle verifiche",
            "graph" => $"{Graph.NodeCount} note, {Graph.EdgeCount} collegamenti · rotella per lo zoom, trascina per spostarti, click su una nota per aprirla, tasto destro per collegarla a un'altra",
            _ when IsGeneric(_view) => ViewSubtitle.Text, // set by the page itself
            _ => $"{_notes.Count} note in {_settings.ProjectPath}",
        };
    }

    private string Greeting()
    {
        var hour = DateTime.Now.Hour;
        var hello = hour < 13 ? "Buongiorno" : hour < 18 ? "Buon pomeriggio" : "Buonasera";
        return string.IsNullOrWhiteSpace(_settings.Mentor.UserName) ? hello : $"{hello} {_settings.Mentor.UserName}";
    }

    // ---- Editing ----------------------------------------------------------------------------------------------

    private string FullPath(string relativePath) => Path.Combine(_settings.ProjectPath, relativePath);

    /// <summary>Runs a write to the vault; a refusal (note changed meanwhile) or an I/O error is shown, not thrown.</summary>
    private async Task<bool> WriteAsync(Action write)
    {
        try
        {
            write();
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await Settings.Dialogs.ShowMessageAsync(this, ex.Message);
            return false;
        }
    }

    /// <summary>After an edit: show the result now, plus anything that changed in the vault while editing.</summary>
    private void AfterEdit()
    {
        if (!_editingCard)
        {
            Reload();
        }
    }

    // ---- Obsidian, links, keys --------------------------------------------------------------------------------

    private void OpenInObsidian(string relativePath) => Shell.Open(Links.Obsidian(FullPath(relativePath)));

    private void OnMarkdownLoaded(object? sender, RoutedEventArgs e)
    {
        if (sender is MarkdownView view)
        {
            // Buddy's own links ("task:", "note:") are always handled here: the system has no app for them.
            view.LinkHandler = link => NoteLinks.TaskTarget(link) is { } id ? OpenTask(id) || NoteNotFound(id)
                : NoteLinks.Target(link) is { } target && (OpenInNotesView(target) || NoteNotFound(target));
        }
    }

    /// <summary>A task's link (an ID in a text): its page (board, or archive when closed) with the task selected.</summary>
    private bool OpenTask(string id)
    {
        if (_cards.FirstOrDefault(c => string.Equals(c.Item.Id, id, StringComparison.OrdinalIgnoreCase)) is not { } card)
        {
            return false;
        }

        ShowView(card.Column.Key is "fatti" or "rifiutati" ? "archive" : "board");
        Select(card);
        return true;
    }

    /// <summary>A folder shown short: the home folder as "~", then only its last two parts after "…".</summary>
    internal static string ShortPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return "";
        }

        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var shown = home.Length > 0 && path.StartsWith(home, StringComparison.Ordinal) ? "~" + path[home.Length..] : path;
        var parts = shown.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
        return parts.Length <= 3 ? shown : "…/" + string.Join('/', parts[^2..]);
    }
}
