using System.Text;
using Buddy.Core;
using Buddy.Core.Vault;

namespace Buddy.App.Project;

/// <summary>
/// 🏢 Azienda: the company the project belongs to (its shared notes folder) at a glance — its projects with their tasks,
/// its goals with their progress, the commitments still open in any of its projects, its latest calls, its people and its
/// decisions. Shown only when the project has a shared notes folder; each card leads to the page or note with the details.
/// </summary>
public partial class ProjectWindow
{
    private const string CompanyFolderAction = "company:folder";

    /// <summary>A project's card on the Azienda page: a click switches to that project (see <see cref="PresetRequested"/>).</summary>
    private const string ProjectTarget = "project:";

    /// <summary>The company's name (the shared folder's, or its parent's: Shard/Comune → "Shard").</summary>
    private string CompanyName => ProjectGroups.CompanyName(_settings.SharedNotesPath) ?? "Azienda";

    private const string CompanyMeetingAction = "company:meeting";

    /// <summary>The company's projects with their boards, the active one first (its live board).</summary>
    private List<(string Name, string Path, ProjectBoard? Board)> CompanyBoards()
    {
        var projects = new List<(string Name, string Path, ProjectBoard? Board)> { (ActiveProjectName, _settings.ProjectPath, _board) };
        projects.AddRange(Said.CompanyProjects(_settings).Select(p => (p.Name, p.ProjectPath, (ProjectBoard?)ProjectBoard.LoadFolder(p.ProjectPath, p.TaskIdPattern ?? _settings.TaskIdPattern))));
        return projects;
    }

    /// <summary>«Prepara la riunione»: Claude writes the agenda of the company's next meeting from its state (see <see cref="CompanyMeeting"/>).</summary>
    private void PrepareCompanyMeeting()
    {
        if (!SharedNotes.Has(_settings))
        {
            return;
        }

        var boards = CompanyBoards().Where(p => p.Board is not null).Select(p => (p.Name, p.Board!)).ToList();
        var decisions = SharedNoteTitled(Decisions.Note) is { } note ? Decisions.Parse(note.Content, _settings.TaskIdPattern) : [];
        ClaudeRequested?.Invoke(CompanyMeeting.Prompt(_settings, CompanyGoals.Load(_settings, _board ?? new ProjectBoard([], [], []), ActiveProjectName), Said.Company(_vault, _settings),
            boards, CallTranscripts.Shared(_settings), decisions, DateOnly.FromDateTime(DateTime.Today)));
    }

    private PageContent CompanyPage(string filter)
    {
        if (!SharedNotes.Has(_settings))
        {
            return new PageContent("", null, [], [],
                "Questo progetto non ha note comuni con altri progetti: impostale in Impostazioni › Progetto › «Note comuni con altri progetti».");
        }

        var cards = new List<PageCard>();
        var today = DateOnly.FromDateTime(DateTime.Today);

        // The projects, the active one first, with what is open on their boards.
        var projects = CompanyBoards();
        foreach (var (name, path, board) in projects)
        {
            int Count(string key) => board?.Columns.FirstOrDefault(c => c.Key == key)?.Items.Count ?? 0;
            var chips = new List<Chip>();
            if (name == ActiveProjectName)
            {
                chips.Add(new Chip("questo progetto", ChipKind.Good));
            }

            foreach (var (key, word, kind) in new[] { ("corso", "in corso", ChipKind.Warm), ("todo", "da fare", ChipKind.Plain), ("attesa", "in attesa", ChipKind.Plain), ("controllare", "da controllare", ChipKind.Plain) })
            {
                if (Count(key) > 0)
                {
                    chips.Add(new Chip($"{Count(key)} {word}", kind));
                }
            }

            var doing = board?.Columns.FirstOrDefault(c => c.Key == "corso")?.Items.Take(3).Select(i => $"- {(i.Id is { } id ? $"**{id}** " : "")}{PlainTitle(i.Title, 90)}").ToList() ?? [];
            var body = doing.Count > 0 ? "In corso:\n" + string.Join('\n', doing) : board is null ? "_Bacheca non trovata._" : "_Niente in corso._";
            var current = name == ActiveProjectName;
            cards.Add(new PageCard(name, current ? path : $"{path} · click per aprirlo", chips, NoteLinks.ToMarkdown(body), current ? null : ProjectTarget + name, "#8FB8E8"));
        }

        // The goals, one line each with the progress over all the projects.
        var goals = CompanyGoals.Load(_settings, _board ?? new ProjectBoard([], [], []), ActiveProjectName);
        if (goals.Count > 0)
        {
            var body = new StringBuilder();
            foreach (var g in goals)
            {
                body.Append("- **").Append(g.Goal.Name).Append("** · ")
                    .Append(g.Percent is { } percent ? $"{percent}% ({g.Done.Count}/{g.Done.Count + g.Open.Count} task)" : "nessun task")
                    .Append(g.Goal.Who.Length > 0 ? $" · {g.Goal.Who}" : "")
                    .Append(GoalDeadlines.Label(g, today) is { } when ? $" · _{when}_" : "")
                    .Append(g.Percent is { } now && GoalHistory.Label(GoalHistory.Trend(CompanyGoals.CompanyKey(_settings), g.Goal.Name, today), now) is { } trend ? $" · {trend}" : "")
                    .Append('\n');
            }

            var idle = goals.Count(g => g.Open.Count == 0);
            var risky = goals.Count(g => GoalDeadlines.Pace(g, today) is GoalPace.AtRisk or GoalPace.Late);
            var goalChips = new List<Chip>();
            if (risky > 0)
            {
                goalChips.Add(new Chip($"{risky} a rischio o scadut{(risky == 1 ? "o" : "i")}", ChipKind.Hot));
            }

            if (idle > 0)
            {
                goalChips.Add(new Chip($"{idle} senza task aperti", ChipKind.Warm));
            }

            cards.Add(new PageCard($"Obiettivi ({goals.Count})", "il dettaglio nella pagina Obiettivi", goalChips, body.ToString().TrimEnd(), CompanyGoals.NotePath(_settings), "#F2B544"));
        }

        // The commitments still open, in any project: the late ones first.
        var open = Said.Company(_vault, _settings).Where(e => e.IsOpenCommitment)
            .OrderBy(e => e.Due ?? DateOnly.MaxValue).ThenByDescending(e => e.Date).ToList();
        if (open.Count > 0)
        {
            var late = open.Count(e => e.IsLate(today));
            var lines = open.Take(10).Select(e => $"- {(e.IsLate(today) ? "**scaduto** · " : e.Due is { } due ? $"entro {due:d MMM} · " : "")}"
                                                   + $"{e.Who}: {e.Text.Trim()}{(Said.SourceLabel(e) is { Length: > 0 } where ? $" · _{where}_" : "")}");
            cards.Add(new PageCard($"Impegni aperti ({open.Count})", "di tutti i progetti · spuntali nella pagina Impegni",
                late > 0 ? [new Chip($"{late} scadut{(late == 1 ? "o" : "i")}", ChipKind.Hot)] : [],
                NoteLinks.ToMarkdown(string.Join('\n', lines) + (open.Count > 10 ? $"\n\n…e altri {open.Count - 10}." : "")), null, "#7FD1AE"));
        }

        // The company's calls.
        var calls = CallTranscripts.Shared(_settings);
        if (calls.Count > 0)
        {
            var lines = calls.Take(5).Select(c => $"- {(c.Date == DateOnly.MinValue ? "" : $"{c.Date:d MMM} · ")}**{c.Title}**"
                                                  + (c.OpenActions > 0 ? $" · {c.OpenActions} azion{(c.OpenActions == 1 ? "e" : "i")} da fare" : ""));
            cards.Add(new PageCard($"Call dell'azienda ({calls.Count})", "aprile nella pagina Trascrizioni", [], string.Join('\n', lines), null, "#6AB7C9"));
        }

        // The company's people and its latest decisions.
        var book = LoadPeople();
        var sharedPeople = book.All.Where(book.IsShared).ToList();
        if (sharedPeople.Count > 0)
        {
            var lines = sharedPeople.Take(12).Select(p => $"- **{p.Display}**{(p.Role.Length > 0 ? $" · {p.Role}" : "")}");
            cards.Add(new PageCard($"Persone comuni ({sharedPeople.Count})", "le schede nella nota comune", [],
                string.Join('\n', lines) + (sharedPeople.Count > 12 ? "\n\n…" : ""), book.SharedFile, "#E39BC4"));
        }

        if (SharedNoteTitled(Decisions.Note) is { } decisionsNote && Decisions.Parse(decisionsNote.Content, _settings.TaskIdPattern) is { Count: > 0 } decisions)
        {
            var lines = decisions.Take(5).Select(d => $"- {(d.Date is { } date ? $"{date:d MMM yyyy} · " : "")}{PlainTitle(d.What, 120)}");
            cards.Add(new PageCard($"Decisioni comuni ({decisions.Count})", "le ultime", [], string.Join('\n', lines),
                Path.Combine(_settings.SharedNotesPath, decisionsNote.RelativePath), "#F2B544"));
        }

        var shown = cards.Where(c => filter.Length == 0 || c.Title.Contains(filter, StringComparison.CurrentCultureIgnoreCase)
                                                         || (c.Markdown?.Contains(filter, StringComparison.CurrentCultureIgnoreCase) ?? false)).ToList();
        return new PageContent(
            $"{CompanyName} · {projects.Count} progett{(projects.Count == 1 ? "o" : "i")}: {string.Join(", ", projects.Select(p => p.Name))} · note comuni in {_settings.SharedNotesPath}",
            null, shown,
            [
                new PageButton("🧠 Prepara la riunione", CompanyMeetingAction, "Claude scrive l'ordine del giorno della prossima riunione: cosa decidere, obiettivi a rischio, impegni scaduti, aggiornamenti dei progetti"),
                new PageButton("📁 Apri le note comuni", CompanyFolderAction, "La cartella delle note comuni dell'azienda"),
            ],
            filter.Length > 0 ? "Niente corrisponde alla ricerca." : "Ancora niente di comune.");
    }
}
