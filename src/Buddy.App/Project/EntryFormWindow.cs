using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Buddy.Core.Vault;

using Buddy.App.Chat;

namespace Buddy.App.Project;

/// <summary>
/// "＋" on a board column: an appunto (title, details, tags) or a card for Da fare (with "⏸ In attesa" for a task on
/// hold) or Da controllare, with the same fields Claude writes (priority, estimate, Fatto quando, Come testare…). The
/// result is turned into the note's format by <see cref="BoardEntries"/>. "✏ Modifica" on a card opens the same form
/// filled in with the item (<see cref="BoardEdits"/>), with "Salva" instead of "Aggiungi".
/// </summary>
public sealed class EntryFormWindow : Window
{
    private readonly string _kind;
    private readonly bool _editing;
    private readonly CheckBox _waiting = new() { Content = "⏸ In attesa: deciso, ma non per ora", Margin = new Thickness(0, 8, 0, 0) };
    private readonly StackPanel _waitingFields = new() { Spacing = 2 };
    private readonly TextBox _note = Box("Il testo dopo « — » nella voce (es. Dubbio: …)");
    private readonly TextBox _title = Box("Titolo breve");

    internal TextBox TitleBox => _title;

    internal TextBox DoneWhenBox => _doneWhen;

    internal IReadOnlyList<ToggleButton> TagButtons => _tagButtons;
    private readonly TextBox _details = Box("Scrivi liberamente: ogni riga diventa una riga dell'appunto", multiline: true);
    private readonly TextBox _id;
    private readonly ComboBox _priority = new() { ItemsSource = BoardEntries.Priorities, SelectedIndex = 1, MinWidth = 80 };

    /// <summary>"—" in the priority list when editing: an item without priority keeps having none.</summary>
    private const string NoPriority = "—";
    private readonly TextBox _estimate = new() { Text = "1h", Width = 80, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly TextBox _type = Box("Facoltativo: uno dei tipi della Scheda progetto");
    private readonly TextBox _goal = Box("Facoltativo: a quale obiettivo del progetto serve");

    internal TextBox GoalBox => _goal;
    private readonly TextBox _context = Box("Link a una nota o una frase (anche la descrizione, se la incolli)", multiline: true);
    private readonly Button _assist = new() { Classes = { "small" }, VerticalAlignment = VerticalAlignment.Center, IsVisible = false, Margin = new Thickness(0, 0, 6, 0) };
    private Dictionary<TextBox, string?>? _beforeAssist;
    private Buddy.Core.Llm.LocalAi? _localAi;
    private readonly TextBox _where = Box("File e punti di ingresso, se li sai");
    private readonly TextBox _doneWhen = Box("Risultato concreto e verificabile", multiline: true);
    private readonly TextBox _assignedBy = Box("Chi ha assegnato il task");
    private readonly TextBox _waitingFor = Box("Es. rilascio 2.0, risposta di Persona A");
    private readonly CalendarDatePicker _until = new() { SelectedDate = DateTime.Today.AddDays(14), Margin = new Thickness(0, 4) };
    private readonly TextBox _changed = Box("Cosa è cambiato", multiline: true);
    private readonly TextBox _files = Box("File toccati");
    private readonly TextBox _howToTest = Box("1. apri X  2. fai Y  3. deve succedere Z", multiline: true);
    private readonly TextBox _commit = Box("feat: …");
    private readonly TextBox _otherTags = Box("Altri tag, separati da virgola");
    private readonly List<ToggleButton> _tagButtons = [];
    private readonly TextBlock _error = new() { Foreground = Brushes.IndianRed, TextWrapping = TextWrapping.Wrap, IsVisible = false };
    private NewEntry? _result;

    /// <param name="kind">The form: appunti, todo, attesa (todo with "In attesa" ticked) or controllare.</param>
    /// <param name="nextId">The id used when the ID field is left empty.</param>
    /// <param name="knownTags">The common tags plus those already used on the board.</param>
    /// <param name="existing">When editing: the item as an entry (<see cref="BoardEdits.ToEntry"/>), shown in the fields.</param>
    /// <param name="canWait">Whether "In attesa" is offered (not for an idea of Da valutare).</param>
    /// <param name="goals">The project's goals, offered as buttons that fill the Obiettivo field of a task.</param>
    /// <param name="prefill">A new item started from something already written (an appunto made a task): its fields filled in.</param>
    public EntryFormWindow(string kind, string nextId, IEnumerable<string> knownTags, NewEntry? existing = null, bool canWait = true,
        IReadOnlyList<string>? goals = null, NewEntry? prefill = null)
    {
        _kind = kind == "attesa" ? "todo" : kind;
        _editing = existing is not null;
        _id = Box($"Vuoto = {nextId} (o la chiave del tracker)");
        var editName = existing is { Id.Length: > 0 } ? existing.Id : existing?.Title;
        Title = (_editing, kind) switch
        {
            (true, _) => $"Modifica {editName}",
            (_, "appunti") => "Nuovo appunto",
            (_, "attesa") => "Nuovo task in attesa ⏸",
            (_, "controllare") => "Nuova voce da controllare",
            _ => "Nuovo task",
        };
        Width = 560;
        SizeToContent = SizeToContent.Height;
        MaxHeight = 860;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Classes.Add("form");
        Appearance.Form(this);

        var form = new StackPanel { Spacing = 2 };
        // The fields used now and then go in "Altri campi", folded: the form starts with what a card needs.
        var more = new StackPanel { Spacing = 2 };
        if (kind != "appunti")
        {
            Add(more, "ID", _id);
        }

        Add(form, "Titolo *", _title);
        if (existing is { Note.Length: > 0 })
        {
            Add(form, "Nota", _note);
        }

        switch (_kind)
        {
            case "appunti":
                Add(form, "Dettagli", _details);
                break;
            case "todo":
                if (canWait)
                {
                    form.Children.Add(_waiting);
                    Add(_waitingFields, "In attesa di", _waitingFor);
                    Add(_waitingFields, "Oppure fino al", _until);
                    _waitingFields.Children.Add(new TextBlock { Classes = { "hint" }, Text = "Se scrivi cosa aspetta, la data non viene usata." });
                    form.Children.Add(_waitingFields);
                    _waitingFields.IsVisible = false;
                    _waiting.IsCheckedChanged += (_, _) => _waitingFields.IsVisible = _waiting.IsChecked == true;
                    if (kind == "attesa")
                    {
                        _priority.SelectedIndex = 2;
                        _waiting.IsChecked = true;
                    }
                }

                if (!_editing)
                {
                    form.Children.Add(Templates());
                }

                Add(form, "Priorità e stima", PriorityAndEstimate());
                Add(form, "Scadenza", _deadline);
                Add(form, "Fatto quando", _doneWhen);
                // Not required, but said while empty: without it a task has no end, for you or for Claude.
                var noEnd = new TextBlock
                {
                    Classes = { "hint" }, Foreground = Brushes.Goldenrod, TextWrapping = TextWrapping.Wrap,
                    Text = "Senza «Fatto quando» né tu né Claude sapete quando il task è finito: una riga basta.",
                };
                _doneWhen.TextChanged += (_, _) => noEnd.IsVisible = string.IsNullOrWhiteSpace(_doneWhen.Text);
                form.Children.Add(noEnd);
                Add(form, "Contesto", _context);
                Add(form, "Obiettivo", _goal);
                if (goals is { Count: > 0 })
                {
                    var picks = new WrapPanel { Margin = new Thickness(0, 4, 0, 4) };
                    foreach (var goal in goals)
                    {
                        // On when the field names it: one click picks it, another clears it.
                        var pick = new ToggleButton { Content = Icons.Label("🎯 " + goal), Classes = { "small" }, Margin = new Thickness(0, 0, 6, 6) };
                        pick.Click += (_, _) => _goal.Text = _goal.Text?.Trim() == goal ? "" : goal;
                        _goal.TextChanged += (_, _) => pick.IsChecked = string.Equals(_goal.Text?.Trim(), goal, StringComparison.CurrentCultureIgnoreCase);
                        picks.Children.Add(pick);
                    }

                    form.Children.Add(picks);
                }

                Add(form, "Task padre", _parent);
                form.Children.Add(_parentHint);
                Add(more, "Dove", _where);
                Add(more, "Assegnato da", _assignedBy);
                Add(more, "Tipo", _type);
                break;
            case "controllare":
                Add(form, "Cambiato", _changed);
                Add(form, "Come testare", _howToTest);
                Add(more, "File", _files);
                Add(more, "Commit", _commit);
                break;
        }

        var tags = new WrapPanel();
        foreach (var tag in knownTags.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var button = new ToggleButton
            {
                Content = tag,
                Margin = new Thickness(0, 0, 6, 6),
                Padding = new Thickness(10, 3),
                FontSize = TextSize.Body,
                CornerRadius = new CornerRadius(10),
                BorderBrush = Tags.Brush(tag),
                BorderThickness = new Thickness(2),
            };
            _tagButtons.Add(button);
            tags.Children.Add(button);
        }

        Add(form, "Tag", tags);
        form.Children.Add(_otherTags);
        if (more.Children.Count > 0)
        {
            _more.Content = more;
            _more.Header = _kind == "controllare" ? "Altri campi: ID, file, commit" : "Altri campi: ID, dove, assegnato da, tipo";
            form.Children.Add(_more);
        }

        form.Children.Add(_error);

        var create = new Button { Content = _editing ? "Salva" : "Aggiungi", IsDefault = true, Margin = new Thickness(0, 0, 6, 0) };
        ToolTip.SetTip(create, "Ctrl+Invio");
        var cancel = new Button { Content = "Annulla", IsCancel = true };
        create.Click += (_, _) => Confirm();
        cancel.Click += (_, _) => Close();
        var buttons = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
        var right = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        right.Children.Add(create);
        right.Children.Add(cancel);
        if (_editing)
        {
            // Everything the form does not show (Accordi, Costo, links…) stays as it is; the text is there for the rest.
            var raw = new Button { Content = Icons.Label("📝 Modifica il testo"), Classes = { "small" }, VerticalAlignment = VerticalAlignment.Center };
            ToolTip.SetTip(raw, "Apre la voce come testo markdown, con tutte le sue righe");
            raw.Click += (_, _) =>
            {
                RawRequested = true;
                Close();
            };
            DockPanel.SetDock(raw, Dock.Left);
            buttons.Children.Add(raw);
        }

        _assist.Content = Icons.Label("✨ Sistema");
        ToolTip.SetTip(_assist, "Il modello locale riordina il testo incollato (righe spezzate, elenchi) e lo divide nei campi");
        _assist.Click += async (_, _) => await AssistAsync();
        DockPanel.SetDock(_assist, Dock.Left);
        buttons.Children.Add(_assist);
        buttons.Children.Add(right);

        var root = new DockPanel { Margin = new Thickness(18, 14) };
        DockPanel.SetDock(buttons, Dock.Bottom);
        root.Children.Add(buttons);
        root.Children.Add(new ScrollViewer { Content = form, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
        Content = root;

        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                Close();
            }
            else if (e.Key == Key.Enter && e.KeyModifiers.HasFlag(KeyModifiers.Control))
            {
                e.Handled = true;
                Confirm();
            }
        };
        Opened += (_, _) =>
        {
            Settings.Dialogs.Blend(_more);
            // Suggestions while typing: names from Persone, [[note titles]], the types already on the board.
            Completion.Attach(_assignedBy, People, null);
            Completion.Attach(_type, Types, null);
            foreach (var box in new[] { _details, _doneWhen, _context, _where, _changed, _howToTest })
            {
                Completion.Attach(box, null, NoteTitles);
            }

            _opened = Signature;
            _title.Focus();
        };

        // Closing with changes (Esc, Annulla, ✕): asked first, so a slip does not lose what was written.
        Closing += async (_, e) =>
        {
            if (_result is not null || _leaving || RawRequested || _opened is null || Signature == _opened)
            {
                return;
            }

            e.Cancel = true;
            if (await Settings.Dialogs.ConfirmAsync(this, "Chiudere senza salvare? Quello che hai scritto si perde.", "Chiudi senza salvare"))
            {
                _leaving = true;
                Close();
            }
        };

        if (existing is null && prefill is not null)
        {
            Fill(prefill);
            Title = "Nuovo task dall'appunto";
        }

        if (existing is not null)
        {
            Fill(existing);
            // A field of "Altri campi" already filled in: shown, not hidden behind the fold.
            _more.IsExpanded = more.Children.OfType<TextBox>().Any(b => !string.IsNullOrWhiteSpace(b.Text) && b != _id);
        }
    }

    /// <summary>
    /// "Task padre": typed text filters the open tasks by ID and title (every word, in any order); empty means none.
    /// </summary>
    private readonly AutoCompleteBox _parent = new()
    {
        Margin = new Thickness(0, 4),
        MinimumPrefixLength = 0,
        MaxDropDownHeight = 280,
        FilterMode = AutoCompleteFilterMode.Custom,
        ItemFilter = (search, item) => item is ParentChoice choice && ParentChoice.Matches(choice, search),
        Watermark = "Cerca per ID o titolo · vuoto = task a sé",
    };

    private readonly TextBlock _parentHint = new() { Classes = { "hint" }, TextWrapping = TextWrapping.Wrap, IsVisible = false };

    private IReadOnlyList<ParentChoice> _choices = [];

    /// <summary>The parent the item had when the form was filled in, picked once the choices are known.</summary>
    private string _parentId = "";

    /// <summary>The caller gave the choices: until then the item keeps the parent it had.</summary>
    private bool _choicesSet;

    /// <summary>
    /// The open tasks this one can be a subtask of ([parte:: ID]): one level only, so tasks that are subtasks
    /// themselves are not offered (the caller leaves them out, with the item itself).
    /// </summary>
    public IReadOnlyList<ParentChoice> ParentChoices
    {
        init
        {
            var choices = value.ToList();
            // A parent no longer open (closed, renamed) stays shown, so saving does not drop it silently.
            if (_parentId.Length > 0 && !choices.Any(c => string.Equals(c.Id, _parentId, StringComparison.OrdinalIgnoreCase)))
            {
                choices.Add(new ParentChoice(_parentId, "non è sulla bacheca"));
            }

            _choices = choices;
            _parent.ItemsSource = choices;
            _choicesSet = true;
            _parent.Text = choices.FirstOrDefault(c => string.Equals(c.Id, _parentId, StringComparison.OrdinalIgnoreCase))?.ToString() ?? "";
            // Focused with nothing typed: the whole list, to pick from without knowing what to search.
            _parent.GotFocus += (_, _) =>
            {
                if (string.IsNullOrWhiteSpace(_parent.Text) && _parent.IsEnabled)
                {
                    _parent.IsDropDownOpen = true;
                }
            };
        }
    }

    /// <summary>The task has subtasks of its own: it cannot become one (subtasks go one level deep).</summary>
    public bool HasSubtasks
    {
        init
        {
            if (value && _parentId.Length == 0)
            {
                _parent.IsEnabled = false;
                _parentHint.Text = "Ha già dei sottotask: non può diventare a sua volta un sottotask.";
                _parentHint.IsVisible = true;
            }
        }
    }

    /// <summary>The names of the Persone page, suggested in "Assegnato da".</summary>
    public IReadOnlyList<string>? People { get; init; }

    /// <summary>The project's note titles, suggested after "[[" in the text fields.</summary>
    public IReadOnlyList<string>? NoteTitles { get; init; }

    /// <summary>The types already written on the board's cards, suggested in "Tipo".</summary>
    public IReadOnlyList<string>? Types { get; init; }

    private readonly Expander _more = new() { Margin = new Thickness(0, 12, 0, 0), HorizontalAlignment = HorizontalAlignment.Stretch };

    /// <summary>What the form held when it opened, to tell whether closing loses anything.</summary>
    private string? _opened;

    private bool _leaving;

    private string Signature => System.Text.Json.JsonSerializer.Serialize(Entry) + Deadline;

    private readonly CalendarDatePicker _deadline = new() { PlaceholderText = "Facoltativa", Margin = new Thickness(0, 4), HorizontalAlignment = HorizontalAlignment.Left, MinWidth = 180 };

    /// <summary>The task's deadline ([scadenza:: …]), written by the caller; set it to show the card's own when editing.</summary>
    public DateOnly? Deadline
    {
        get => _deadline.SelectedDate is { } day ? DateOnly.FromDateTime(day) : null;
        init => _deadline.SelectedDate = value?.ToDateTime(TimeOnly.MinValue);
    }

    /// <summary>A new task's starting points: what a bug, a feature or an analysis usually needs, to fill in.</summary>
    private static readonly (string Label, string Tag, string Estimate, string DoneWhen, string Context)[] CardTemplates =
    [
        ("🐞 Bug", "bug", "2h", "- il caso che falliva ora funziona\n- un test lo copre", "Come riprodurlo:\nCosa succede:\nCosa dovrebbe succedere:"),
        ("✨ Funzionalità", "feature", "4h", "- l'utente può …\n- documentato dove serve", "Per chi e perché:"),
        ("🔍 Analisi", "analisi", "2h", "- c'è una nota in Analisi con la proposta e le alternative\n- la decisione è registrata", "La domanda a cui rispondere:"),
    ];

    /// <summary>"Modello": one click fills the empty fields with a template (what is written already stays).</summary>
    private Control Templates()
    {
        var row = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
        row.Children.Add(new TextBlock { Text = "Modello", FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 6) });
        foreach (var (label, tag, estimate, doneWhen, context) in CardTemplates)
        {
            var button = new Button { Content = Icons.Label(label), Classes = { "small" }, Margin = new Thickness(0, 0, 6, 6) };
            button.Click += (_, _) =>
            {
                if (string.IsNullOrWhiteSpace(_doneWhen.Text))
                {
                    _doneWhen.Text = doneWhen;
                }

                if (string.IsNullOrWhiteSpace(_context.Text))
                {
                    _context.Text = context;
                }

                _estimate.Text = estimate;
                if (_tagButtons.FirstOrDefault(b => string.Equals((string)b.Content!, tag, StringComparison.OrdinalIgnoreCase)) is { } toggle)
                {
                    toggle.IsChecked = true;
                }
            };
            row.Children.Add(button);
        }

        return row;
    }

    /// <summary>
    /// The priority as three buttons (one click, the chosen one lit) and the estimate with its usual values; the
    /// drop-down stays the model behind the buttons.
    /// </summary>
    private Control PriorityAndEstimate()
    {
        var row = new WrapPanel { Margin = new Thickness(0, 4) };
        var buttons = new List<ToggleButton>();
        void Sync()
        {
            foreach (var b in buttons)
            {
                b.IsChecked = Equals(_priority.SelectedItem, b.Tag);
            }
        }

        foreach (var priority in BoardEntries.Priorities)
        {
            var button = new ToggleButton { Content = priority, Tag = priority, Classes = { "small" }, MinWidth = 40, Margin = new Thickness(0, 0, 4, 4) };
            ToolTip.SetTip(button, priority switch { "P1" => "Alta: prima delle altre", "P3" => "Bassa: quando c'è tempo", _ => "Normale" });
            button.Click += (_, _) =>
            {
                // Clicking the lit one again clears it, when editing (an item may have no priority).
                _priority.SelectedItem = _editing && Equals(_priority.SelectedItem, priority) ? NoPriority : priority;
                Sync();
            };
            buttons.Add(button);
            row.Children.Add(button);
        }

        _priority.SelectionChanged += (_, _) => Sync();
        Sync();

        row.Children.Add(new Border { Width = 14 });
        _estimate.Margin = new Thickness(0, 0, 4, 4);
        row.Children.Add(_estimate);
        foreach (var estimate in new[] { "30m", "1h", "2h", "4h", "1g" })
        {
            var pick = new Button { Content = estimate, Classes = { "small" }, Margin = new Thickness(0, 0, 4, 4) };
            pick.Click += (_, _) => _estimate.Text = estimate;
            row.Children.Add(pick);
        }

        return row;
    }

    /// <summary>The local model, for "✨ Sistema" (shown only with it, and not for the review form).</summary>
    public Buddy.Core.Llm.LocalAi? LocalAi
    {
        get => _localAi;
        set
        {
            _localAi = value;
            _assist.IsVisible = value is { Settings.FormAssist: true } && _kind != "controllare";
        }
    }

    /// <summary>The fields "✨ Sistema" reads and rewrites, for this form.</summary>
    private TextBox[] AssistFields => _kind == "appunti" ? [_title, _details] : [_title, _doneWhen, _context, _where];

    /// <summary>
    /// "✨ Sistema": what is written in the form (often pasted from Jira or a PDF) goes to the local model, which joins
    /// broken lines and splits it into the fields; "↶ Ripristina" puts the text back as it was.
    /// </summary>
    internal async Task AssistAsync()
    {
        if (_beforeAssist is { } before)
        {
            foreach (var (box, text) in before)
            {
                box.Text = text;
            }

            _beforeAssist = null;
            _assist.Content = Icons.Label("✨ Sistema");
            return;
        }

        if (LocalAi is null)
        {
            return;
        }

        var source = string.Join("\n\n", AssistFields.Where(b => !string.IsNullOrWhiteSpace(b.Text))
            .Select(b => b == _title ? $"Titolo: {b.Text}" : b.Text!.Trim()));
        if (source.Length == 0)
        {
            ShowError("Incolla o scrivi prima il testo della card.");
            return;
        }

        _assist.IsEnabled = false;
        _assist.Content = Icons.Label("⏳ Sistemo…");
        _error.IsVisible = false;
        try
        {
            if (await LocalAi.DraftCardAsync(source) is not { } draft)
            {
                ShowError("Il modello locale non ha risposto (Ollama è avviato?).");
                return;
            }

            _beforeAssist = AssistFields.ToDictionary(b => b, b => b.Text);
            Put(_title, draft.Title);
            if (_kind == "appunti")
            {
                Put(_details, Join(draft.Details, draft.DoneWhen.Length > 0 ? "Fatto quando:\n" + draft.DoneWhen : "", draft.Context, draft.Where));
            }
            else
            {
                Put(_doneWhen, draft.DoneWhen);
                Put(_context, Join(draft.Context, draft.Details));
                Put(_where, draft.Where);
                if (draft.Priority.Length > 0 && _priority.ItemsSource is IEnumerable<string> priorities && priorities.Contains(draft.Priority))
                {
                    _priority.SelectedItem = draft.Priority;
                }

                if (draft.Estimate.Length > 0)
                {
                    _estimate.Text = draft.Estimate;
                }
            }

            foreach (var tag in draft.Tags)
            {
                if (_tagButtons.FirstOrDefault(b => string.Equals((string)b.Content!, tag, StringComparison.OrdinalIgnoreCase)) is { } button)
                {
                    button.IsChecked = true;
                }
            }
        }
        finally
        {
            _assist.IsEnabled = true;
            _assist.Content = Icons.Label(_beforeAssist is null ? "✨ Sistema" : "↶ Ripristina");
        }
    }

    /// <summary>A field the model left empty keeps what it had; a filled one is replaced.</summary>
    private static void Put(TextBox box, string text)
    {
        if (text.Trim().Length > 0)
        {
            box.Text = text.Trim();
        }
    }

    private static string Join(params string[] parts) => string.Join("\n\n", parts.Where(p => p.Trim().Length > 0).Select(p => p.Trim()));

    private void ShowError(string text)
    {
        _error.Text = text;
        _error.IsVisible = true;
    }

    /// <summary>"📝 Modifica il testo" was chosen: the caller opens the item as markdown instead.</summary>
    public bool RawRequested { get; private set; }

    private void Fill(NewEntry entry)
    {
        _id.Text = entry.Id;
        _id.IsReadOnly = true;
        _title.Text = entry.Title;
        _note.Text = entry.Note;
        _details.Text = entry.Details;
        _priority.ItemsSource = BoardEntries.Priorities.Prepend(NoPriority).ToList();
        _priority.SelectedItem = BoardEntries.Priorities.Contains(entry.Priority) ? entry.Priority : NoPriority;
        _estimate.Text = entry.Estimate;
        _type.Text = entry.Type;
        _goal.Text = entry.Goal;
        _parentId = entry.Parent;
        _context.Text = entry.Context;
        _where.Text = entry.Where;
        _doneWhen.Text = entry.DoneWhen;
        _assignedBy.Text = entry.AssignedBy;
        _waiting.IsChecked = entry.Waiting;
        _waitingFor.Text = entry.WaitingFor;
        if (entry.Until is { } until)
        {
            _until.SelectedDate = until.ToDateTime(TimeOnly.MinValue);
        }

        _changed.Text = entry.Changed;
        _files.Text = entry.Files;
        _howToTest.Text = entry.HowToTest;
        _commit.Text = entry.Commit;
        foreach (var button in _tagButtons)
        {
            button.IsChecked = entry.Tags.Contains((string)button.Content!, StringComparer.OrdinalIgnoreCase);
        }

        _otherTags.Text = string.Join(", ", entry.Tags.Where(t => !_tagButtons.Any(b => string.Equals((string)b.Content!, t, StringComparison.OrdinalIgnoreCase))));
    }

    /// <summary>What was filled in, or null if cancelled.</summary>
    public async Task<NewEntry?> ShowAndWaitAsync(Window owner)
    {
        await ShowDialog(owner);
        return _result;
    }

    /// <summary>The entry as filled in so far (also what "Aggiungi" returns).</summary>
    internal NewEntry Entry => new()
    {
        Id = Text(_id),
        Title = Text(_title),
        Details = _details.Text ?? "",
        Tags = _tagButtons.Where(b => b.IsChecked == true).Select(b => (string)b.Content!)
            .Concat(BoardEntries.ParseTags(_otherTags.Text ?? ""))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
        Priority = _priority.SelectedItem as string is { } priority ? (priority == NoPriority ? "" : priority) : _editing ? "" : "P2",
        Note = Text(_note),
        Estimate = Text(_estimate),
        Type = Text(_type),
        Goal = Text(_goal),
        Parent = _kind == "todo" && _choicesSet ? PickedParent() ?? _parentId : _parentId,
        Context = _context.Text?.Trim() ?? "",
        Where = Text(_where),
        DoneWhen = _doneWhen.Text ?? "",
        AssignedBy = Text(_assignedBy),
        Waiting = _kind == "todo" && _waiting.IsChecked == true,
        WaitingFor = _waiting.IsChecked == true ? Text(_waitingFor) : "",
        Until = _waiting.IsChecked == true && _until.SelectedDate is { } until ? DateOnly.FromDateTime(until) : null,
        Changed = _changed.Text ?? "",
        Files = Text(_files),
        HowToTest = _howToTest.Text ?? "",
        Commit = Text(_commit),
    };

    internal void Confirm()
    {
        if (Text(_title).Length == 0)
        {
            _error.Text = "Scrivi un titolo.";
            _error.IsVisible = true;
            _title.Focus();
            return;
        }

        if (_kind == "todo" && _choicesSet && PickedParent() is null)
        {
            ShowError("«Task padre»: scegli un task dall'elenco, oppure svuota il campo.");
            _parent.Focus();
            return;
        }

        _result = Entry;
        Close();
    }

    private static string Text(TextBox box) => box.Text?.Trim() ?? "";

    private static TextBox Box(string placeholder, bool multiline = false) => new()
    {
        PlaceholderText = placeholder,
        AcceptsReturn = multiline,
        TextWrapping = multiline ? TextWrapping.Wrap : TextWrapping.NoWrap,
        // A long text grows the box (up to a point) instead of hiding in a small scroll.
        MinHeight = multiline ? 64 : 0,
        MaxHeight = multiline ? 220 : double.PositiveInfinity,
        VerticalContentAlignment = multiline ? VerticalAlignment.Top : VerticalAlignment.Center,
    };

    private static void Add(Panel form, string label, Control control)
    {
        form.Children.Add(new TextBlock { Text = label, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 8, 0, 0) });
        form.Children.Add(control);
    }

    /// <summary>A task offered in "Task padre": its ID and title; <see cref="None"/> for no parent.</summary>
    /// <summary>
    /// The parent as written in the field: "" when empty, the ID of the chosen task (picked from the list, or its ID
    /// typed as is), null when the text names no open task.
    /// </summary>
    internal string? PickedParent()
    {
        var text = _parent.Text?.Trim() ?? "";
        if (text.Length == 0)
        {
            return "";
        }

        if (_parent.SelectedItem is ParentChoice picked && picked.ToString() == text)
        {
            return picked.Id;
        }

        return _choices.FirstOrDefault(c => c.ToString() == text || string.Equals(c.Id, text, StringComparison.OrdinalIgnoreCase))?.Id;
    }

    internal AutoCompleteBox ParentBox => _parent;

    /// <summary>A task offered in "Task padre": its ID and title, shown and searched as "T-004 · Titolo".</summary>
    public sealed record ParentChoice(string Id, string Title)
    {
        public override string ToString() => $"{Id} · {Title}";

        /// <summary>Every word typed is in the ID or the title, in any order, ignoring case.</summary>
        public static bool Matches(ParentChoice choice, string? search) =>
            (search ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(w => w != "·")
                .All(w => choice.ToString().Contains(w, StringComparison.CurrentCultureIgnoreCase));
    }

    private static StackPanel Pair(Control first, Control second)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 4) };
        row.Children.Add(first);
        row.Children.Add(second);
        return row;
    }
}
