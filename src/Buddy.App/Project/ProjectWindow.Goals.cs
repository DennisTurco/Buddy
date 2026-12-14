using System.Text;
using Buddy.Core.Vault;

namespace Buddy.App.Project;

/// <summary>
/// 🎯 Obiettivi: the board seen by goal instead of by step. Each goal of the Obiettivi note (or named on a card with
/// [obiettivo:: Nome]) is a card with how much is closed, what is in progress or waiting, and the open tasks; the open
/// work serving no goal comes last, so it shows. "🧭 Prossimo passo" asks Claude what would move the goal forward.
/// </summary>
public partial class ProjectWindow
{
    /// <summary>The goals to offer in a task's form: the note's and those already on cards.</summary>
    private IReadOnlyList<string> GoalNames() =>
        _board is null ? []
            : Goals.Group(_board, NoteTitled(Goals.Note) is { } note ? Goals.Parse(note.Content) : [])
                .Select(p => p.Goal.Name).Where(n => n != Goals.NoGoal)
                .Concat(CompanyGoals.Read(_settings).Select(g => g.Name)) // the company's too: a task can serve one of them
                .Distinct(StringComparer.CurrentCultureIgnoreCase).ToList();

    /// <summary>The name the active project's tasks show under a company goal.</summary>
    private string ActiveProjectName =>
        string.IsNullOrWhiteSpace(_settings.ActivePreset) ? Path.GetFileName(_settings.ProjectPath.TrimEnd('/', '\\')) : _settings.ActivePreset;

    private PageContent GoalsPage(string filter)
    {
        if (_board is null)
        {
            return new PageContent("", null, [], [], "La bacheca non è disponibile.");
        }

        var note = NoteTitled(Goals.Note);
        // The company's goals first (the shared notes), with the tasks of all its projects that serve them.
        var company = CompanyGoals.Load(_settings, _board, ActiveProjectName);
        bool OfCompany(GoalProgress p) => company.Any(c => string.Equals(c.Goal.Name.Trim(), p.Goal.Name.Trim(), StringComparison.CurrentCultureIgnoreCase));
        var progress = Goals.Group(_board, note is null ? [] : Goals.Parse(note.Content)).Where(p => !OfCompany(p)).ToList();
        bool Shown(GoalProgress p) => filter.Length == 0
                                      || p.Goal.Name.Contains(filter, StringComparison.CurrentCultureIgnoreCase)
                                      || p.Open.Concat(p.Done).Any(i => i.Item.Matches(filter));
        var cards = company.Where(Shown).Select(p => GoalCard(p, null, ofCompany: true))
            .Concat(progress.Where(Shown).Select(p => GoalCard(p, note))).ToList();

        var goals = progress.Count(p => p.Goal.Name != Goals.NoGoal);
        var loose = progress.FirstOrDefault(p => p.Goal.Name == Goals.NoGoal)?.Open.Count ?? 0;
        var companyLine = company.Count == 0 ? "" : $"{company.Count} dell'azienda · ";
        return new PageContent(
            goals == 0 && company.Count == 0
                ? "Il lavoro visto per obiettivo: scrivi gli obiettivi del progetto e collega i task con [obiettivo:: Nome]"
                : companyLine + $"{goals} {(goals == 1 ? "obiettivo" : "obiettivi")} del progetto"
                  + (loose > 0 ? $" · {loose} task aperti senza obiettivo" : " · ogni task aperto serve un obiettivo"),
            null, cards,
            [
                new PageButton("＋ Nuovo obiettivo", "goal:new", "Una riga in Obiettivi.md: il risultato e perché conta"),
                new PageButton("📝 Nota Obiettivi", "goal:note", "Apri la nota per riordinare o riscrivere gli obiettivi"),
            ],
            filter.Length > 0 ? "Nessun obiettivo corrisponde alla ricerca."
                : "Nessun obiettivo ancora. Aggiungine uno con «＋ Nuovo obiettivo», poi nei task scrivi [obiettivo:: Nome] (o sceglilo in ✏ Modifica).");
    }

    private PageCard GoalCard(GoalProgress p, VaultNote? note, bool ofCompany = false)
    {
        var loose = p.Goal.Name == Goals.NoGoal;
        var chips = new List<Chip>();
        if (ofCompany)
        {
            chips.Add(new Chip(SharedNotes.Label, ChipKind.Plain));
            if (p.Goal.Who.Length > 0)
            {
                chips.Add(new Chip(p.Goal.Who, ChipKind.Plain));
            }
        }

        if (!loose)
        {
            chips.Add(p.Percent is { } percent
                ? new Chip($"{p.Done.Count}/{p.Done.Count + p.Open.Count} chiusi · {percent}%", percent >= 70 ? ChipKind.Good : ChipKind.Plain)
                : new Chip("nessun task", ChipKind.Warm));
        }

        if (!loose && GoalDeadlines.Label(p, DateOnly.FromDateTime(DateTime.Today)) is { } when)
        {
            chips.Add(new Chip(when, GoalDeadlines.Pace(p, DateOnly.FromDateTime(DateTime.Today)) switch
            {
                GoalPace.Late => ChipKind.Hot,
                GoalPace.AtRisk => ChipKind.Warm,
                GoalPace.Reached => ChipKind.Good,
                _ => ChipKind.Plain,
            }));
        }

        if (ofCompany && p.Percent is { } now
            && GoalHistory.Label(GoalHistory.Trend(CompanyGoals.CompanyKey(_settings), p.Goal.Name, DateOnly.FromDateTime(DateTime.Today)), now) is { } trend)
        {
            chips.Add(new Chip(trend, trend.StartsWith("fermo", StringComparison.Ordinal) ? ChipKind.Warm : ChipKind.Plain));
        }

        if (p.InProgress.Count() is > 0 and var running)
        {
            chips.Add(new Chip($"▶ {running} in corso", ChipKind.Plain));
        }

        if (p.Waiting.Count() is > 0 and var waiting)
        {
            chips.Add(new Chip($"⏸ {waiting} in attesa", ChipKind.Hot));
        }

        if (p.Ideas.Count > 0)
        {
            chips.Add(new Chip($"💡 {p.Ideas.Count} {(p.Ideas.Count == 1 ? "idea" : "idee")}", ChipKind.Plain));
        }

        var body = new StringBuilder();
        if (!loose && p.Goal.Description.Length > 0)
        {
            body.Append(p.Goal.Description).Append("\n\n");
        }

        if (p.Goal.Milestones.Length > 0)
        {
            body.Append("**Traguardi:** ").Append(p.Goal.Milestones).Append("\n\n");
        }

        // The steps nearest to done first: what to review, what runs, what waits, what is to do.
        foreach (var item in p.Open.OrderBy(i => Array.IndexOf(["controllare", "corso", "attesa", "todo"], i.Column.Key)).Take(8))
        {
            body.Append("- ");
            if (item.Item.Id is { } id)
            {
                body.Append("**").Append(id).Append("** ");
            }

            body.Append(PlainTitle(item.Item.Title, 110)).Append(" · *").Append(item.Column.Title.ToLowerInvariant()).Append('*');
            if (ofCompany && item.Project is { } project)
            {
                body.Append(" · ").Append(project); // which of the company's projects
            }
            if (item.Column.Key == "attesa" && item.Item.Field("fino", "motivo") is { } why)
            {
                body.Append(" — ").Append(why);
            }

            body.Append('\n');
        }

        if (p.Open.Count > 8)
        {
            body.Append($"- … e altri {p.Open.Count - 8}\n");
        }
        else if (p.Open.Count == 0 && p.Done.Count > 0 && !loose) // with no task at all the "nessun task" chip says it
        {
            body.Append("Niente di aperto: è raggiunto, o manca il prossimo passo?");
        }

        return new PageCard(loose ? Goals.NoGoal : p.Goal.Name, loose ? p.Goal.Description : null, chips,
            NoteLinks.ToMarkdown(body.ToString().TrimEnd()), loose ? null : note?.RelativePath,
            loose ? "#A29DB8" : p.Percent >= 70 ? "#5FBF77" : p.Waiting.Any() ? "#FF8A65" : "#F2B544")
        {
            OpensPanel = true,
            Actions = loose ? [] : [new PageCardAction("🧭 Prossimo passo", "Chiedi a Claude cosa farebbe avanzare questo obiettivo", NextStepRequest(p, ofCompany))],
        };
    }

    /// <summary>What Claude is asked for a goal: where it stands, and the most useful next step (proposed, not written).</summary>
    private static string NextStepRequest(GoalProgress p, bool ofCompany = false)
    {
        static string Line(GoalItem i) => $"- [{i.Column.Title}{(i.Project is { } project ? " · " + project : "")}] {(i.Item.Id is { } id ? id + " " : "")}{i.Item.Title}";
        var text = new StringBuilder($"/c Obiettivo {(ofCompany ? "dell'azienda (note comuni, vale per tutti i suoi progetti)" : "del progetto")}: «{p.Goal.Name}»");
        if (p.Goal.Description.Length > 0)
        {
            text.Append($" ({p.Goal.Description})");
        }

        if (p.Goal.Who.Length > 0)
        {
            text.Append($". Lo segue: {p.Goal.Who}");
        }

        if (p.Goal.Milestones.Length > 0)
        {
            text.Append($". Traguardi: {p.Goal.Milestones}");
        }

        text.Append(".\nChiusi: ").Append(p.Done.Count).Append('\n');
        foreach (var item in p.Open.Concat(p.Ideas))
        {
            text.Append(Line(item)).Append('\n');
        }

        text.Append("Siamo sulla strada giusta per raggiungerlo? Qual è il prossimo passo più utile, cosa manca e cosa toglierei? "
                    + "Se servono task nuovi proponili, senza scriverli nelle note.");
        return text.ToString();
    }

    private async Task NewGoalAsync()
    {
        var values = await Settings.Dialogs.FormAsync(this, "Nuovo obiettivo",
            new Settings.Dialogs.Field("Obiettivo", Required: true, Hint: "Il risultato, breve: es. «Primi 10 clienti paganti»"),
            new Settings.Dialogs.Field("Entro il", IsDate: true, Hint: "Facoltativo: dice se è a rischio"),
            new Settings.Dialogs.Field("Perché conta, o come capisci di averlo raggiunto", Multiline: true, Height: 90, Prepare: SuggestLinks));
        if (values is null)
        {
            return;
        }

        var path = NoteTitled(Goals.Note) is { } note ? FullPath(note.RelativePath) : FullPath(Goals.Note + ".md");
        // The date goes in the text the way GoalDeadlines reads it ("entro il 15/01/2027").
        var due = DateOnly.TryParse(values[1], System.Globalization.CultureInfo.InvariantCulture, out var day) ? $"entro il {day:dd/MM/yyyy}" : "";
        var why = string.Join(" — ", new[] { due, values[2].ReplaceLineEndings(" ").Trim() }.Where(t => t.Length > 0));
        var line = Goals.Format(values[0].Replace("[", "(").Replace("]", ")"), why);
        if (await WriteAsync(() =>
            {
                var text = File.Exists(path) ? File.ReadAllText(path) : Goals.Template.Replace("\n", Environment.NewLine);
                var newline = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
                VaultWriter.WriteAtomic(path, text.TrimEnd() + newline + (text.Contains("\n- ", StringComparison.Ordinal) ? "" : newline) + line + newline);
            }))
        {
            AfterEdit();
        }
    }
}
