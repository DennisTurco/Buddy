using System.Collections.ObjectModel;
using System.ComponentModel;
using Buddy.Core.Claude;
using Buddy.Core.Llm;
using Buddy.Core.Repo;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Buddy.Core.Chat;

/// <summary>
/// The single chat thread shared by the local model, Claude and the instant commands. Routes each message,
/// keeps the pet state in sync, tracks the current task (from the git branch) and the pending attachment, and
/// turns Claude's permission prompts into entries with buttons.
/// All mutations of <see cref="Entries"/> happen on the synchronization context captured at construction
/// (the WPF dispatcher), so the UI can bind directly.
/// </summary>
public sealed partial class Conversation : INotifyPropertyChanged, IAsyncDisposable
{
    /// <summary>Closes /aiuto, after the list of commands.</summary>
    private const string HelpFooter = """
        Ctrl+Alt+B (o la scorciatoia impostata) apre la chat con gli appunti allegati; puoi anche trascinare file,
        testo o immagini sul personaggio.
        """;

    private readonly ILogger _log;
    private readonly LocalAssistant _local;
    private readonly ClaudeAuth _auth;
    private readonly AssistantCommands _commands;
    private readonly GitRepo _repo;
    private readonly IOptions<BuddySettings> _options;
    private readonly ClaudeUsage _usage;
    private decimal _sessionCost;
    private readonly SynchronizationContext? _ui;
    private ClaudeSession? _claude;
    private ChatEntry? _claudeAnswer;
    private ChatMode _mode = ChatMode.Local;
    private PetState _petState = PetState.Idle;
    private bool _claudeBusy;
    private long _turnStarted;
    private string _turnRequest = "";
    private Attachment? _pendingAttachment;
    private TaskInfo? _currentTask;

    /// <summary>The clock for timestamps and "today" (a fake one in tests).</summary>
    private readonly TimeProvider _clock;

    private CancellationTokenSource? _happyTimer;

    public Conversation(
        LocalAssistant local,
        ClaudeAuth auth,
        AssistantCommands commands,
        GitRepo repo,
        IOptions<BuddySettings> options,
        ILogger<Conversation>? logger = null,
        ClaudeUsage? usage = null,
        LocalAi? localAi = null,
        Context.SemanticIndex? semantic = null,
        TimeProvider? clock = null)
    {
        _log = logger ?? NullLogger<Conversation>.Instance;
        _clock = clock ?? TimeProvider.System;
        LocalAi = localAi;
        _semantic = semantic;
        _local = local;
        _auth = auth;
        _commands = commands;
        _repo = repo;
        _options = options;
        _usage = usage ?? new ClaudeUsage();
        _ui = SynchronizationContext.Current;
        ChatGrouping.Track(Entries);
        ChatGrouping.Track(SideEntries);
        Entries.CollectionChanged += (_, e) => CloseMentorQuestionWhenAnswered(e.NewItems);
        Commands.IsDisabled = command => _options.Value.Assistant.IsDisabled(command);
        Commands.IsAdvanced = command => _options.Value.Assistant.SimpleMode && SimpleMode.AdvancedCommands.Contains(command);
        RegisterCommands();
    }

    /// <summary>The line for a command switched off in the settings.</summary>
    private static string DisabledText(string command) =>
        $"`{command}` è disattivato: lo riaccendi in Impostazioni → Comandi.";

    /// <summary>The "/" commands: the conversation's, registered here, and the mentor's, registered by it.</summary>
    public CommandRegistry Commands { get; } = new();

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Raised when a Claude answer that took a while is complete (the UI decides whether to notify).</summary>
    public event Action<LongTurnCompleted>? LongTurnCompleted;

    /// <summary>Raised when the mentor posts a message (the UI may notify if the chat is closed).</summary>
    public event Action<string>? MentorPosted;

    /// <summary>Raised when the user described their approach before delegating (task action, approach).</summary>
    public event Action<string, string>? ApproachGiven;

    /// <summary>A task button was pressed (e.g. "/lavora NUSR-1"): the mentor counts what is delegated.</summary>
    public event Action<string>? TaskActionRun;

    private Func<string, Task>? _pendingReply;

    /// <summary>True when the next message (in the chat on screen) answers a question of the mentor.</summary>
    public bool HasPendingReply => (_showingSide ? _sidePendingReply : _pendingReply) is not null;

    /// <summary>Claude or the local model is working: the mentor waits.</summary>
    public bool IsBusy => _claudeBusy || _petState is PetState.Think or PetState.Work or PetState.Alert or PetState.Search or PetState.Route;

    private bool ClaudeBusy
    {
        set
        {
            if (_claudeBusy == value)
            {
                return;
            }

            _claudeBusy = value;
            AnswerStarted = value ? _clock.GetLocalNow() : _localAnswer is null ? null : AnswerStarted;
            MarkWorkActivity();
            Notify(nameof(IsAnswering));
        }
    }

    private CancellationTokenSource? _localAnswer;

    /// <summary>A model is answering (Claude working or the local model streaming): the bubble offers to stop it.</summary>
    public bool IsAnswering => _claudeBusy || _localAnswer is not null || IsRouting;

    /// <summary>The local model is reading a plain message to decide where it goes (see TryRouteAsync).</summary>
    public bool IsRouting { get; private set; }

    /// <summary>
    /// Last time the user worked in the chat with a model (a message to Claude or the local model, or an answer
    /// finishing). The mentor's off-topic messages wait a while after it.
    /// </summary>
    public DateTimeOffset? LastWorkActivity { get; private set; }

    private void MarkWorkActivity() => LastWorkActivity = _clock.GetLocalNow();

    /// <summary>When the current answer started, for the elapsed time shown while waiting.</summary>
    public DateTimeOffset? AnswerStarted { get; private set; }

    /// <summary>Who is answering right now (for the "working" strip).</summary>
    public Speaker? Answering => _claudeBusy ? Speaker.Claude : _localAnswer is not null || IsRouting ? Speaker.Local : null;

    /// <summary>Switches the Ollama model (and local mode); the local chat history is kept.</summary>
    public void SetLocalModel(string model)
    {
        model = model.Trim();
        if (model.Length == 0)
        {
            return;
        }

        _options.Value.Ollama.Model = model;
        Mode = ChatMode.Local;
        AddSystem($"Ora parli con il modello locale · {model}.");
        Notify(nameof(LocalModel));
    }

    /// <summary>Stops the answer in progress: the local stream is cancelled, Claude is interrupted (the session stays).</summary>
    public async Task StopAsync()
    {
        try
        {
            _localAnswer?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // the local answer just finished
        }

        if (_claude is { IsRunning: true } && _claudeBusy)
        {
            await _claude.InterruptAsync();
        }
    }

    /// <summary>Set by the app when a newer build is ready: "/aggiorna" restarts on it.</summary>
    public Action? UpdateRequested { get; set; }

    /// <summary>Set by the app: "/riavvia" closes the buddy and starts it again.</summary>
    public Action? RestartRequested { get; set; }

    /// <summary>Tells in the chat that a newer build of the buddy is ready.</summary>
    public void AnnounceNewerBuild(DateTime built) =>
        AddSystem($"🆕 È pronta una versione più nuova del Buddy (compilata alle {built:HH:mm}): scrivi /aggiorna per riavviare con quella.");

    public void SetThinking(bool thinking) => OnUi(() =>
    {
        if (thinking && _petState is PetState.Idle or PetState.Speak)
        {
            PetState = PetState.Think;
        }
        else if (!thinking && _petState == PetState.Think)
        {
            PetState = PetState.Idle;
        }
    });

    public ObservableCollection<ChatEntry> Entries { get; } = [];

    public ChatMode Mode
    {
        get => _mode;
        private set { _mode = value; Notify(nameof(Mode)); }
    }

    /// <summary>The model chosen last time the app ran, restored at start without a line in the chat.</summary>
    public void RestoreMode(ChatMode mode) => Mode = mode;

    public PetState PetState
    {
        get => _petState;
        private set
        {
            _happyTimer?.Cancel();
            _petState = value;
            Notify(nameof(PetState));
        }
    }

    /// <summary>Attachment that goes with the next message; cleared once sent.</summary>
    public Attachment? PendingAttachment
    {
        get => _pendingAttachment;
        set { _pendingAttachment = value; Notify(nameof(PendingAttachment)); }
    }

    /// <summary>Task of the current git branch, described from the vault.</summary>
    public TaskInfo? CurrentTask
    {
        get => _currentTask;
        private set
        {
            _currentTask = value;
            Notify(nameof(CurrentTask));
            Notify(nameof(TaskActions));
        }
    }

    /// <summary>Buttons for the current task, from the settings' templates with {id} replaced.</summary>
    public IReadOnlyList<string> TaskActions =>
        _currentTask is null
            ? []
            : _options.Value.Assistant.TaskActions.Where(a => !string.IsNullOrWhiteSpace(a)).Select(a => a.Replace("{id}", _currentTask.Id)).ToList();

    /// <summary>Re-reads the branch and the vault; cheap, called when the bubble opens and before each message.</summary>
    public async Task RefreshCurrentTaskAsync()
    {
        var id = await _repo.GetBranchTaskIdAsync();
        var info = _commands.DescribeTask(id);
        if (info?.ToString() != _currentTask?.ToString())
        {
            OnUi(() => CurrentTask = info);
        }
    }

    public async Task SendAsync(string input)
    {
        input = input.Trim();
        var attachment = PendingAttachment;
        if (input.Length == 0 && attachment is null)
        {
            return;
        }

        if (_showingSide)
        {
            await SendSideAsync(input);
            return;
        }

        await RefreshCurrentTaskAsync();
        var (command, rest) = SplitCommand(input);

        if (_pendingReply is { } reply && (command is null || command == "/salta"))
        {
            _pendingReply = null;
            ClearAwaitingReply();
            Notify(nameof(HasPendingReply));
            Add(new ChatEntry(Speaker.User, input));
            if (command != "/salta" && !input.Equals("salta", StringComparison.OrdinalIgnoreCase))
            {
                await reply(input);
            }
            else
            {
                await reply("");
            }

            return;
        }

        if (command is not null && _options.Value.Assistant.IsDisabled(command))
        {
            Instant(input, DisabledText(command));
            return;
        }

        // Guided mode turns /lavora into /guidami; the "manual tests" preference adds "test".
        if (command == "/lavora" && Claude.Behaviors.Rewrite(_options.Value, input) is { } rewritten)
        {
            if (_options.Value.GuidedMode)
            {
                AddSystem($"🎓 Modalità guida: invece di {input} uso {rewritten}, così il codice lo scrivi tu.");
            }

            input = rewritten;
            (command, rest) = SplitCommand(input);
        }

        if (command is not null && Commands.Find(command) is { } registered
            && await RunAsync(registered, new CommandCall(command, rest, input, attachment)))
        {
            return;
        }

        // One of your request templates: its text goes to the model in use, like a typed message.
        if (command is not null && ExpandTemplate(command, rest) is { } expanded)
        {
            if (Mode == ChatMode.Claude)
            {
                await AskClaudeAsync(expanded, attachment);
            }
            else
            {
                await AskLocalAsync(expanded, attachment);
            }

            return;
        }

        try
        {
            await SendOnAsync(input, attachment, command);
        }
        finally
        {
            DropPending(); // a waiting bubble nothing replaced (an error, a message handled without an answer)
            _routedAt = null;
        }
    }

    /// <summary>A message that is not a command of the buddy: routed, then to the local model or Claude.</summary>
    private async Task SendOnAsync(string input, Attachment? attachment, string? command)
    {
        // A plain message: the local model reads it first (an action of the buddy, or a job for Claude).
        if (command is null && await TryRouteAsync(input, attachment))
        {
            return;
        }

        // Any other "/" command is a Claude Code command or skill (e.g. /lavora), which only Claude understands.
        // A typo of a known command ("/chiacchera") is caught here instead of costing a Claude turn.
        var known = Claude.ClaudeSkills.Installed(_options.Value).Concat(Templates.Select(t => t.Name));
        if (command is not null && Commands.Closest(command, known) is { } meant)
        {
            Instant(input, $"Non conosco `{command}`: forse intendevi `{meant}`? (Scrivi `/` per vedere i comandi.)");
            return;
        }

        if (command is not null)
        {
            FeatureUsed?.Invoke(command); // a Claude skill (/lavora…)
            Mode = ChatMode.Claude;
        }

        if (Mode == ChatMode.Claude)
        {
            await AskClaudeAsync(input, attachment);
        }
        else
        {
            await AskLocalAsync(input, attachment);
        }
    }

    private void Instant(string request, string markdown)
    {
        Add(new ChatEntry(Speaker.User, request));
        Add(new ChatEntry(Speaker.Local, markdown));
        SaveToArchive();
    }

    private ChatEntry UserEntry(string text, Attachment? attachment) =>
        new(Speaker.User, attachment is null ? text : $"{text}\n📎 {attachment.Preview}".Trim()) { Images = attachment?.Images ?? [] };

    private async Task AskLocalAsync(string question, Attachment? attachment)
    {
        PendingAttachment = null;
        if (question.Length == 0)
        {
            question = "Spiega brevemente questo allegato.";
        }

        Add(UserEntry(question, attachment));
        var (badge, tip) = TakeRoute();
        var answer = new ChatEntry(Speaker.Local) { IsStreaming = true, Question = question, QuestionAttachment = attachment, RouteBadge = badge, RouteTip = tip };
        Add(answer);
        PetState = PetState.Search; // the notes first; "think" once the words arrive
        answer.WaitingText = "Cerco nelle note…";

        if (attachment?.Images.Count > 0)
        {
            AddSystem("Il modello locale non vede le immagini: per quelle usa Claude (/c).");
        }

        var stop = new CancellationTokenSource();
        _localAnswer = stop;
        AnswerStarted = _routedAt ?? _clock.GetLocalNow(); // from the message's sending, when the router read it first
        _routedAt = null;
        MarkWorkActivity();
        Notify(nameof(IsAnswering));
        try
        {
            var attachmentText = attachment?.ToPromptText(_options.Value.Assistant.MaxAttachmentChars);
            var written = new System.Text.StringBuilder();
            await foreach (var delta in _local.AskAsync(question, _currentTask?.Id, attachmentText, stop.Token))
            {
                if (written.Length == 0)
                {
                    PetState = PetState.Think;
                }

                written.Append(delta);
                OnUi(() => answer.Text += delta);
            }

            // What the answer cites from nowhere (ids, dates, files not in the notes it was given) is pointed out.
            if (_local.LastContext is { } given
                && Context.Grounding.Warning(Context.Grounding.Unsupported(written.ToString(), given.Text, question, _options.Value.TaskIdPattern)) is { } warning)
            {
                OnUi(() => answer.Text += $"\n\n{warning}");
            }

            if (_local.LastContext?.SourcesMarkdown() is { } sources)
            {
                var votes = VoteActions(question, _local.LastContext);
                OnUi(() =>
                {
                    answer.Text += $"\n\n{sources}";
                    answer.Actions = [.. answer.Actions, .. votes];
                });
            }

            OnUi(() => answer.CanEscalate = true);
            PetState = PetState.Idle;
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            OnUi(() =>
            {
                answer.Text = answer.Text.Length == 0 ? "_(interrotto)_" : answer.Text + " …\n\n_(interrotto)_";
                answer.CanEscalate = true;
            });
            PetState = PetState.Idle;
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or TaskCanceledException)
        {
            _log.LogWarning(ex, "Ollama non risponde");
            // 404: Ollama is running but the configured model is not installed.
            var model = _options.Value.Ollama.Model;
            var message = ex is HttpRequestException { StatusCode: System.Net.HttpStatusCode.NotFound }
                ? $"Ollama è avviato ma il modello `{model}` non è installato: scaricalo con `ollama pull {model}` "
                  + "oppure scegline uno installato in Impostazioni → Modelli e percorsi."
                : $"Non riesco a parlare con Ollama ({ex.Message}). È avviato?";
            OnUi(() => answer.Text = message);
            PetState = PetState.Error;
        }
        finally
        {
            OnUi(() =>
            {
                ApplyQuickReplies(answer);
                answer.IsStreaming = false;
            });
            _localAnswer = null;
            stop.Dispose();
            if (!_claudeBusy)
            {
                AnswerStarted = null;
            }

            MarkWorkActivity();
            Notify(nameof(IsAnswering));
            SaveToArchive();
        }
    }

    private void Add(ChatEntry entry) => OnUi(() =>
    {
        if (_pending is { } pending)
        {
            // The message shown early comes back from the path that handles it: it is already there.
            if (entry.Speaker == Speaker.User && !pending.UserShown && entry.Text == pending.User.Text)
            {
                pending.UserShown = true;
                return;
            }

            // Anything else takes the place of the waiting bubble (and of the early message, if it is another one).
            _pending = null;
            Entries.Remove(pending.Answer);
            if (entry.Speaker == Speaker.User && !pending.UserShown)
            {
                Entries.Remove(pending.User);
            }
        }

        Entries.Add(entry);
    });

    /// <summary>
    /// A message shown at once with a waiting bubble, before the slow work that decides who answers it: the
    /// entries added afterwards replace them (see <see cref="Add"/>), so nothing is shown twice.
    /// </summary>
    private sealed class PendingMessage(ChatEntry user, ChatEntry answer)
    {
        public ChatEntry User { get; } = user;

        public ChatEntry Answer { get; } = answer;

        /// <summary>The path that handled the message has added its own copy of it (skipped).</summary>
        public bool UserShown { get; set; }
    }

    private PendingMessage? _pending;

    private void ShowPending(string input, string waiting) => OnUi(() =>
    {
        var pending = new PendingMessage(new ChatEntry(Speaker.User, input),
            new ChatEntry(Speaker.Local) { IsStreaming = true, WaitingText = waiting });
        _pending = pending;
        Entries.Add(pending.User);
        Entries.Add(pending.Answer);
    });

    /// <summary>The message was handled without a new entry: the waiting bubble goes, the message stays.</summary>
    private void DropPending() => OnUi(() =>
    {
        if (_pending is { } pending)
        {
            _pending = null;
            Entries.Remove(pending.Answer);
        }
    });

    private PhraseSettings Phrases => _options.Value.Phrases;

    private void AddSystem(string text)
    {
        if (!string.IsNullOrWhiteSpace(text))
        {
            Add(new ChatEntry(Speaker.System, text));
        }
    }

    /// <summary>Adds the configured greeting, if any; called once at startup.</summary>
    public void Greet()
    {
        AddSystem(Phrases.Greeting);
        if (_options.Value.GuidedMode)
        {
            AddSystem("🎓 Modalità guida attiva per questo progetto: Claude ti guida e rivede il tuo codice, ma non lo modifica.");
        }

        if (WorkModes.Normalize(_options.Value.WorkMode) == WorkModes.Strategy)
        {
            AddSystem("🧭 Modalità strategia attiva per questo progetto: Claude ragiona con te su obiettivi, scelte e rischi (si cambia in alto nella finestra del progetto).");
        }

        // Something to pick up again: offer it right away (the summary itself is built only when asked).
        if (Archive?.List(1).Count > 0)
        {
            Suggest("Vuoi riprendere da dove eri rimasto?", new ChatAction("↩ Dove ero rimasto?", "/riprendi",
                "Ultima conversazione, modifiche da committare e test manuali del task"));
        }
    }

    private void Notify(string name) => OnUi(() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name)));

    private void OnUi(Action action)
    {
        if (_ui is null || SynchronizationContext.Current == _ui)
        {
            action();
        }
        else
        {
            _ui.Post(_ => action(), null);
        }
    }

    public async ValueTask DisposeAsync()
    {
        SaveToArchive();
        await CloseClaudeAsync();
    }
}

public sealed record LongTurnCompleted(string Request, string? Answer, bool Success, TimeSpan Elapsed);
