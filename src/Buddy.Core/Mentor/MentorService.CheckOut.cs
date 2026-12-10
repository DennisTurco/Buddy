using Buddy.Core.Vault;

namespace Buddy.Core.Mentor;

/// <summary>
/// The evening check-out with a draft of the day already filled in, and the quarter goals.
/// </summary>
public sealed partial class MentorService
{
    // ---- Check-out draft and quarter goals --------------------------------------------------------------------

    /// <summary>
    /// The evening question with a draft of the day already filled in from what the buddy saw — tasks closed or sent to
    /// review, commits, the pill, hours at the PC, the chats — so the answer is a correction, not a blank page.
    /// </summary>
    internal async Task<string> CheckOutWithDraftAsync()
    {
        var today = DateOnly.FromDateTime(Now);
        var lines = new List<string>();
        if (_vault.IsAvailable)
        {
            foreach (var column in ProjectBoard.Load(_vault, _settings.TaskIdPattern).Columns.Where(c => c.Key is "fatti" or "controllare"))
            {
                foreach (var item in column.Items.Where(i => i.Date == today))
                {
                    lines.Add($"{(column.Key == "fatti" ? "✅ chiuso" : "🔍 in revisione")} {item.Id} · {item.Title.Replace("`", "")}");
                }
            }
        }

        if (_repo.IsAvailable)
        {
            try
            {
                var commits = (await _repo.GetLogAsync(TimeSpan.FromDays(1))).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Where(l => l.StartsWith(today.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal))
                    .Select(l => l[11..]).ToList();
                if (commits.Count > 0)
                {
                    lines.Add($"⎇ {commits.Count} commit: {string.Join("; ", commits.Take(3))}{(commits.Count > 3 ? "…" : "")}");
                }
            }
            catch (Exception ex) when (ex is InvalidOperationException or IOException or System.ComponentModel.Win32Exception)
            {
                // no commits in the draft
            }
        }

        var pills = Path.Combine(Settings.JournalPath, "Pillole.md");
        if (File.Exists(pills) && File.ReadLines(pills).FirstOrDefault(l => l.StartsWith($"- {today:yyyy-MM-dd} ·", StringComparison.Ordinal)) is { } pill)
        {
            lines.Add($"💡 pillola: {pill.Split(" · ").Skip(2).FirstOrDefault()?.Split(" — ")[0] ?? pill}");
        }

        if (_state.ActiveDay == today && _state.TodayActiveMinutes >= 30)
        {
            lines.Add($"⌨ circa {_state.TodayActiveMinutes / 60.0:0.#} ore attive al PC");
        }

        var chats = _conversation.Archive?.List(15).Where(c => DateOnly.FromDateTime(c.Updated.LocalDateTime) == today).Select(c => c.Title).Take(4).ToList() ?? [];
        if (chats.Count > 0)
        {
            lines.Add($"💬 in chat: {string.Join("; ", chats)}");
        }

        var (heard, careQuestion) = PeopleHeardToday(today);
        if (heard.Count > 0)
        {
            lines.Add($"👥 sentite: {string.Join(", ", heard)}");
        }

        return (lines.Count == 0
                   ? MentorPrompts.CheckOut
                   : $"Fine giornata. Ecco una **bozza del diario** di oggi, da quello che ho visto:\n\n{string.Join('\n', lines.Select(l => "- " + l))}\n\n"
                     + "Correggila o completala: cosa è andato bene, cosa ti ha bloccato o rallentato, cosa faresti diversamente domani, "
                     + "e come ti senti da 1 a 5.")
               + careQuestion;
    }

    /// <summary>
    /// The people marked "sentita" today (Persone note) and, for those whose relationship needs care ("critico", "delicato", "da
    /// costruire"), a question for the check-out: how did it go, and is the relationship still what the note says? So the
    /// field stays true, and a difficult relationship is something to work on, not a label.
    /// </summary>
    internal (IReadOnlyList<string> Heard, string CareQuestion) PeopleHeardToday(DateOnly today)
    {
        var note = _vault.IsAvailable
            ? _vault.Notes.Where(n => n.Title.Equals(People.Note, StringComparison.OrdinalIgnoreCase)).OrderBy(n => n.RelativePath.Length).FirstOrDefault()
            : null;
        var heard = note is null ? [] : People.Parse(note.Content).Where(p => p.LastContact == today).ToList();
        var care = heard.Where(p => p.NeedsCare).ToList();
        var question = care.Count == 0 ? ""
            : $"\n\n🤝 Oggi hai sentito {string.Join(" e ", care.Select(p => $"**{p.Display}**"))}"
              + $" (rapporto «{string.Join("», «", care.Select(p => p.Relationship).Distinct())}»): com'è andata? Cosa ha funzionato nel modo di comunicare? "
              + "Se il rapporto è cambiato, aggiornalo con ✏ Modifica nella pagina Persone.";
        return (heard.Select(p => p.Nicknames.Count > 0 ? p.Nicknames[0] : p.Name).ToList(), question);
    }

    /// <summary>"## Obiettivi del trimestre" of Profilo.md, or null when it has none yet.</summary>
    private string? QuarterGoals()
    {
        var profile = Path.Combine(Settings.JournalPath, "Profilo.md");
        if (!File.Exists(profile))
        {
            return null;
        }

        var text = File.ReadAllText(profile).ReplaceLineEndings("\n");
        var start = text.IndexOf("## Obiettivi del trimestre", StringComparison.OrdinalIgnoreCase);
        if (start < 0)
        {
            return null;
        }

        var body = text[(start + "## Obiettivi del trimestre".Length)..];
        var end = body.IndexOf("\n## ", StringComparison.Ordinal);
        var section = (end < 0 ? body : body[..end]).Trim();
        return section.Length == 0 ? null : section;
    }

    /// <summary>"/obiettivi": shows the quarter's goals, or asks for two or three and has them written in Profilo.md.</summary>
    private void GoalsCommand(string argument)
    {
        var goals = QuarterGoals();
        if (goals is not null && !argument.Equals("nuovi", StringComparison.OrdinalIgnoreCase))
        {
            _conversation.PostMentor($"**Obiettivi del trimestre** (in Profilo.md)\n\n{goals}\n\nLa retro del venerdì misura la settimana su questi. "
                + "Per cambiarli: `/obiettivi nuovi`.");
            return;
        }

        var quarterEnd = new DateOnly(Now.Year, (Now.Month - 1) / 3 * 3 + 3, 1).AddMonths(1).AddDays(-1);
        var question = $"Scegliamo **2 o 3 obiettivi** per questo trimestre (fino al {quarterEnd:d MMMM}). Concreti e verificabili: "
                       + "per esempio «fare da solo con /guidami un task su due», «capire come funziona la nuova sincro fino a spiegarla al team», "
                       + "«stimare con un errore sotto il 30%». Quali sono i tuoi?";
        _conversation.PostMentor(question, answer => answer.Length == 0
            ? Task.CompletedTask
            : SaveWithClaudeAsync(MentorPrompts.SaveQuarterGoals(Settings, Today, quarterEnd, answer), "obiettivi del trimestre", [new(question, answer)]));
    }
}
