namespace Buddy.Core.Chat;

/// <summary>
/// Saved conversations: starting a new one, reopening a saved one and "/riprendi" to pick up where you left off.
/// </summary>
public sealed partial class Conversation
{
    // ---- Saved conversations ----------------------------------------------------------------------------------

    /// <summary>Where conversations are kept (set by the app); null keeps nothing.</summary>
    public ConversationArchive? Archive { get; set; }

    private string _conversationId = ConversationArchive.NewId();

    /// <summary>The Claude session of a reopened conversation, resumed by the next message to Claude.</summary>
    private string? _resumeSession;

    private void SaveToArchive() => OnUi(() =>
    {
        Archive?.Save(_conversationId, Entries.ToList(), _claude?.SessionId ?? _resumeSession);
        TitleInBackground();
    });

    /// <summary>
    /// Saves the current conversation and starts an empty one: the chat is cleared (it stays in 🕘), a new Claude
    /// session, the local history and any open question of the mentor dropped.
    /// </summary>
    private async Task StartNewConversationAsync()
    {
        SaveToArchive();
        await CloseClaudeAsync();
        _local.Reset();
        _resumeSession = null;
        var closedId = _conversationId;
        _conversationId = ConversationArchive.NewId();
        OnUi(() =>
        {
            var closed = Entries.ToList();
            _pendingReply = null;
            Entries.Clear();
            Notify(nameof(HasPendingReply));
            if (closed.Count > 0)
            {
                ConversationClosed?.Invoke(closedId, closed);
            }
        });
    }

    /// <summary>The id of the conversation on screen (as saved in <see cref="Archive"/>): /riapri id reopens it.</summary>
    public string ConversationId => _conversationId;

    /// <summary>Raised when the conversation on screen is replaced by a new one (its id and messages): the mentor may read it.</summary>
    public event Action<string, IReadOnlyList<ChatEntry>>? ConversationClosed;

    /// <summary>
    /// Reopens a saved conversation: its messages come back and the next message to Claude resumes its session
    /// (the local model starts from a clean history). Refused while a model is answering.
    /// </summary>
    public async Task<bool> OpenSavedAsync(SavedConversation saved)
    {
        if (IsAnswering)
        {
            AddSystem("Aspetta che finisca la risposta in corso (o premi ■ Ferma) prima di riaprire un'altra conversazione.");
            return false;
        }

        await StartNewConversationAsync();
        _conversationId = saved.Id;
        _resumeSession = saved.ClaudeSessionId;
        OnUi(() =>
        {
            _pendingReply = null;
            Entries.Clear();
            foreach (var entry in saved.Entries)
            {
                // Tool calls come back grouped, also from conversations saved with one line per call.
                if (ToolActivityEntry.StepsOf(entry.Speaker, entry.Text) is { } steps)
                {
                    var activity = Entries.LastOrDefault() as ToolActivityEntry;
                    foreach (var step in steps)
                    {
                        if (activity is null)
                        {
                            Entries.Add(activity = new ToolActivityEntry(step) { Timestamp = entry.Timestamp });
                        }
                        else
                        {
                            activity.Add(step);
                        }
                    }

                    continue;
                }

                Entries.Add(new ChatEntry(entry.Speaker, entry.Text) { Timestamp = entry.Timestamp, IsPinned = entry.Pinned });
            }

            Entries.Add(new ChatEntry(Speaker.System, saved.ClaudeSessionId is null
                ? "Conversazione riaperta."
                : "Conversazione riaperta: il prossimo messaggio a Claude riprende da dove eravate rimasti."));
            Notify(nameof(HasPendingReply));
        });
        return true;
    }

    /// <summary>
    /// "/riprendi": where things stand, without a model — the task of the branch, the last conversation (on this task
    /// if there is one) with a button to reopen it, the changes not committed yet and the manual tests still to do.
    /// </summary>
    private async Task ResumeAsync(string input)
    {
        await RefreshCurrentTaskAsync();
        var task = _currentTask;
        var sb = new System.Text.StringBuilder("**Dove eri rimasto**\n\n");
        var actions = new List<ChatAction>();

        sb.AppendLine(task is null ? "- Nessun task nel nome del ramo git." : $"- 📌 Task: **{task}**");
        if (task is not null)
        {
            actions.Add(new ChatAction("Scheda del task", $"/stato {task.Id}", "Le note del progetto che lo citano"));
        }

        var saved = Archive?.List(30) ?? [];
        var last = (task is null ? null : saved.FirstOrDefault(c => c.Title.Contains(task.Id, StringComparison.OrdinalIgnoreCase)
                                                                     || c.Entries.Any(e => e.Text.Contains(task.Id, StringComparison.OrdinalIgnoreCase))))
                   ?? saved.FirstOrDefault(c => c.Id != _conversationId);
        if (last is not null)
        {
            var answer = last.Entries.LastOrDefault(e => e.Speaker is Speaker.Claude or Speaker.Local)?.Text.ReplaceLineEndings(" ").Trim();
            sb.AppendLine($"- 💬 Ultima conversazione: {last.Label}");
            if (answer is { Length: > 0 })
            {
                sb.AppendLine($"  > {(answer.Length > 220 ? answer[..220] + "…" : answer)}");
            }

            actions.Add(new ChatAction("Riapri la conversazione", $"/riapri {last.Id}"));
        }

        if (_repo.IsAvailable)
        {
            var changes = await _repo.GetChangesAsync();
            sb.AppendLine(changes.Count == 0
                ? "- ✅ Nessuna modifica da committare."
                : $"- ✏ {changes.Count} file modificati non ancora committati: {string.Join(", ", changes.Take(5).Select(c => $"`{Path.GetFileName(c.Path)}`"))}{(changes.Count > 5 ? "…" : "")}");
            if (changes.Count > 0)
            {
                actions.Add(new ChatAction("Modifiche per area", "/modifiche", "I file modificati, raggruppati per area"));
                actions.Add(new ChatAction("Bozza del commit", "/commit"));
            }
        }

        if (task is not null && _commands.ManualTestProgress(task.Id) is { } tests)
        {
            sb.AppendLine(tests.Done == tests.Total
                ? $"- 🧪 Test manuali: tutti fatti ({tests.Total}/{tests.Total}) ✅"
                : $"- 🧪 Test manuali: {tests.Done}/{tests.Total} fatti, ne mancano {tests.Total - tests.Done}.");
        }

        if (_options.Value.AlwaysIncludedNotes.Count > 0)
        {
            actions.Add(new ChatAction("Note di oggi", "/oggi", "Le note sempre incluse (Stato attuale…)"));
        }

        Add(new ChatEntry(Speaker.User, input));
        Add(new ChatEntry(Speaker.Local, sb.ToString().TrimEnd()) { Actions = actions });
    }
}
