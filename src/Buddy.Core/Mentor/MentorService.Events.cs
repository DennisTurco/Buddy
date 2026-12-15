using Microsoft.Extensions.Logging;

namespace Buddy.Core.Mentor;

/// <summary>
/// Running the mentor's events (check-in, pills, reviews, chats…), asking and saving the answers with Claude.
/// </summary>
public sealed partial class MentorService
{
    /// <summary>The task of the branch and the files changed, for pills tied to the real work (null when unknown).</summary>
    private async Task<string?> CurrentWorkAsync()
    {
        try
        {
            var lines = new List<string>();
            if (_conversation.CurrentTask is { } task)
            {
                lines.Add($"- Task: {task}");
            }

            if (_repo.IsAvailable)
            {
                var files = (await _repo.GetChangesAsync()).Select(f => f.Path).Take(15).ToList();
                if (files.Count > 0)
                {
                    lines.Add($"- File modificati: {string.Join(", ", files)}");
                }
            }

            return lines.Count == 0 ? null : string.Join('\n', lines);
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }

    /// <summary>Pills, reviews and friendly chats: nice to have, never while you are on a task.</summary>
    internal static bool IsOffTopic(MentorEvent mentorEvent) => mentorEvent is MentorEvent.Pill or MentorEvent.Review or MentorEvent.Chat;

    private bool IsWorkingInChat =>
        Settings.QuietAfterChatMinutes > 0
        && _conversation.LastWorkActivity is { } last
        && _clock.GetLocalNow() - last < TimeSpan.FromMinutes(Settings.QuietAfterChatMinutes);

    /// <param name="topic">For a chat: what the user asked to talk about (none: the mentor picks).</param>
    private async Task RunAsync(MentorEvent mentorEvent, string? topic = null)
    {
        if (!await _busy.WaitAsync(0))
        {
            return;
        }

        try
        {
            _log.LogInformation("Mentore: {Event}", mentorEvent);
            switch (mentorEvent)
            {
                case MentorEvent.CheckIn:
                    Week.CheckIns++;
                    var priorities = Priorities() + CompanyPriorities();
                    var greeting = await GenerateAsync(MentorPrompts.CheckIn(Settings, priorities))
                        ?? $"Buongiorno! 🌅 Priorità di oggi dal vault:\n\n{priorities}\n\nSu cosa vuoi concentrarti per rendere la giornata riuscita?";
                    Ask(greeting, "check-in");
                    break;

                case MentorEvent.CheckOut:
                    Week.CheckOuts++;
                    Ask(await CheckOutWithDraftAsync(), "check-out");
                    break;

                case MentorEvent.Chat:
                    Week.Chats++;
                    // Off-topic chats only when there are interests to talk about.
                    var kinds = Settings.Interests.Count > 0 ? MentorPrompts.ChatKinds : MentorPrompts.ChatKinds.Where(k => k != "fuori tema").ToList();
                    var chatKind = kinds[_random.Next(kinds.Count)];
                    var interest = Settings.Interests.Count > 0 ? Settings.Interests[_random.Next(Settings.Interests.Count)] : null;
                    var hasTopic = !string.IsNullOrWhiteSpace(topic);
                    var question = await GenerateAsync(MentorPrompts.Chat(Settings, Today, chatKind, interest, topic))
                        ?? (hasTopic
                            ? $"Volentieri! Parliamo di {topic!.Trim()}: tu da dove cominceresti?"
                            : chatKind == "fuori tema" && interest is not null
                            ? $"Pausa chiacchiera: parlando di {interest}, c'è qualcosa che ti ha colpito ultimamente?"
                            : "Ehi, una curiosità: stai leggendo qualcosa in questo periodo, o c'è qualcosa che stai imparando per conto tuo?");
                    Ask(question, hasTopic ? "chiacchierata (scelta da te)" : $"chiacchierata ({chatKind})", offTopic: true, rate: hasTopic ? null : "chiacchierata");
                    break;

                case MentorEvent.Pill:
                    var kind = MentorPrompts.PillKinds[_random.Next(MentorPrompts.PillKinds.Count)];
                    var topics = Settings.Topics.Count > 0 ? Settings.Topics : MentorSettings.DefaultTopics;
                    if (await GenerateAsync(MentorPrompts.Pill(Settings, Today, topics, kind, await CurrentWorkAsync())) is { } pill)
                    {
                        Week.Pills++;
                        Ask(pill, "pillola", offTopic: true, rate: "pillola");
                    }
                    break;

                case MentorEvent.Review:
                    await ReviewAsync(manual: false);
                    break;

                case MentorEvent.Retro:
                    _conversation.PostMentor("Preparo la retrospettiva della settimana… 📊");
                    var log = await _repo.GetLogAsync(TimeSpan.FromDays(7));
                    var stats = MentorStats.ToMarkdown(_state, Now);
                    if (await GenerateAsync(MentorPrompts.Retro(Settings, Today, log, stats), readOnly: [_settings.ProjectPath]) is { } retro)
                    {
                        Ask(retro, "retrospettiva");
                    }

                    // The manager's side of the week: the ritual on the project, and once a quarter the management retro.
                    var firstWeekOfQuarter = Now.Month % 3 == 1 && Now.Day <= 7;
                    _conversation.PostMentor(firstWeekOfQuarter
                            ? "E sul progetto: facciamo il punto della settimana? È anche il primo del trimestre, il momento della retro di gestione."
                            : "E sul progetto: facciamo il punto della settimana (rischi, decisioni, deleghe e le 3 priorità)?",
                        actions:
                        [
                            new Buddy.Core.Chat.ChatAction("📅 Punto della settimana", "/punto", "Stato, rischi, decisioni, deleghe, carico e le 3 priorità della prossima settimana"),
                            .. firstWeekOfQuarter
                                ? new[] { new Buddy.Core.Chat.ChatAction("🔍 Retro di gestione", "/retro-gestione", "Esiti delle decisioni, rischi e deleghe del trimestre: i tuoi schemi e un'abitudine da allenare") }
                                : [],
                        ]);
                    break;

                case MentorEvent.Break:
                    Week.BreakReminders++;
                    _conversation.PostMentor(MentorPrompts.Break(Settings.BreakAfterMinutes), actions: RateActions("pausa"));
                    break;
            }
        }
        finally
        {
            SaveState();
            _busy.Release();
        }
    }

    /// <summary>Asks about the most overdue pill; the answer is graded and logged by Claude in Pillole.md.</summary>
    private async Task ReviewAsync(bool manual)
    {
        var question = await GenerateAsync(MentorPrompts.Review(Settings, Today));
        if (question is null || question.Trim().Trim('.', '"').Equals(MentorPrompts.NothingToReview, StringComparison.OrdinalIgnoreCase))
        {
            if (manual)
            {
                _conversation.PostMentor("Nessuna pillola da ripassare oggi: i ripassi arrivano 2, 7, 21 e 60 giorni dopo. 👍", offTopic: true);
            }

            return;
        }

        Week.Reviews++;
        _conversation.PostMentor(question, answer => answer.Length == 0
            ? Task.CompletedTask
            : SaveWithClaudeAsync(MentorPrompts.ReviewAnswer(Settings, question, answer, Today), "ripasso", [new(question, answer)], offTopic: true),
            manual ? null : RateActions("ripasso"), offTopic: true);
    }

    /// <summary>After the first-run wizard: seeds the profile with the interests and introduces itself.</summary>
    public async Task WelcomeAsync()
    {
        var welcome = await GenerateAsync(MentorPrompts.Welcome(Settings, Today))
            ?? "Piacere! Sono qui per farti crescere: ti farò domande, ti porterò qualche pillola e ti farò compagnia. Per cominciare: cosa ti piacerebbe migliorare nei prossimi mesi?";
        Ask(welcome, "benvenuto");
    }

    /// <summary>
    /// Posts a question; the next message the user writes is the answer, saved to the journal. Off-topic dialogues
    /// (pills, chats) go to the side chat, so they do not mix with the work.
    /// </summary>
    /// <param name="rate">The kind the 👍/👎 under the message count for; null: no buttons (check-in, answers to commands…).</param>
    private void Ask(string text, string kind, bool offTopic = false, string? rate = null) =>
        _conversation.PostMentor(text, answer => answer.Length == 0
            ? Task.CompletedTask
            : SaveWithClaudeAsync(MentorPrompts.SaveAnswer(Settings, kind, text, answer, Today), kind, [new(text, answer)], offTopic),
            rate is null ? null : RateActions(rate), offTopic: offTopic);

    /// <summary>How many times the mentor follows up in one dialogue before letting it rest.</summary>
    private const int MaxFollowUps = 5;

    /// <summary>
    /// Runs the prompt (which saves the answer and writes the mentor's reply) and posts the reply. When the reply asks
    /// something, the mentor keeps listening: the next message continues the same dialogue (<paramref name="thread"/>)
    /// instead of going to the models, so "non lo so, dimmelo tu" gets an explanation from the mentor.
    /// </summary>
    private async Task SaveWithClaudeAsync(string prompt, string kind, IReadOnlyList<MentorExchange> thread, bool offTopic = false)
    {
        if (!HasJournal)
        {
            _conversation.PostMentor("Grazie! (Per ricordarmelo imposta la cartella del diario in Impostazioni → Mentore.)", offTopic: offTopic);
            return;
        }

        Week.Answers++;
        SaveState();
        _conversation.SetThinking(true);
        var result = await _claude.RunAsync(prompt, Settings.JournalPath, Settings.Model);
        _conversation.SetThinking(false);
        if (!result.Success)
        {
            _conversation.PostMentor($"Non sono riuscito a salvarlo nel diario: {result.Text}", offTopic: offTopic);
            return;
        }

        var reply = result.Text;
        if (thread.Count > MaxFollowUps || !MentorPrompts.AsksSomething(reply))
        {
            _conversation.PostMentor(reply, offTopic: offTopic);
            return;
        }

        _conversation.PostMentor(reply, answer => answer.Length == 0
            ? Task.CompletedTask
            : SaveWithClaudeAsync(MentorPrompts.FollowUp(Settings, kind, thread, reply, answer, Today), kind,
                [.. thread, new MentorExchange(reply, answer)], offTopic),
            offTopic: offTopic);
    }

    private async Task SaveApproachAsync(string action, string approach)
    {
        Week.Approaches++;
        SaveState();
        if (HasJournal)
        {
            await _claude.RunAsync(MentorPrompts.SaveApproach(Today, action, approach), Settings.JournalPath, Settings.Model);
        }
    }
}
