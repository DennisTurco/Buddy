using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Buddy.Core.Repo;
using Buddy.Core.Vault;

namespace Buddy.App.Project;

/// <summary>
/// 📅 Settimana: what was done each day of a week, with ‹ › to go back in time.
/// </summary>
public partial class ProjectWindow
{
    private async Task<PageContent> WeekPageAsync(bool refresh)
    {
        if (!refresh && _weekCache is { } cached && cached.Offset == _weekOffset && DateTime.Now - cached.At < TimeSpan.FromMinutes(2))
        {
            return cached.Content;
        }

        var today = DateOnly.FromDateTime(DateTime.Today);
        var monday = today.AddDays(-(((int)today.DayOfWeek + 6) % 7) - 7 * _weekOffset);
        var sunday = monday.AddDays(6);

        // Commits of the user in the week, per day ("2026-11-03 subject").
        _repo ??= new GitRepo(Microsoft.Extensions.Options.Options.Create(_settings), TimeProvider.System);
        var commits = new Dictionary<DateOnly, List<string>>();
        if (_repo.IsAvailable)
        {
            var log = await Task.Run(() => _repo.GetLogAsync(TimeSpan.FromDays(today.DayNumber - monday.DayNumber + 1)));
            foreach (var line in log.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (line.Length > 11 && DateOnly.TryParse(line[..10], CultureInfo.InvariantCulture, out var day) && day >= monday && day <= sunday)
                {
                    (commits.TryGetValue(day, out var list) ? list : commits[day] = []).Add(line[11..]);
                }
            }
        }

        var closed = (_board?.Columns ?? []).Where(c => c.Key is "fatti" or "controllare")
            .SelectMany(c => c.Items.Select(i => (Column: c, Item: i)))
            .Where(x => x.Item.Date is { } d && d >= monday && d <= sunday)
            .ToList();
        var spending = _usage?.Days ?? new Dictionary<DateOnly, Buddy.Core.Claude.ClaudeUsage.ModelStat>();
        var diary = string.IsNullOrWhiteSpace(_settings.Mentor.JournalPath) ? null : Path.Combine(_settings.Mentor.JournalPath, "Diario");

        // Who you last heard on each day (only the latest contact per person is kept, in the Persone note).
        var people = LoadPeople().All;

        // Not only the code: commitments done and taken, calls, agreements and decisions, episodes with colleagues.
        var said = Said.All(_vault, _settings.ProjectPath);
        var activity = WeekActivity.Collect(said, CallTranscripts.List(_vault), Episodes.Read(Episodes.PathFor(_settings)), monday, sunday);
        var week = new StringBuilder(); // the week as shown, for the recap

        var sessions = WorkTimer.Sessions(monday, sunday);
        var cards = new List<PageCard>();
        for (var day = monday; day <= sunday; day = day.AddDays(1))
        {
            var chips = new List<Chip>();
            var body = new StringBuilder();
            if (sessions.Where(s => s.Day == day).Sum(s => s.Minutes) is var worked and > 0)
            {
                chips.Add(new Chip("⏱ " + WorkTimer.Format(TimeSpan.FromMinutes(worked)), ChipKind.Plain));
            }

            foreach (var person in people.Where(p => p.LastContact == day))
            {
                chips.Add(new Chip($"👥 {(person.Nicknames.Count > 0 ? person.Nicknames[0] : person.Name)}", ChipKind.Plain));
            }

            if (spending.TryGetValue(day, out var spent) && spent.Cost > 0)
            {
                chips.Add(new Chip($"💳 {spent.Cost.ToString("0.00", Italian)} $", spent.Cost > 3 ? ChipKind.Warm : ChipKind.Plain));
            }

            if (commits.TryGetValue(day, out var dayCommits))
            {
                chips.Add(new Chip($"⎇ {dayCommits.Count} commit", ChipKind.Plain));
                foreach (var subject in dayCommits.Take(4))
                {
                    body.AppendLine($"- {subject.Replace("`", "")}");
                }

                if (dayCommits.Count > 4)
                {
                    body.AppendLine($"- …e altri {dayCommits.Count - 4}");
                }
            }

            foreach (var (column, item) in closed.Where(x => x.Item.Date == day))
            {
                chips.Add(new Chip(column.Key == "fatti" ? $"✅ {item.Id} chiuso" : $"🔍 {item.Id} in revisione", ChipKind.Good));
            }

            if (activity.TryGetValue(day, out var did))
            {
                AddActivity(did, chips, body, today);
            }

            var mood = diary is null ? null : Mood(Path.Combine(diary, $"{day:yyyy-MM-dd}.md"));
            if (mood is { } m)
            {
                chips.Add(new Chip($"{(m >= 4 ? "🙂" : m == 3 ? "😐" : "🙁")} umore {m}/5", m >= 4 ? ChipKind.Good : m <= 2 ? ChipKind.Hot : ChipKind.Plain));
            }

            var weekend = day.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday;
            if (weekend && chips.Count == 0)
            {
                continue;
            }

            cards.Add(new PageCard(day.ToString("dddd d MMMM", Italian), day == today ? "oggi" : null, chips,
                body.Length > 0 ? NoteLinks.ToMarkdown(body.ToString()) : (chips.Count == 0 ? "*niente di registrato*" : null), null,
                day == today ? "#7FD1AE" : "#A0A4B8") { IsQuiet = chips.Count == 0 && body.Length == 0 && day != today });
            if (chips.Count > 0 || body.Length > 0)
            {
                week.AppendLine($"### {day.ToString("dddd d MMMM", Italian)}")
                    .AppendLine(string.Join(" · ", chips.Select(c => c.Text)))
                    .AppendLine(body.ToString().TrimEnd()).AppendLine();
            }
        }

        // Where the measured time went: one card, per tag, before the days.
        if (sessions.Count > 0)
        {
            var total = sessions.Sum(s => s.Minutes);
            var byTag = WorkTimer.ByTag(sessions);
            var byTask = sessions.GroupBy(s => s.Id).Select(g => (Id: g.Key, Minutes: g.Sum(s => s.Minutes))).OrderByDescending(x => x.Minutes).Take(5);
            cards.Insert(0, new PageCard("⏱ Tempo misurato col timer", WorkTimer.Format(TimeSpan.FromMinutes(total)) + " nella settimana",
                byTag.Select(t => new Chip($"{t.Tag} {WorkTimer.Format(TimeSpan.FromMinutes(t.Minutes))}", ChipKind.Plain)).ToList(),
                "Per task: " + string.Join(" · ", byTask.Select(x => $"{x.Id} {WorkTimer.Format(TimeSpan.FromMinutes(x.Minutes))}"))
                + "\n\n*Un task con più tag conta per ciascuno.*", null, "#E8B04B"));
            week.Insert(0, $"Tempo misurato: {WorkTimer.Format(TimeSpan.FromMinutes(total))} ({string.Join(", ", byTag.Select(t => $"{t.Tag} {WorkTimer.Format(TimeSpan.FromMinutes(t.Minutes))}"))})\n\n");
        }

        var weekCost = spending.Where(d => d.Key >= monday && d.Key <= sunday).Sum(d => d.Value.Cost);
        var done = activity.Values.Sum(a => a.Done.Count);
        var calls = activity.Values.Sum(a => a.Calls.Count);
        var agreed = activity.Values.Sum(a => a.Said.Count(e => e.Kind is SaidKind.Accordo or SaidKind.Decisione));
        _weekRecap = WeekActivity.RecapPrompt(monday, sunday, week.ToString(), said.Where(e => e.IsOpenCommitment).ToList(), today, _settings.Mentor.UserName);
        var content = new PageContent(
            $"Settimana dal {monday.ToString("d MMMM", Italian)} al {sunday.ToString("d MMMM", Italian)} · {commits.Values.Sum(c => c.Count)} commit · "
            + $"{closed.Count} task chiusi o in revisione · {done} impegni chiusi · {calls} call · {agreed} accordi e decisioni · "
            + $"{weekCost.ToString("0.00", Italian)} $ con Claude",
            null, cards,
            [
                new PageButton("‹ Settimana prima", "week:prev"),
                new PageButton("Settimana dopo ›", "week:next"),
                new PageButton("🧠 Recap della settimana", "week:recap",
                    "Claude scrive il recap da tutto quello che vedi qui: commit, task, impegni, call, accordi e decisioni, e cosa resta aperto"),
                new PageButton("↻ Aggiorna", "refresh"),
            ],
            "Niente in questa settimana.");
        _weekCache = (_weekOffset, DateTime.Now, content);
        return content;
    }

    /// <summary>The request behind "🧠 Recap della settimana", for the week on screen.</summary>
    private string? _weekRecap;

    /// <summary>A day's activity besides the commits, as chips and short lists on its card (at most 4 per list).</summary>
    private static void AddActivity(DayActivity did, List<Chip> chips, StringBuilder body, DateOnly today)
    {
        string Source(SaidEntry e) => e.SourceTitle is { } title && title != Said.Note ? $" *(call «{title}»)*" : "";
        void List(string heading, IReadOnlyList<string> lines)
        {
            if (lines.Count == 0)
            {
                return;
            }

            body.AppendLine().AppendLine($"**{heading}**").AppendLine();
            foreach (var line in lines.Take(4))
            {
                body.AppendLine($"- {line}");
            }

            if (lines.Count > 4)
            {
                body.AppendLine($"- …e altri {lines.Count - 4}");
            }
        }

        if (did.Done.Count > 0)
        {
            chips.Add(new Chip($"✅ {did.Done.Count} impegn{(did.Done.Count == 1 ? "o chiuso" : "i chiusi")}", ChipKind.Good));
        }

        if (did.Calls.Count > 0)
        {
            chips.Add(new Chip($"🎙 {did.Calls.Count} call", ChipKind.Plain));
        }

        var agreed = did.Said.Where(e => e.Kind is SaidKind.Accordo or SaidKind.Decisione).ToList();
        if (agreed.Count > 0)
        {
            chips.Add(new Chip($"🤝 {agreed.Count} accord{(agreed.Count == 1 ? "o o decisione" : "i e decisioni")}", ChipKind.Plain));
        }

        if (did.Episodes.Count > 0)
        {
            chips.Add(new Chip($"📓 {did.Episodes.Count} episod{(did.Episodes.Count == 1 ? "io" : "i")}", ChipKind.Plain));
        }

        List("Impegni chiusi", did.Done.Select(e => $"✔ {(e.Who.Length > 0 ? $"**{e.Who}** · " : "")}{e.Text}{Source(e)}").ToList());
        List("Call", did.Calls.Select(c => $"🎙 [[{Path.GetFileNameWithoutExtension(c.RelativePath)}|{c.Title}]]"
                                            + (c.People.Count > 0 ? $" con {string.Join(", ", c.People)}" : "")).ToList());
        List("Accordi e decisioni", agreed.Select(e => $"{(e.Kind == SaidKind.Decisione ? "⚖" : "🤝")} {(e.Who.Length > 0 ? $"**{e.Who}** · " : "")}{e.Text}{Source(e)}").ToList());
        List("Impegni presi", did.Taken.Where(e => !e.Done).Select(e => $"☐ {(e.Who.Length > 0 ? $"**{e.Who}** · " : "")}{e.Text}"
                                                                    + (e.Due is { } due ? $" · entro {due.ToString("d MMM", Italian)}{(due < today ? " ⚠" : "")}" : "")).ToList());
        List("Cose dette", did.Said.Where(e => e.Kind == SaidKind.Info).Select(e => $"💬 {(e.Who.Length > 0 ? $"**{e.Who}** · " : "")}{e.Text}").ToList());
        List("Episodi", did.Episodes.Select(e => $"📓 {e.Title}").ToList());
    }

    /// <summary>The mood of a day from its journal note ("umore 4", "4/5" in the check-out), or null.</summary>
    internal static int? Mood(string diaryFile)
    {
        if (!File.Exists(diaryFile))
        {
            return null;
        }

        try
        {
            var text = File.ReadAllText(diaryFile);
            var match = Regex.Match(text, @"umore[^0-9\n]{0,20}([1-5])\b|\b([1-5])\s*/\s*5\b", RegexOptions.IgnoreCase);
            return match.Success ? int.Parse(match.Groups[1].Success ? match.Groups[1].Value : match.Groups[2].Value, CultureInfo.InvariantCulture) : null;
        }
        catch (IOException)
        {
            return null;
        }
    }
}
