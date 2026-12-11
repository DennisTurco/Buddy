using System.Diagnostics;
using Buddy.Core.Claude;
using Microsoft.Extensions.Logging;

namespace Buddy.Core.Chat;

/// <summary>
/// Asking Claude: the models to choose from, the CLI session and its events, the escalation of a local answer and
/// the daily budget.
/// </summary>
public sealed partial class Conversation
{
    /// <summary>Claude Code model aliases offered in the bubble ("" = the CLI's default).</summary>
    public static readonly IReadOnlyList<(string Alias, string Label)> ClaudeModels =
    [
        ("", "Predefinito"),
        ("fable", "Fable"),
        ("opus", "Opus"),
        ("sonnet", "Sonnet"),
        ("haiku", "Haiku"),
    ];

    /// <summary>The Claude model in use ("" = the CLI's default).</summary>
    public string ClaudeModel => _options.Value.Claude.Model;

    /// <summary>The Ollama model the local answers use.</summary>
    public string LocalModel => _options.Value.Ollama.Model;

    /// <summary>Claude usage and average turn costs, for the hints next to the input.</summary>
    public ClaudeUsage Usage => _usage;

    public static string ClaudeModelLabel(string alias) =>
        ClaudeModels.FirstOrDefault(m => m.Alias.Equals(alias.Trim(), StringComparison.OrdinalIgnoreCase)).Label ?? alias.Trim();

    /// <summary>
    /// Switches Claude's model and Claude mode. A running CLI is stopped and restarted on the next message with the
    /// same session (--resume), so the conversation goes on with the new model. Refused while Claude is working.
    /// </summary>
    public async Task<bool> SetClaudeModelAsync(string model)
    {
        model = model.Trim();
        if (model.Equals("predefinito", StringComparison.OrdinalIgnoreCase) || model.Equals("default", StringComparison.OrdinalIgnoreCase))
        {
            model = "";
        }

        if (_claudeBusy)
        {
            AddSystem("Claude sta lavorando: cambia il modello quando ha finito (o premi ■ Ferma).");
            return false;
        }

        var changed = !string.Equals(_options.Value.Claude.Model, model, StringComparison.OrdinalIgnoreCase);
        _options.Value.Claude.Model = model;
        if (changed)
        {
            await StopClaudeProcessAsync();
        }

        Mode = ChatMode.Claude;
        AddSystem($"Ora parli con Claude · modello {ClaudeModelLabel(model).ToLowerInvariant()}"
                  + (changed && _claude is not null ? " (la conversazione continua)" : "")
                  + (_usage.AverageTurnCost(model) is not null ? $" · di solito costa {_usage.AverageText(model)}" : "")
                  + (_usage.AverageTurnCost(model) is >= 0.30m ? " 💸 Per domande veloci basta un modello più leggero." : "."));
        Notify(nameof(ClaudeModel));
        return true;
    }

    /// <summary>The automatic choice of Claude's model per message (saved with the settings, like the model).</summary>
    public bool AutoModel => _options.Value.Claude.AutoModel;

    public void SetAutoModel(bool on)
    {
        _options.Value.Claude.AutoModel = on;
        AddSystem(on
            ? "🤖 Scelta automatica del modello: Haiku per le domande brevi, Opus per /lavora e /analisi, "
              + $"{ClaudeModelLabel(ClaudeModel).ToLowerInvariant()} per il resto."
            : $"Scelta automatica spenta: Claude usa sempre {ClaudeModelLabel(ClaudeModel).ToLowerInvariant()}.");
        Notify(nameof(ClaudeModel));
    }

    /// <summary>"Chiedi a Claude" on a local answer: the same question (and attachment) goes to Claude.</summary>
    public async Task EscalateAsync(ChatEntry localAnswer)
    {
        if (localAnswer.Question is not { } question)
        {
            return;
        }

        localAnswer.CanEscalate = false;
        Mode = ChatMode.Claude;
        AddSystem(Phrases.SwitchedToClaude);
        await AskClaudeAsync(question, localAnswer.QuestionAttachment);
    }

    /// <param name="text">What the user typed (shown in the chat).</param>
    /// <param name="promptOverride">Full prompt to send instead of <paramref name="text"/> (e.g. the /commit diff).</param>
    private async Task AskClaudeAsync(string text, Attachment? attachment, string? promptOverride = null)
    {
        if (_claudeBusy)
        {
            AddSystem(Phrases.ClaudeBusy);
            return;
        }

        PendingAttachment = null;
        if (text.Length == 0)
        {
            text = "Guarda questo allegato e dimmi cosa noti.";
        }

        Add(UserEntry(text, attachment));
        if (_claude is not { IsRunning: true } && !await EnsureLoggedInAsync())
        {
            return;
        }

        var prompt = promptOverride ?? text;
        attachment = await CondenseForClaudeAsync(attachment?.ForClaude(_options.Value.LocalAi.CondenseAboveChars));
        if (attachment is not null)
        {
            prompt += "\n\n" + attachment.ToPromptText(_options.Value.Assistant.MaxAttachmentChars);
        }

        // Automatic choice: a short question goes to a light model, a task skill to the strongest; the CLI restarts on
        // the same session when the model changes.
        var model = ChooseModel(text, attachment, promptOverride);
        // The same for a new work mode: its instructions are in the system prompt, read when the CLI starts.
        if (_claude is { IsRunning: true } running
            && (!string.Equals(running.ModelOverride, model, StringComparison.OrdinalIgnoreCase) || _claudeWorkMode != WorkModes.Normalize(_options.Value.WorkMode)))
        {
            await StopClaudeProcessAsync();
        }

        if (model is not null && _claude?.ModelOverride != model)
        {
            AddSystem($"🤖 modello automatico: {ClaudeModelLabel(model).ToLowerInvariant()}");
        }

        try
        {
            EnsureClaudeStarted(model);
            ClaudeBusy = true;
            _turnStarted = Stopwatch.GetTimestamp();
            _turnRequest = text;
            PetState = PetState.Work;
            await _claude!.SendAsync(prompt, attachment?.Images);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or IOException)
        {
            ClaudeBusy = false;
            _log.LogError(ex, "Claude Code non si avvia ({Exe})", _options.Value.Claude.Executable);
            AddSystem($"Non riesco ad avviare Claude Code: {Claude.ClaudeExecutable.Describe(ex, _options.Value.Claude.Executable)}");
            PetState = PetState.Error;
        }
    }

    /// <summary>
    /// Checks the CLI login before starting a Claude process. An unknown result (check failed) lets the
    /// session start anyway: a real auth failure is still caught from the CLI's answer.
    /// </summary>
    private async Task<bool> EnsureLoggedInAsync()
    {
        PetState = PetState.Think;
        var state = await _auth.CheckAsync();
        if (state == ClaudeLoginState.LoggedOut)
        {
            AddSystem(ClaudeAuth.LoginHint);
            PetState = PetState.Error;
            return false;
        }

        if (state == ClaudeLoginState.Unknown)
        {
            AddSystem($"Non riesco a verificare il login di Claude Code: controlla che `{_options.Value.Claude.Executable}` "
                + "funzioni da terminale (impostazione Buddy:Claude:Executable). Provo comunque ad avviarlo.");
        }

        PetState = PetState.Idle;
        return true;
    }

    /// <summary>The work mode the running CLI was started with (see <see cref="WorkModes.Instruction"/>).</summary>
    private string _claudeWorkMode = WorkModes.All;

    /// <summary>
    /// Switches the project's work mode (saving is the caller's) and says so in the chat. Claude's next message
    /// restarts the CLI on the same conversation, so the new instructions apply without losing what was said.
    /// </summary>
    public void SetWorkMode(string mode)
    {
        mode = WorkModes.Normalize(mode);
        if (mode == WorkModes.Normalize(_options.Value.WorkMode))
        {
            return;
        }

        _options.Value.WorkMode = mode;
        AddSystem(WorkModes.Announcement(mode));
    }

    private void EnsureClaudeStarted(string? model = null)
    {
        if (_claude is { IsRunning: true })
        {
            return;
        }

        var previousSession = _claude?.SessionId ?? _resumeSession;
        _claude = new ClaudeSession(_options, AskPermissionAsync)
        {
            ModelOverride = model,
            ProjectMemory = _options.Value.Mentor.RememberConversations ? _commands.ProjectMemory() : null,
        };
        _claudeWorkMode = WorkModes.Normalize(_options.Value.WorkMode);
        _sessionCost = 0; // the CLI's total_cost_usd counts from the start of each process
        _claude.EventReceived += evt => OnUi(() => HandleClaudeEvent(evt));
        _claude.Start(previousSession);
    }

    private Task<PermissionDecision> AskPermissionAsync(PermissionRequest request)
    {
        var entry = new PermissionEntry(request);
        OnUi(() =>
        {
            CloseClaudeAnswer();
            Entries.Add(entry);
            PetState = PetState.Alert;
        });

        return entry.Decision.ContinueWith(t =>
        {
            OnUi(() => PetState = _claudeBusy ? PetState.Work : PetState.Idle);
            return t.Result;
        }, TaskScheduler.Default);
    }

    private void HandleClaudeEvent(ClaudeEvent evt)
    {
        switch (evt)
        {
            case ClaudeTextDelta delta:
                if (_claudeAnswer is null)
                {
                    _claudeAnswer = new ChatEntry(Speaker.Claude) { IsStreaming = true };
                    Entries.Add(_claudeAnswer);
                }

                _claudeAnswer.Text += delta.Text;
                break;

            case ClaudeToolUse tool:
                CloseClaudeAnswer();
                if (Entries.LastOrDefault() is ToolActivityEntry activity)
                {
                    activity.Add(tool.Summary); // a run of tool calls stays one line in the chat
                }
                else
                {
                    Entries.Add(new ToolActivityEntry(tool.Summary));
                }

                break;

            case ClaudeRateLimitChanged changed:
                var before = _usage.Limits.FirstOrDefault(l => l.Type == changed.Limit.Type);
                _usage.Update(changed.Limit);
                if ((changed.Limit.IsWarning || changed.Limit.IsBlocked) && before?.Status != changed.Limit.Status)
                {
                    Entries.Add(new ChatEntry(Speaker.System, $"⚠ {changed.Limit.Label}: {changed.Limit.LongStatus}"));
                }

                break;

            case ClaudeTurnCompleted done:
                if (Entries.LastOrDefault(e => e.Speaker == Speaker.Claude && e is not PermissionEntry) is { } finalAnswer)
                {
                    ApplyQuickReplies(finalAnswer);
                }

                var lastAnswer = Entries.LastOrDefault(e => e.Speaker == Speaker.Claude && e is not PermissionEntry)?.Text;
                CloseClaudeAnswer();
                ClaudeBusy = false;
                SaveToArchive();
                if (done.IsError)
                {
                    _log.LogWarning("Turno Claude finito con errore: {Result}", done.Result);
                }
                else
                {
                    _log.LogInformation("Turno Claude completato in {Seconds:0}s, costo {Cost}", Stopwatch.GetElapsedTime(_turnStarted).TotalSeconds, done.CostUsd);
                }

                if (done.IsError && ClaudeAuth.IsAuthError(done.Result))
                {
                    // The login expired while the session was open: explain how to fix it and drop the process,
                    // so the next message re-checks the login and starts a fresh CLI (resuming the same session).
                    Entries.Add(new ChatEntry(Speaker.System, ClaudeAuth.LoginHint));
                    _ = StopClaudeProcessAsync();
                }
                else if (done.IsError)
                {
                    Entries.Add(new ChatEntry(Speaker.System, $"⚠ {done.Result}"));
                }

                if (done.CostUsd is { } total)
                {
                    // total_cost_usd is the running total of the CLI process, not of this turn.
                    var cost = total >= _sessionCost ? total - _sessionCost : total;
                    _sessionCost = total;
                    var model = _claude?.ModelOverride ?? _options.Value.Claude.Model;
                    var request = done.Tokens is { } meter ? TrackedRequest(meter, cost, model) : null;
                    _usage.AddTurn(cost, model, request);
                    var split = request?.ShortSplit() is { Length: > 0 } parts ? $" ({parts})" : "";
                    Entries.Add(new ChatEntry(Speaker.System, $"costo turno: ${cost:0.000}{split} · {_usage.ShortText()}"));
                    CheckBudget();
                }

                if (done.IsError)
                {
                    PetState = PetState.Error;
                }
                else
                {
                    CelebrateBriefly();
                }

                var elapsed = Stopwatch.GetElapsedTime(_turnStarted);
                if (elapsed.TotalSeconds >= _options.Value.Assistant.NotifyAfterSeconds)
                {
                    LongTurnCompleted?.Invoke(new LongTurnCompleted(_turnRequest, done.IsError ? done.Result : lastAnswer, !done.IsError, elapsed));
                }
                break;

            case ClaudeProcessMessage { Exited: true } exited:
                _log.LogWarning("Processo Claude terminato: {Text}", exited.Text);
                CloseClaudeAnswer();
                if (_claudeBusy)
                {
                    ClaudeBusy = false;
                    Entries.Add(new ChatEntry(Speaker.System, exited.Text));
                    PetState = PetState.Error;
                }
                break;

            case ClaudeProcessMessage stderr:
                _log.LogWarning("Claude stderr: {Text}", stderr.Text);
                Entries.Add(new ChatEntry(Speaker.System, stderr.Text));
                break;
        }
    }

    /// <summary>Shows the happy face for a few seconds after Claude finished, then goes back to idle.</summary>
    private void CelebrateBriefly()
    {
        PetState = PetState.Happy;
        var timer = new CancellationTokenSource();
        _happyTimer = timer;
        _ = Task.Delay(TimeSpan.FromSeconds(3), timer.Token).ContinueWith(t =>
        {
            if (!t.IsCanceled)
            {
                OnUi(() =>
                {
                    if (_petState == PetState.Happy)
                    {
                        PetState = PetState.Idle;
                    }
                });
            }
        }, TaskScheduler.Default);
    }

    private void CloseClaudeAnswer()
    {
        if (_claudeAnswer is not null)
        {
            _claudeAnswer.IsStreaming = false;
            _claudeAnswer = null;
        }
    }

    /// <summary>Stops the CLI process but keeps its session id, so the next start resumes the conversation.</summary>
    private async Task StopClaudeProcessAsync()
    {
        if (_claude is { } session)
        {
            await session.StopAsync();
        }
    }

    private async Task CloseClaudeAsync()
    {
        if (_claude is not null)
        {
            await _claude.DisposeAsync();
            _claude = null;
        }

        ClaudeBusy = false;
        PetState = PetState.Idle;
    }

    /// <summary>
    /// The model for one message when the automatic choice is on: the strongest for the flow's task skills, a light one
    /// for a short plain question, otherwise null (the configured model).
    /// </summary>
    internal string? ChooseModel(string text, Attachment? attachment, string? promptOverride)
    {
        var claude = _options.Value.Claude;
        if (!claude.AutoModel)
        {
            return null;
        }

        var heavy = claude.EffectiveHeavyCommands();
        var (command, _) = SplitCommand(text.Trim());
        if (command is not null && heavy.Contains(command, StringComparer.OrdinalIgnoreCase))
        {
            return "opus";
        }

        var plainQuestion = command is null && attachment is null && promptOverride is null && text.Length <= 200 && !text.Contains('\n');
        return plainQuestion ? "haiku" : null;
    }

    private DateOnly? _budgetWarned;

    /// <summary>The finished turn as a tracked request: the tokens it took, split by what they went on.</summary>
    private RequestRecord TrackedRequest(TokenMeter meter, decimal cost, string? model)
    {
        var (input, cacheWrite, cacheRead, output) = meter.Totals;
        return new RequestRecord(_clock.GetLocalNow(), RequestRecord.Shorten(_turnRequest), string.IsNullOrWhiteSpace(model) ? "predefinito" : model.Trim(),
            cost, Math.Round(Stopwatch.GetElapsedTime(_turnStarted).TotalSeconds, 1), meter.Calls, input, cacheWrite, cacheRead, output, meter.Finish(cost));
    }

    /// <summary>Once a day, past the budget: says so and offers a lighter model (unless already on the lightest).</summary>
    private void CheckBudget()
    {
        var budget = _options.Value.Claude.DailyBudgetUsd;
        var today = DateOnly.FromDateTime(_clock.GetLocalNow().DateTime);
        if (budget <= 0 || _usage.TodayCost < budget || _budgetWarned == today)
        {
            return;
        }

        _budgetWarned = today;
        var actions = new List<ChatAction>();
        if (!ClaudeModel.Equals("sonnet", StringComparison.OrdinalIgnoreCase) && !ClaudeModel.Equals("haiku", StringComparison.OrdinalIgnoreCase))
        {
            actions.Add(new ChatAction("Passa a Sonnet", "/modello sonnet", "Più economico, va bene per quasi tutto"));
        }

        if (!ClaudeModel.Equals("haiku", StringComparison.OrdinalIgnoreCase))
        {
            actions.Add(new ChatAction("Passa a Haiku", "/modello haiku", "Il più economico, per domande veloci"));
        }

        Suggest($"💸 Oggi hai speso {_usage.TodayCost:0.00} $ con Claude, oltre il budget di {budget:0.##} $ "
                + "(Impostazioni → Modelli e percorsi). Per il resto della giornata conviene un modello più leggero?", [.. actions]);
    }
}
