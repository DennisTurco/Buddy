using System.Text.Json;
using Buddy.Core.Chat;
using Buddy.Core.Claude;
using Buddy.Core.Repo;
using Buddy.Core.Vault;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Buddy.Core.Mentor;

/// <summary>What the mentor needs to know about the user's activity at the PC.</summary>
public interface IActivityMonitor
{
    /// <summary>Continuous time the user has been active at the PC (no idle gap of a few minutes).</summary>
    TimeSpan ContinuousActivity { get; }

    /// <summary>Why the user should not be interrupted right now (in a call, full screen…), or null.</summary>
    string? BusyReason { get; }
}

/// <summary>
/// Runs the mentor: every minute asks <see cref="MentorSchedule"/> what is due and posts it in the chat; answers are
/// written to the journal by Claude (<see cref="ClaudeOneShot"/>), which also replies as a mentor.
/// Also handles the manual commands (/checkin, /checkout, /pillola, /ripasso, /chiacchiera, /retro, /focus,
/// /andamento) and keeps the weekly counters shown in the trends.
/// </summary>
public sealed partial class MentorService : IDisposable
{
    /// <summary>Closes /mentore, after the list of the mentor's commands.</summary>
    private const string CommandsFooter = "Pillole, ripassi e chiacchierate stanno in una chat a parte (☕ in alto), fuori da quella di lavoro.";

    private static readonly string DefaultStatePath =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Buddy", "mentor-state.json");

    /// <summary>Where the schedule and the counters are kept (a test passes its own file).</summary>
    private readonly string StatePath;

    private readonly Conversation _conversation;
    private readonly ClaudeOneShot _claude;
    private readonly VaultIndex _vault;
    private readonly GitRepo _repo;
    private readonly IActivityMonitor _activity;
    private readonly TimeProvider _clock;
    private readonly BuddySettings _settings;
    private readonly ILogger _log;
    private readonly MentorSchedule _schedule;
    private readonly MentorState _state;
    private readonly Random _random = new();
    private readonly SemaphoreSlim _busy = new(1, 1);
    private ITimer? _timer;
    private DateTime? _focusUntil;
    private string? _lastBusyReason;

    public MentorService(
        Conversation conversation,
        ClaudeOneShot claude,
        VaultIndex vault,
        GitRepo repo,
        IActivityMonitor activity,
        TimeProvider clock,
        IOptions<BuddySettings> options,
        ILogger<MentorService>? logger = null,
        string? statePath = null,
        FeatureUsage? usage = null)
    {
        StatePath = statePath ?? DefaultStatePath;
        _usage = usage ?? new FeatureUsage(null);
        _conversation = conversation;
        _claude = claude;
        _vault = vault;
        _repo = repo;
        _activity = activity;
        _clock = clock;
        _settings = options.Value;
        _log = logger ?? NullLogger<MentorService>.Instance;
        _schedule = new MentorSchedule(_settings.Mentor);
        _state = LoadState();

        RegisterCommands();
        RegisterCareCommands();
        _conversation.ApproachGiven += (action, approach) => _ = SaveApproachAsync(action, approach);
        _conversation.TaskActionRun += OnTaskDelegated;
        _conversation.ConversationClosed += OnConversationClosed;
        _conversation.FeatureUsed += command => _usage.Record(command, DateOnly.FromDateTime(Now));
    }

    private MentorSettings Settings => _settings.Mentor;

    private bool HasJournal => Directory.Exists(Settings.JournalPath);

    private DateTime Now => _clock.GetLocalNow().DateTime;

    private string Today => Now.ToString("yyyy-MM-dd (dddd)", System.Globalization.CultureInfo.GetCultureInfo("it-IT"));

    private WeekStats Week => _state.Week(Now);

    public void Start()
    {
        if (!Settings.Enabled)
        {
            return;
        }

        if (!string.IsNullOrWhiteSpace(Settings.JournalPath) && !HasJournal)
        {
            try
            {
                Directory.CreateDirectory(Settings.JournalPath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _log.LogWarning(ex, "Cartella del diario non creata: {Path}", Settings.JournalPath);
            }
        }

        _timer = _clock.CreateTimer(_ => _ = TickAsync(), null, TimeSpan.FromSeconds(20), TimeSpan.FromMinutes(1));
    }

    /// <summary>
    /// Counts the active minute, then delivers at most one due event: never while Claude is working, during a focus
    /// block or while the user is busy (call, full screen…); due events simply wait.
    /// </summary>
    internal async Task TickAsync()
    {
        try
        {
            if (_activity.ContinuousActivity > TimeSpan.Zero)
            {
                Week.ActiveMinutes++;
                var day = DateOnly.FromDateTime(Now);
                if (_state.ActiveDay != day)
                {
                    _state.ActiveDay = day;
                    _state.TodayActiveMinutes = 0;
                }

                _state.TodayActiveMinutes++;
            }

            if (_conversation.IsBusy || (_focusUntil is { } until && Now < until) || IsPaused)
            {
                SaveState();
                return;
            }

            var busy = Settings.QuietWhenBusy ? _activity.BusyReason : null;
            if (busy != _lastBusyReason)
            {
                _log.LogInformation(busy is null ? "Utente di nuovo libero" : "Mentore in silenzio: {Reason}", busy);
                _lastBusyReason = busy;
            }

            if (busy is not null)
            {
                SaveState();
                return;
            }

            if (_focusUntil is not null)
            {
                _focusUntil = null;
                Ask("Fine del blocco di focus. ⏱ Com'è andato? Cosa ti ha distratto, se qualcosa?", "fine blocco di focus");
                return;
            }

            PostGuideNudge();
            PostReminders();
            PostDeadlines();
            OfferPrivatePeople(); // privacy, so also in simple mode
            if (!_settings.Assistant.SimpleMode)
            {
                AddPeopleFromCards();
                PostPeopleOnCards();
                OfferReflection();
            }

            TrackTasksInReview();
            if (!IsWorkingInChat && _state.PendingTaskRetros.Count > 0 && Settings.Enabled && CanInterrupt())
            {
                var task = _state.PendingTaskRetros[0];
                _state.PendingTaskRetros.RemoveAt(0);
                CountInterruption();
                SaveState();
                await TaskRetroAsync(task);
                return;
            }

            var due = _schedule.Due(Now, _state, _activity.ContinuousActivity, _random);

            // Just worked with a model in the chat: still on the task, so the off-topic ones wait (not marked done).
            if (IsWorkingInChat)
            {
                due = due.Where(e => !IsOffTopic(e)).ToList();
            }

            // Past today's limit only check-in, check-out and the retro come; the rest waits (not marked done).
            if (!CanInterrupt())
            {
                due = due.Where(e => !IsInterruption(e)).ToList();
            }

            due = SkipUnwelcome(due);
            if (due.Count == 0)
            {
                if (!IsWorkingInChat && CanInterrupt() && (PostTipOfTheDay() || ProposeOldEpisodesRemoval()))
                {
                    CountInterruption();
                }

                SaveState();
                return;
            }

            var next = due[0];
            MentorSchedule.MarkDone(next, Now, _state);
            if (IsInterruption(next))
            {
                CountInterruption();
            }

            SaveState();
            await RunAsync(next);
        }
        catch (Exception ex)
        {
            // A timer callback must never bring the app down.
            _log.LogError(ex, "Errore nel giro del mentore");
        }
    }

    /// <summary>
    /// Notices tasks that arrived in "Da controllare" since the last look and queues a mini-retro for each. The first
    /// look only records what is there, so an existing backlog is not asked about.
    /// </summary>
    internal void TrackTasksInReview()
    {
        if (!_vault.IsAvailable)
        {
            return;
        }

        var inReview = ProjectBoard.Load(_vault, _settings.TaskIdPattern).Columns
            .Where(c => c.Key == "controllare")
            .SelectMany(c => c.Items)
            .Select(i => i.Id)
            .OfType<string>()
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (_state.InReview is { } seen)
        {
            foreach (var id in inReview.Where(id => !seen.Contains(id, StringComparer.OrdinalIgnoreCase)
                                                     && !_state.PendingTaskRetros.Contains(id, StringComparer.OrdinalIgnoreCase)))
            {
                _log.LogInformation("Mentore: {Task} passato in Da controllare, retro in coda", id);
                _state.PendingTaskRetros.Add(id);
                OfferChecklist(id);
            }
        }

        _state.InReview = inReview;
    }

    /// <summary>Runs a generation prompt in the journal folder; null when Claude or the journal is unavailable.</summary>
    private async Task<string?> GenerateAsync(string prompt, IEnumerable<string>? readOnly = null)
    {
        if (!HasJournal)
        {
            return null;
        }

        _conversation.SetThinking(true);
        if (_settings.Assistant.QuickReplies)
        {
            prompt += "\n\n" + Chat.QuickReplies.Instruction;
        }

        var result = await _claude.RunAsync(prompt, Settings.JournalPath, Settings.Model, readOnly);
        _conversation.SetThinking(false);
        return result.Success && result.Text.Length > 0 ? result.Text : null;
    }

    /// <summary>Lines of the always-included notes that talk about priorities, or their beginning.</summary>
    private string Priorities()
    {
        var notes = _settings.AlwaysIncludedNotes.Select(_vault.Find).OfType<VaultNote>().ToList();
        var lines = notes.SelectMany(n => n.Content.Split('\n'))
            .Where(l => l.Contains("priorit", StringComparison.OrdinalIgnoreCase) || l.Contains("In lavorazione", StringComparison.OrdinalIgnoreCase))
            .Select(l => l.Trim())
            .ToList();
        if (lines.Count > 0)
        {
            return string.Join('\n', lines);
        }

        var text = string.Join('\n', notes.Select(n => n.Content));
        return text.Length > 600 ? text[..600] + "…" : text;
    }

    private MentorState LoadState()
    {
        try
        {
            return File.Exists(StatePath) ? JsonSerializer.Deserialize<MentorState>(File.ReadAllText(StatePath)) ?? new() : new();
        }
        catch (Exception ex) when (ex is IOException or JsonException)
        {
            return new();
        }
    }

    /// <summary>
    /// Writes the state through a temporary file under a lock: the startup check and the minute timer may save at the
    /// same time, and a half-written file would lose the schedule, the counters and the votes.
    /// </summary>
    private void SaveState()
    {
        lock (_stateGate)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(StatePath)!);
                var temporary = StatePath + ".tmp";
                File.WriteAllText(temporary, JsonSerializer.Serialize(_state));
                File.Move(temporary, StatePath, overwrite: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                // InvalidOperationException: a list changed while it was written; the next save catches up.
                _log.LogWarning(ex, "Stato del mentore non salvato");
            }
        }
    }

    private readonly Lock _stateGate = new();

    public void Dispose()
    {
        _timer?.Dispose();
        _busy.Dispose();
    }
}
