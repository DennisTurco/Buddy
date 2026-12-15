using System.Globalization;
using System.Text;
using Buddy.Core.Prompts;
using Buddy.Core.Vault;

namespace Buddy.Core.Chat;

/// <summary>
/// Deciding and risks from the chat: /decidi and /premortem ask Claude with what the project already knows (risks,
/// choices waiting, decisions), and the buttons of its answer write a risk, a decision or a choice to make
/// (/rischio, /decisione, /da-decidere), each change undoable.
/// </summary>
public sealed partial class AssistantCommands
{
    private VaultNote? ProjectNote(string title) => vault.IsAvailable
        ? vault.Notes.Where(n => n.Title.Equals(title, StringComparison.OrdinalIgnoreCase)).OrderBy(n => n.RelativePath.Length).FirstOrDefault()
        : null;

    /// <summary>The project's note with that title, or where a new one goes (the vault's root).</summary>
    private string NotePath(string title) =>
        ProjectNote(title) is { } note ? Path.Combine(Settings.ProjectPath, note.RelativePath) : Path.Combine(Settings.ProjectPath, title + ".md");

    /// <summary>What the project knows about its choices and risks, for Claude: open risks, choices waiting, latest decisions.</summary>
    public string StrategyContext(DateOnly today)
    {
        var text = new StringBuilder();
        var risks = ProjectNote(Risks.Note) is { } r ? Risks.Ranked(Risks.Parse(r.Content)) : [];
        text.AppendLine(risks.Count == 0 ? "Rischi registrati: nessuno." : "Rischi aperti (dal più grave):");
        foreach (var risk in risks.Take(10))
        {
            text.AppendLine($"- {risk.Title} ({Risks.Weight(risk)}{(risk.State == Risks.Happened ? ", ACCADUTO" : "")}){(risk.Mitigation is null ? "" : $" · mitigazione: {risk.Mitigation}")}");
        }

        var pending = ProjectNote(PendingDecisions.Note) is { } p ? PendingDecisions.Parse(p.Content) : [];
        text.AppendLine(pending.Count == 0 ? "Decisioni in sospeso: nessuna." : "Decisioni in sospeso:");
        foreach (var choice in pending.Take(10))
        {
            text.AppendLine($"- {choice.Question}{(choice.Who is null ? "" : $" · decide {choice.Who}")}{(choice.By is { } by ? $" · entro {by:yyyy-MM-dd}{(choice.IsLate(today) ? " (SCADUTA)" : "")}" : "")}");
        }

        var decisions = new[] { ProjectNote(Decisions.Note), SharedNotes.Read(Settings.SharedNotesPath, Decisions.Note, Settings.ProjectPath) }
            .OfType<VaultNote>().SelectMany(n => Decisions.Parse(n.Content, Settings.TaskIdPattern)).OrderByDescending(d => d.Date).Take(12).ToList();
        text.AppendLine(decisions.Count == 0 ? "Decisioni prese: nessuna registrata." : "Ultime decisioni prese:");
        foreach (var d in decisions)
        {
            text.AppendLine($"- {d.Date:yyyy-MM-dd} {d.What}{(d.Why is null or "—" ? "" : $" — perché: {d.Why}")}{(d.Outcome is { Verdict.Length: > 0 } o ? $" — esito: {o.Verdict}" : "")}");
        }

        var nos = LoadNotDoing();
        if (nos.Count > 0)
        {
            text.AppendLine("Cose che abbiamo deciso di NON fare (non riproporle senza un fatto nuovo):");
            foreach (var no in nos.Take(12))
            {
                text.AppendLine($"- {no.What}{(no.Why is null ? "" : $" — perché: {no.Why}")}");
            }
        }

        return text.ToString().TrimEnd();
    }

    private IReadOnlyList<NotDoingItem> LoadNotDoing() => ProjectNote(NotDoing.Note) is { } n ? NotDoing.Parse(n.Content) : [];

    private IReadOnlyList<SaidEntry> Commitments()
    {
        try
        {
            return vault.IsAvailable ? Said.All(vault, Settings.ProjectPath) : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private IReadOnlyList<Decision> ProjectDecisions() =>
        ProjectNote(Decisions.Note) is { } note ? Decisions.Parse(note.Content, Settings.TaskIdPattern) : [];

    /// <summary>The project's health as the chat can see it (risks, choices, colleagues, workload), and the workload.</summary>
    public (IReadOnlyList<HealthSignal> Signals, CapacityCheck? Capacity) Health(DateOnly today)
    {
        if (!vault.IsAvailable)
        {
            return ([], null);
        }

        var board = ProjectBoard.Load(vault, Settings.TaskIdPattern);
        var inProgress = board.Columns.Where(c => c.Key == "corso").Sum(c => c.Items.Count)
                         + board.Columns.Where(c => c.Key == "todo").Sum(c => c.Items.Count(i => i.InProgress));
        var capacity = ProjectHealth.Capacity(board, today, Settings.WeeklyHours);
        var risks = ProjectNote(Risks.Note) is { } r ? Risks.Parse(r.Content) : [];
        var pending = ProjectNote(PendingDecisions.Note) is { } p ? PendingDecisions.Parse(p.Content) : [];
        return (ProjectHealth.Signals(new HealthInputs(risks, pending, Commitments(), Settings.Mentor.UserName, 0, inProgress, 0, 0, capacity,
            Settings.LimitInProgress), today), capacity);
    }

    /// <summary>"/punto": the Friday ritual's message (see <see cref="WeeklyReview"/>).</summary>
    public string WeeklyReviewText(DateOnly today)
    {
        var (signals, capacity) = Health(today);
        var trend = HealthHistory.Record(Settings.ProjectPath, ProjectHealth.Level(signals), today);
        var last = ProjectNote(WeeklyReview.Note) is { } note ? WeeklyReview.Parse(note.Content).FirstOrDefault() : null;
        return WeeklyReview.Build(today, signals, trend, last, ProjectNote(Risks.Note) is { } r ? Risks.Parse(r.Content) : [],
            ProjectNote(PendingDecisions.Note) is { } p ? PendingDecisions.Parse(p.Content) : [], ProjectDecisions(), Commitments(),
            Settings.Mentor.UserName, capacity);
    }

    /// <summary>The priorities typed after "/punto", written (undoable) as the line of their week.</summary>
    public string SavePriorities(string reply, DateOnly today)
    {
        var items = WeeklyReview.ParseReply(reply);
        if (items.Count == 0)
        {
            return "Non ho trovato priorità nella risposta: riprova con `/punto`.";
        }

        var week = WeeklyReview.TargetWeek(today);
        var old = ProjectNote(WeeklyReview.Note) is { } note ? WeeklyReview.Parse(note.Content).FirstOrDefault(p => p.Week == week)?.Raw : null;
        var line = WeeklyReview.Format(week, items);
        if (!vault.IsAvailable)
        {
            return "Il vault del progetto non è raggiungibile.";
        }

        var path = NotePath(WeeklyReview.Note);
        try
        {
            AiChanges.Write(path, "punto della settimana", "priorità " + week, () =>
            {
                if (!File.Exists(path))
                {
                    File.WriteAllText(path, WeeklyReview.Template);
                }

                if (old is null)
                {
                    VaultWriter.InsertItemFirst(path, WeeklyReview.Section, line);
                }
                else
                {
                    VaultWriter.ReplaceBlock(path, old, line);
                }
            });
            vault.Refresh();
            return $"🎯 Priorità di {week} salvate:\n" + string.Join("\n", items.Select((p, i) => $"{i + 1}. {p}")) + "\n\nLe trovi nella Panoramica.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return $"Non riesco a scrivere le priorità: {ex.Message}";
        }
    }

    /// <summary>"/escalation …": a calm draft to whoever can unblock it (never sent).</summary>
    public string EscalationPrompt(string subject, DateOnly today) => PromptLibrary.Render("Strategy/escalation",
        ("today", today.ToString("yyyy-MM-dd (dddd)", Italian)), ("subject", subject.Trim()),
        ("manager", Settings.Mentor.Manager is { Length: > 0 } manager ? manager : "il mio responsabile"), ("context", StrategyContext(today)));

    /// <summary>"/retro-gestione": the last quarter's choices, risks and delegations, for Claude to find the patterns.</summary>
    public string ManagementRetroPrompt(DateOnly today, int days = 92) => PromptLibrary.Render("Strategy/management-retro",
        ("today", today.ToString("yyyy-MM-dd (dddd)", Italian)), ("period", $"gli ultimi {days / 30} mesi (dal {today.AddDays(-days):yyyy-MM-dd})"),
        ("record", ManagementRecord(today, today.AddDays(-days))), ("proposal_lines", PromptLibrary.Render("Strategy/proposal-lines")));

    /// <summary>What happened to the decisions, risks, choices and delegations since <paramref name="from"/>, in lines.</summary>
    public string ManagementRecord(DateOnly today, DateOnly from)
    {
        var text = new StringBuilder();
        var decisions = ProjectDecisions().Where(d => d.Date is null || d.Date >= from || d.Outcome?.Date >= from).ToList();
        var judged = decisions.Where(d => d.Outcome is { Verdict.Length: > 0 }).ToList();
        text.AppendLine($"Decisioni del periodo: {decisions.Count}, di cui riviste {judged.Count} ("
                        + string.Join(", ", Decisions.Tally(judged).Select(t => $"{t.Verdict} {t.Count}")) + $"), {decisions.Count(d => d.AwaitsOutcome(today))} ancora da rivedere, "
                        + $"{decisions.Count(d => d.Expected is null)} senza un «cosa mi aspetto».");
        foreach (var d in judged.Where(d => d.Outcome!.Verdict != Decisions.Verdicts[0]))
        {
            text.AppendLine($"- {d.Outcome!.Verdict}: {d.What} — ti aspettavi: {d.Expected ?? "(non scritto)"} — è andata: {d.Outcome.Text}");
        }

        var risks = ProjectNote(Risks.Note) is { } r ? Risks.Parse(r.Content).Where(x => x.Date is null || x.Date >= from || x.IsOpen).ToList() : [];
        text.AppendLine($"Rischi: {risks.Count} nel periodo; accaduti {risks.Count(x => x.State == Risks.Happened)}, mitigati {risks.Count(x => x.State == Risks.Mitigated)}, "
                        + $"aperti alti {risks.Count(x => x.IsOpen && x.Level == RiskLevel.High)}, senza mitigazione {risks.Count(x => x.IsOpen && x.Mitigation is null)}.");
        foreach (var x in risks.Where(x => x.State == Risks.Happened))
        {
            text.AppendLine($"- accaduto: {x.Title} ({Risks.Weight(x)}){(x.Mitigation is null ? ", nessuna mitigazione" : $", mitigazione: {x.Mitigation}")}");
        }

        var pending = ProjectNote(PendingDecisions.Note) is { } p ? PendingDecisions.Parse(p.Content) : [];
        text.AppendLine($"Decisioni in sospeso ora: {pending.Count}, scadute {pending.Count(x => x.IsLate(today))}.");
        var others = Commitments().Where(c => c.Kind == SaidKind.Impegno && !Said.IsMe(c.Who, Settings.Mentor.UserName) && c.Date >= from).ToList();
        text.AppendLine($"Impegni presi da colleghi nel periodo: {others.Count}; chiusi {others.Count(c => c.Done)}, scaduti e aperti {others.Count(c => c.IsLate(today))}, senza scadenza {others.Count(c => c.Due is null)}.");
        foreach (var person in others.Where(c => c.IsLate(today)).GroupBy(c => c.Who).OrderByDescending(g => g.Count()).Take(5))
        {
            text.AppendLine($"- {person.Key}: {person.Count()} scaduti ({string.Join("; ", person.Take(3).Select(c => c.Text))})");
        }

        var nos = LoadNotDoing().Where(n => n.Date is null || n.Date >= from).ToList();
        if (nos.Count > 0)
        {
            text.AppendLine($"Cose decise di non fare nel periodo: {string.Join("; ", nos.Select(n => n.What))}.");
        }

        return text.ToString().TrimEnd();
    }

    /// <summary>"/non-facciamo cosa | perché".</summary>
    public string AddNotDoing(string payload, DateOnly today)
    {
        var p = StrategyProposals.Parts(payload, 2);
        if (p[0].Length == 0)
        {
            return "Formato: `/non-facciamo cosa | perché`.";
        }

        var line = NotDoing.Format(today, p[0], p[1], null, null);
        return WriteLine(NotDoing.Note, NotDoing.Template, NotDoing.Section, line, "non facciamo: " + p[0],
            $"🚫 Aggiunta a Non facciamo: **{p[0]}** (Claude non la riproporrà).");
    }

    /// <summary>"/decidi …": options, weighted criteria, what we do not know, cost of waiting, a recommendation.</summary>
    public string DecidePrompt(string question, DateOnly today) => PromptLibrary.Render("Strategy/decide",
        ("today", today.ToString("yyyy-MM-dd (dddd)", Italian)), ("question", question.Trim()), ("context", StrategyContext(today)),
        ("proposal_lines", PromptLibrary.Render("Strategy/proposal-lines")));

    /// <summary>"/premortem …": it failed; why, the early signs and the cheapest mitigations.</summary>
    public string PremortemPrompt(string subject, DateOnly today) => PromptLibrary.Render("Strategy/premortem",
        ("today", today.ToString("yyyy-MM-dd (dddd)", Italian)), ("subject", subject.Trim()), ("horizon", "sei mesi"),
        ("context", StrategyContext(today)), ("proposal_lines", PromptLibrary.Render("Strategy/proposal-lines")));

    private static DateOnly? DayIn(string text) =>
        System.Text.RegularExpressions.Regex.Match(text, @"\d{4}-\d{2}-\d{2}") is { Success: true } m
        && DateOnly.TryParseExact(m.Value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) ? day : null;

    private static int LevelIn(string text)
    {
        var word = text.Trim().ToLowerInvariant();
        return word.StartsWith("alt", StringComparison.Ordinal) ? 3 : word.StartsWith("bass", StringComparison.Ordinal) ? 1 : 2;
    }

    /// <summary>Writes one line in a project note (created when missing), undoable; returns what to say.</summary>
    private string WriteLine(string title, string template, string section, string line, string summary, string done)
    {
        if (!vault.IsAvailable)
        {
            return "Il vault del progetto non è raggiungibile.";
        }

        var path = NotePath(title);
        try
        {
            AiChanges.Write(path, "proposta accettata in chat", summary, () =>
            {
                if (!File.Exists(path))
                {
                    File.WriteAllText(path, template);
                }

                VaultWriter.InsertItemFirst(path, section, line);
            });
            vault.Refresh();
            return done;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return $"Non riesco a scrivere in {title}: {ex.Message}";
        }
    }

    /// <summary>"/rischio titolo | probabilità | impatto | segnale | mitigazione".</summary>
    public string AddRisk(string payload, DateOnly today)
    {
        var p = StrategyProposals.Parts(payload, 5);
        if (p[0].Length == 0)
        {
            return "Formato: `/rischio titolo | probabilità | impatto | segnale | mitigazione`.";
        }

        var line = Risks.Format(today, p[0], LevelIn(p[1]), LevelIn(p[2]), null, p[3], p[4]);
        return WriteLine(Risks.Note, Risks.Template, Risks.Section, line, "rischio: " + p[0], $"⚠ Registrato tra i rischi: **{p[0]}** (pagina ⚖ Decisioni e rischi → Rischi).");
    }

    /// <summary>"/decisione cosa | perché | cosa ti aspetti | AAAA-MM-GG".</summary>
    public string AddDecision(string payload, DateOnly today)
    {
        var p = StrategyProposals.Parts(payload, 4);
        if (p[0].Length == 0)
        {
            return "Formato: `/decisione cosa | perché | cosa ti aspetti | AAAA-MM-GG in cui rivederla`.";
        }

        var line = Decisions.Format(today, p[0], p[1], null, DayIn(p[3]), p[2].Length > 0 ? p[2] : null);
        return WriteLine(Decisions.Note, Decisions.Template, Decisions.Section, line, "decisione: " + p[0], $"⚖ Registrata tra le decisioni: **{p[0]}**.");
    }

    /// <summary>"/da-decidere domanda | chi | AAAA-MM-GG | cosa costa non decidere".</summary>
    public string AddPendingDecision(string payload, DateOnly today)
    {
        var p = StrategyProposals.Parts(payload, 4);
        if (p[0].Length == 0)
        {
            return "Formato: `/da-decidere domanda | chi decide | AAAA-MM-GG entro cui | cosa costa non decidere`.";
        }

        var who = p[1].Length == 0 ? null : People.Find(AllPeople(), p[1])?.Name ?? p[1];
        var line = PendingDecisions.Format(today, p[0], who, DayIn(p[2]), p[3], null, null);
        return WriteLine(PendingDecisions.Note, PendingDecisions.Template, PendingDecisions.Section, line, "da decidere: " + p[0], $"❓ Aggiunta alle decisioni in sospeso: **{p[0]}**.");
    }
}
