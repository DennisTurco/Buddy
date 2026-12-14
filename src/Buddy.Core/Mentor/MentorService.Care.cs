using Buddy.Core.Chat;
using Buddy.Core.Vault;
using Microsoft.Extensions.Logging;

namespace Buddy.Core.Mentor;

/// <summary>
/// Keeps the mentor from becoming noise and the buddy easy to discover: a daily limit on unasked messages, 👍/👎 on
/// them (unwelcome kinds come half as often), the tip of the day, /funzioni and /salute, and the monthly proposal to
/// drop old episodes.
/// </summary>
public sealed partial class MentorService
{
    /// <summary>The quiet command of the 👍/👎 buttons: "/utile pillola si".</summary>
    private const string RateCommand = "/utile";

    /// <summary>The command of the button that removes the old episodes.</summary>
    private const string OldEpisodesCommand = "/episodi-vecchi";

    private readonly FeatureUsage _usage;

    /// <summary>True for the messages the limit counts: everything but check-in, check-out and the retro.</summary>
    internal static bool IsInterruption(MentorEvent mentorEvent) =>
        mentorEvent is not (MentorEvent.CheckIn or MentorEvent.CheckOut or MentorEvent.Retro);

    /// <summary>False once today's unasked messages reached <see cref="MentorSettings.MaxInterruptionsPerDay"/>.</summary>
    internal bool CanInterrupt()
    {
        var today = DateOnly.FromDateTime(Now);
        if (_state.InterruptionsDay != today)
        {
            _state.InterruptionsDay = today;
            _state.Interruptions = 0;
        }

        return Settings.MaxInterruptionsPerDay <= 0 || _state.Interruptions < Settings.MaxInterruptionsPerDay;
    }

    private void CountInterruption()
    {
        CanInterrupt(); // starts a new day's count when needed
        _state.Interruptions++;
    }

    /// <summary>True while «/mentore pausa» holds: nothing comes on its own (what you ask for still works).</summary>
    private bool IsPaused => _state.PausedUntil is { } until && DateOnly.FromDateTime(Now) <= until;

    /// <summary>
    /// «/mentore pausa [giorni]» (3 by default, at most 60) and «/mentore riprendi»: holidays, a release week. Returns
    /// the answer, or null when the text is not one of the two (the help is shown instead).
    /// </summary>
    internal string? PauseCommand(string rest)
    {
        var words = rest.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0)
        {
            return null;
        }

        if (words[0].Equals("riprendi", StringComparison.OrdinalIgnoreCase))
        {
            var was = IsPaused;
            _state.PausedUntil = null;
            SaveState();
            return was ? "Eccomi di nuovo! 👋 Riprendo con check-in, pillole e il resto." : "Non ero in pausa. 🙂";
        }

        if (!words[0].Equals("pausa", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var days = words.Length > 1 && int.TryParse(words[1], out var d) && d > 0 ? Math.Min(d, 60) : 3;
        _state.PausedUntil = DateOnly.FromDateTime(Now).AddDays(days - 1);
        SaveState();
        return $"Va bene, mi faccio da parte fino a {_state.PausedUntil.Value.ToString("dddd d MMMM", System.Globalization.CultureInfo.GetCultureInfo("it-IT"))} incluso. 🌴 "
               + "Niente check-in, pillole né promemoria miei; i comandi funzionano lo stesso. `/mentore riprendi` per tornare prima.";
    }

    /// <summary>The kind the 👍/👎 of an event are counted under.</summary>
    internal static string? RateKind(MentorEvent mentorEvent) => mentorEvent switch
    {
        MentorEvent.Pill => "pillola",
        MentorEvent.Review => "ripasso",
        MentorEvent.Chat => "chiacchierata",
        MentorEvent.Break => "pausa",
        _ => null,
    };

    /// <summary>
    /// Kinds rated as clearly unwelcome are skipped one time out of two: marked done, so they do not come back until
    /// their next slot.
    /// </summary>
    private List<MentorEvent> SkipUnwelcome(IReadOnlyList<MentorEvent> due)
    {
        var kept = new List<MentorEvent>();
        foreach (var mentorEvent in due)
        {
            if (RateKind(mentorEvent) is { } kind && _state.Feedback.TryGetValue(kind, out var rating) && rating.Unwelcome && _random.Next(2) == 0)
            {
                _log.LogInformation("Mentore: salto {Event}, poco gradito", mentorEvent);
                MentorSchedule.MarkDone(mentorEvent, Now, _state);
                continue;
            }

            kept.Add(mentorEvent);
        }

        return kept;
    }

    /// <summary>The 👍/👎 buttons under a message of <paramref name="kind"/>.</summary>
    internal static IReadOnlyList<ChatAction> RateActions(string kind) =>
    [
        new("👍", $"{RateCommand} {kind} si", "Utile: continua così"),
        new("👎", $"{RateCommand} {kind} no", "Non utile: me ne manderai meno"),
    ];

    /// <summary>
    /// Once a working day, after the check-in: a feature never used, with a button to try it when it is a command.
    /// True when one was posted.
    /// </summary>
    private bool PostTipOfTheDay()
    {
        var today = DateOnly.FromDateTime(Now);
        var checkInPending = MentorSchedule.ParseTime(Settings.CheckInTime) is not null && _state.LastCheckIn != today;
        if (!Settings.FeatureTips || _state.TipDay == today || checkInPending || !IsWorkTime)
        {
            return false;
        }

        _state.TipDay = today;
        if (_usage.TipFor(today, _state.TipsGiven, _settings.Assistant.SimpleMode) is not { } feature)
        {
            return false;
        }

        _state.TipsGiven.Add(feature.Id);
        var actions = new List<ChatAction>();
        if (feature.Try is { } command)
        {
            actions.Add(new ChatAction("Prova", command));
        }

        actions.Add(new ChatAction("Tutte le funzioni", "/funzioni"));
        _conversation.Suggest($"💡 Lo sapevi? **{feature.Title}** — {feature.HowTo}", [.. actions]);
        return true;
    }

    /// <summary>
    /// Once a month: when Episodi.md holds episodes older than <see cref="MentorSettings.EpisodeRetentionMonths"/>,
    /// proposes removing them (a button; undoable). True when proposed.
    /// </summary>
    private bool ProposeOldEpisodesRemoval()
    {
        var month = Now.ToString("yyyy-MM");
        if (Settings.EpisodeRetentionMonths <= 0 || _state.RetentionAskedMonth == month || !IsWorkTime)
        {
            return false;
        }

        _state.RetentionAskedMonth = month;
        var cutoff = EpisodeCutoff;
        var old = Episodes.Read(Episodes.PathFor(_settings)).Count(e => e.Date < cutoff);
        if (old == 0)
        {
            return false;
        }

        _conversation.Suggest(
            $"🔒 In {Episodes.FileName} ci sono {old} {(old == 1 ? "episodio" : "episodi")} di più di {Settings.EpisodeRetentionMonths} mesi fa. "
            + "Sono note sui colleghi: se non ti servono più, meglio non tenerle per sempre (quello che ne hai imparato resta nelle schede e nel profilo).",
            new ChatAction("🗑 Togli i vecchi", OldEpisodesCommand, "Si può annullare"));
        return true;
    }

    /// <summary>A working day, between check-in and check-out (9–18 when unset), with you at the PC.</summary>
    private bool IsWorkTime
    {
        get
        {
            var time = TimeOnly.FromDateTime(Now);
            var workDay = Settings.WorkDays.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Any(d => Enum.TryParse<DayOfWeek>(d, ignoreCase: true, out var day) && day == Now.DayOfWeek);
            return workDay && _activity.ContinuousActivity > TimeSpan.Zero
                   && time >= (MentorSchedule.ParseTime(Settings.CheckInTime) ?? new TimeOnly(9, 0))
                   && time < (MentorSchedule.ParseTime(Settings.CheckOutTime) ?? new TimeOnly(18, 0));
        }
    }

    private DateOnly EpisodeCutoff => DateOnly.FromDateTime(Now).AddMonths(-Math.Max(1, Settings.EpisodeRetentionMonths));

    /// <summary>
    /// At startup: runs the health check and says the problems found (errors and warnings) when they differ from the
    /// ones said last time, with a button to see them all.
    /// </summary>
    public async Task CheckHealthAsync()
    {
        try
        {
            var items = await HealthCheck.RunAsync(_settings, _repo.RootPath, HealthCheck.DefaultWhisperModel(_settings));
            var key = HealthCheck.ProblemsKey(items);
            if (key.Length == 0 || key == _state.HealthSaid)
            {
                _state.HealthSaid = key;
                SaveState();
                return;
            }

            _state.HealthSaid = key;
            SaveState();
            var problems = items.Where(i => i.Level >= HealthLevel.Warning).ToList();
            _conversation.Suggest(
                $"🩺 {(problems.Count == 1 ? "C'è una cosa da sistemare" : $"Ci sono {problems.Count} cose da sistemare")}: "
                + string.Join("; ", problems.Select(p => $"{p.Name} ({p.Detail})")) + ".",
                new ChatAction("🩺 Dettagli", "/salute"));
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Controllo di salute non riuscito");
        }
    }

    private void RegisterCareCommands()
    {
        var commands = _conversation.Commands;
        commands.Add(new ChatCommand(RateCommand, "valuta un messaggio del mentore", "tipo si|no", CommandGroup.Mentor, Hidden: true, Quiet: true), call =>
        {
            var parts = call.Rest.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 2)
            {
                if (!_state.Feedback.TryGetValue(parts[0], out var rating))
                {
                    _state.Feedback[parts[0]] = rating = new MentorFeedback();
                }

                if (parts[1] == "si")
                {
                    rating.Up++;
                }
                else
                {
                    rating.Down++;
                }

                SaveState();
            }

            return Task.CompletedTask;
        });

        commands.Add(new ChatCommand(OldEpisodesCommand, "togli gli episodi vecchi", null, CommandGroup.Mentor, Hidden: true), _ =>
        {
            var path = Episodes.PathFor(_settings);
            var cutoff = EpisodeCutoff;
            try
            {
                var (removed, change) = AiChanges.Write(path, "pulizia degli episodi vecchi",
                    $"tolti gli episodi prima del {cutoff:dd/MM/yyyy}", () => Episodes.RemoveOlderThan(path, cutoff));
                _conversation.PostMentor(removed == 0
                        ? "Non c'erano episodi da togliere."
                        : $"Tolti {removed} {(removed == 1 ? "episodio" : "episodi")} di prima del {cutoff:dd/MM/yyyy}. 🔒",
                    actions: change is null ? null : [new ChatAction("↶ Annulla", $"{UndoAiCommand} {change.Id}")]);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _conversation.PostMentor($"Non sono riuscito a togliere gli episodi: {ex.Message}");
            }

            return Task.CompletedTask;
        });

        commands.Add(new ChatCommand("/backup", "copia il diario e le note personali in uno zip", null, CommandGroup.Mentor, Hidden: true), _ =>
        {
            try
            {
                var (zip, files) = JournalBackup.Create(_settings, JournalBackup.DefaultFolder, Now);
                _conversation.PostMentor(files == 0
                    ? "Non c'è niente da copiare: imposta la cartella del diario in Impostazioni → Mentore."
                    : $"📦 Copiati {files} file in `{zip}`. Tengo gli ultimi {JournalBackup.Kept} backup; il resto lo tolgo io. Lo zip non ha password: per una copia da portare fuori dal PC usa Impostazioni → Esporta backup, con la password.");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _conversation.PostMentor($"Backup non riuscito: {ex.Message}");
            }

            return Task.CompletedTask;
        });

        commands.Add(new ChatCommand("/funzioni", "le funzioni che usi e quelle mai provate", null, CommandGroup.Mentor, Hidden: true), _ =>
        {
            _conversation.PostMentor(_usage.Report(DateOnly.FromDateTime(Now)) + "\n\n" + FeedbackLine());
            return Task.CompletedTask;
        });

        commands.Add(new ChatCommand("/salute", "controlla Ollama, Claude, vault, repository e note private", null, CommandGroup.Mentor), async _ =>
        {
            _conversation.SetThinking(true);
            try
            {
                var items = await HealthCheck.RunAsync(_settings, _repo.RootPath, HealthCheck.DefaultWhisperModel(_settings));
                _conversation.PostMentor(HealthCheck.ToMarkdown(items));
            }
            finally
            {
                _conversation.SetThinking(false);
            }
        });
    }

    /// <summary>How the mentor's messages were rated, for /funzioni and /andamento.</summary>
    internal string FeedbackLine()
    {
        var limit = Settings.MaxInterruptionsPerDay > 0
            ? $"Ti scrivo di mia iniziativa al massimo {Settings.MaxInterruptionsPerDay} volte al giorno (oltre a check-in, check-out e retro)."
            : "Nessun limite ai messaggi di mia iniziativa.";
        if (_state.Feedback.Count == 0)
        {
            return limit + " Con 👍/👎 sotto i miei messaggi mi dici cosa ti serve.";
        }

        var ratings = string.Join(", ", _state.Feedback.OrderBy(f => f.Key)
            .Select(f => $"{f.Key} 👍{f.Value.Up} 👎{f.Value.Down}{(f.Value.Unwelcome ? " (te ne mando meno)" : "")}"));
        return $"{limit} I tuoi voti: {ratings}.";
    }
}
