using Buddy.Core.Chat;
using Buddy.Core.Claude;
using Buddy.Core.Vault;

namespace Buddy.Core.Mentor;

/// <summary>
/// The mentor around the board's tasks: skills map, delegation to Claude and the nudge to do one with a guide,
/// reminders, people on the cards, manual checklists and the retro of a finished task.
/// </summary>
public sealed partial class MentorService
{
    // ---- Skills map and delegation ----------------------------------------------------------------------------

    private string SkillsMarkdown()
    {
        var path = Path.Combine(Settings.JournalPath, "Pillole.md");
        try
        {
            return SkillsMap.ToMarkdown(File.Exists(path) ? SkillsMap.Parse(File.ReadAllText(path)) : []);
        }
        catch (IOException ex)
        {
            return $"Non riesco a leggere Pillole.md: {ex.Message}";
        }
    }

    /// <summary>"Questa settimana: 4 task delegati a Claude, 1 fatto con /guidami." (empty when none).</summary>
    private string DelegationLine()
    {
        var week = Week;
        return week.Delegated + week.Guided == 0 ? ""
            : $"Questa settimana: {week.Delegated} task delegat{(week.Delegated == 1 ? "o" : "i")} a Claude (/lavora), "
              + $"{week.Guided} fatt{(week.Guided == 1 ? "o" : "i")} da te con /guidami.\n\n";
    }

    private string? _guideNudge;

    /// <summary>A task button or /lavora: counted, and maybe a nudge to do the next one with a guide.</summary>
    internal void OnTaskDelegated(string action)
    {
        var (command, argument) = Conversation.SplitCommand(action);
        if (command == "/lavora")
        {
            Week.Delegated++;
            SaveState();
            MaybeSuggestGuide(argument);
        }
        else if (command == "/guidami")
        {
            Week.Guided++;
            SaveState();
        }
    }

    /// <summary>
    /// Three tasks handed to Claude in a week and none done with /guidami: once a week, after the current turn, the
    /// mentor suggests doing the next one by yourself with a guide. Delegating is fine; never practising is not.
    /// </summary>
    private void MaybeSuggestGuide(string task)
    {
        var week = Week;
        if (week.Delegated >= 3 && week.Guided == 0 && !week.GuideSuggested && ClaudeSkills.Installed(_settings).Contains("guidami"))
        {
            week.GuideSuggested = true;
            SaveState();
            _guideNudge = task.Length > 0 ? task.Split(' ')[0] : "";
        }
    }

    private void PostGuideNudge()
    {
        if (_guideNudge is not { } task)
        {
            return;
        }

        _guideNudge = null;
        var actions = task.Length > 0
            ? new[] { new ChatAction($"🧭 /guidami {task}", $"/guidami {task}", "Lo fai tu, con spiegazioni e indizi passo passo") }
            : [];
        _conversation.PostMentor($"Questa settimana hai già delegato {Week.Delegated} task a Claude. Va benissimo per andare veloci, "
            + "ma si impara facendo: il prossimo (o questo, se non è urgente) prova a farlo tu con **/guidami**, io ti accompagno.", actions: actions);
    }

    /// <summary>Cards whose 🔔 reminder is due today (or was missed): brought back once, with a button to look at them.</summary>
    internal void PostReminders()
    {
        if (!_vault.IsAvailable)
        {
            return;
        }

        var today = DateOnly.FromDateTime(Now);
        foreach (var reminder in Reminders.Due(ProjectBoard.Load(_vault, _settings.TaskIdPattern), today))
        {
            var key = reminder.Item.Id ?? reminder.Item.Raw.Split('\n')[0];
            if (_state.Reminded.TryGetValue(key, out var done) && done == reminder.Day)
            {
                continue;
            }

            _state.Reminded[key] = reminder.Day;
            var what = reminder.Item.Id is { } id ? $"**{id}** · {reminder.Item.Title}" : reminder.Item.Title;
            var late = reminder.Day < today ? $" (era per il {reminder.Day:dd/MM})" : "";
            _conversation.Suggest($"🔔 Promemoria{late}: {what.Replace("`", "")} — in «{reminder.Column.Title}».",
                reminder.Item.Id is { } taskId
                    ? [new ChatAction("Scheda del task", $"/stato {taskId}"), new ChatAction("Contesto con Claude", $"/contesto {taskId}")]
                    : []);
        }

        foreach (var stale in _state.Reminded.Where(r => r.Value.DayNumber < today.DayNumber - 60).Select(r => r.Key).ToList())
        {
            _state.Reminded.Remove(stale);
        }

        SaveState();
    }

    /// <summary>
    /// Once a day: the tasks due tomorrow or already late ([scadenza:: …]) and those whose [dopo:: …] tasks were closed
    /// since yesterday, so a deadline or a task free to start is not found out too late.
    /// </summary>
    internal void PostDeadlines()
    {
        var today = DateOnly.FromDateTime(Now);
        if (!_vault.IsAvailable || _state.DeadlinesNudgedOn == today)
        {
            return;
        }

        _state.DeadlinesNudgedOn = today;
        SaveState();
        var text = Deadlines.Message(ProjectBoard.Load(_vault, _settings.TaskIdPattern), today);
        if (text is not null)
        {
            _conversation.Suggest(text.Value.Text, [.. text.Value.Ids.Take(3).Select(id => new ChatAction($"Scheda di {id}", $"/stato {id}"))]);
        }
    }

    /// <summary>
    /// Once a day, on a weekday: the open cards that depend on someone ([chi:: Chicca]), the waiting ones first, with
    /// their role and, from the Persone note, when and how to reach them. So "sentire Chicca" is not forgotten.
    /// </summary>
    internal void PostPeopleOnCards()
    {
        var today = DateOnly.FromDateTime(Now);
        if (!_vault.IsAvailable || _state.PeopleNudgedOn == today || today.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday)
        {
            return;
        }

        _state.PeopleNudgedOn = today;
        SaveState();
        var cards = People.OnCards(ProjectBoard.Load(_vault, _settings.TaskIdPattern), LoadPeople().All);
        if (cards.Count == 0)
        {
            return;
        }

        const int Shown = 5;
        // Under each person, what to remember from the last episode with them (once per person).
        var episodes = Episodes.Read(EpisodesPath);
        var reminded = new HashSet<string>();
        string WithLesson(PersonOnCard card) =>
            People.Line(card, today)
            + (card.Person is { } p && reminded.Add(p.Name) && Episodes.LessonLine(episodes, p) is { Length: > 0 } lesson ? $"\n  {lesson}" : "");
        var text = "👥 **Persone da sentire** per le tue card:\n\n" + string.Join("\n", cards.Take(Shown).Select(WithLesson))
                   + (cards.Count > Shown ? $"\n- …e altre {cards.Count - Shown}" : "");
        // "✅ Sentita Chicca" for the first people listed: one click once you have talked to them.
        var contacted = cards.Take(Shown).Select(c => c.Person).OfType<Person>().DistinctBy(p => p.Name).Take(3)
            .Select(p => p.Nicknames.Count > 0 ? p.Nicknames[0] : p.Name)
            .Select(n => new ChatAction($"✅ Sentita {n}", $"/sentita {n}", "Segna che oggi l'hai sentita (pagina Persone)"));
        _conversation.Suggest(text,
            [.. contacted, .. cards[0].Item.Id is { } id ? new[] { new ChatAction($"Scheda di {id}", $"/stato {id}") } : []]);
    }

    /// <summary>
    /// A task just went to review and has no manual checklist yet: offers to have Claude write it from the changes
    /// (the flow's /test-manuali skill), right away since it is part of the work, not a mentor's aside.
    /// </summary>
    private void OfferChecklist(string id)
    {
        var commands = new AssistantCommands(_vault, _repo, Microsoft.Extensions.Options.Options.Create(_settings));
        if (commands.ManualTestProgress(id) is not null || !ClaudeSkills.Installed(_settings).Contains("test-manuali"))
        {
            return;
        }

        _conversation.Suggest($"🔍 {id} è passato in «Da controllare» e non ha ancora i test manuali. Creo la checklist dalle modifiche?",
            new ChatAction("🧪 Crea la checklist", $"/test-manuali {id}", "Claude la scrive in Test manuali/ dal diff del task"));
    }

    /// <summary>One question on the task just finished, saved to the journal with the answer.</summary>
    private async Task TaskRetroAsync(string id)
    {
        var task = new AssistantCommands(_vault, _repo, Microsoft.Extensions.Options.Options.Create(_settings)).DescribeTask(id)?.ToString() ?? id;
        var question = await GenerateAsync(MentorPrompts.TaskRetro(Settings, Today, task))
            ?? $"🎉 {task} è in revisione. Mentre è fresco: cosa ti ha sorpreso di questo task, e cosa rifaresti diversamente?";
        Ask(question, $"fine task {id}", rate: "retro-task");
    }
}
