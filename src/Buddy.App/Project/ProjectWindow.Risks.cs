using System.Globalization;
using System.Text;
using Buddy.Core.Vault;

namespace Buddy.App.Project;

/// <summary>
/// ⚠ Rischi and ❓ Da decidere, tabs of Decisioni: what could go wrong (a 3×3 matrix of probability and impact, then
/// one card per risk, the worst first) and the choices waiting for someone, by when, with what it costs to wait.
/// From here Claude helps: a pre-mortem proposes risks, «Aiutami a decidere» weighs the options of a choice.
/// </summary>
public partial class ProjectWindow
{
    private const string RiskEditAction = "risk:edit:";
    private const string RiskStateAction = "risk:state:";
    private const string PendingEditAction = "pending:edit:";
    private const string PendingDecideAction = "pending:decide:";

    private static string IsoDay(DateOnly? day) => day?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "";

    private static DateOnly? ParseDay(string text) =>
        DateOnly.TryParse(text, CultureInfo.InvariantCulture, out var day) ? day : null;

    private string ProjectNotePath(string title) =>
        NoteTitled(title) is { } note ? FullPath(note.RelativePath) : FullPath(title + ".md");

    private IReadOnlyList<Risk> LoadRisks() => NoteTitled(Risks.Note) is { } note ? Risks.Parse(note.Content) : [];

    private IReadOnlyList<PendingDecision> LoadPending() => NoteTitled(PendingDecisions.Note) is { } note ? PendingDecisions.Parse(note.Content) : [];

    // ---- Rischi -------------------------------------------------------------------------------------------------

    private PageContent RisksPage(string filter)
    {
        var all = LoadRisks();
        var today = DateOnly.FromDateTime(DateTime.Today);
        var open = Risks.Ranked(all);
        var others = all.Where(r => !r.IsOpen).OrderByDescending(r => r.Date).ToList();
        var shown = open.Concat(others).Where(r => filter.Length == 0 || r.Raw.Contains(filter, StringComparison.CurrentCultureIgnoreCase)).ToList();
        var cards = shown.Select(r =>
        {
            var chips = new List<Chip>
            {
                new(r.Level switch { RiskLevel.High => "⚠ alto", RiskLevel.Medium => "medio", _ => "basso" },
                    !r.IsOpen ? ChipKind.Plain : r.Level switch { RiskLevel.High => ChipKind.Hot, RiskLevel.Medium => ChipKind.Warm, _ => ChipKind.Plain }),
            };
            if (r.State != Risks.Open)
            {
                chips.Add(new Chip(r.State, r.State == Risks.Happened ? ChipKind.Hot : r.State == Risks.Mitigated ? ChipKind.Good : ChipKind.Plain));
            }

            if (r.Owner is not null)
            {
                chips.Add(new Chip("👤 " + r.Owner, ChipKind.Plain));
            }

            if (r.Review is { } review && r.IsOpen)
            {
                chips.Add(r.IsDue(today) ? new Chip($"⏰ da rivedere dal {review.ToString("d MMM", Italian)}", ChipKind.Hot)
                    : new Chip($"⏰ si rivede il {review.ToString("d MMM", Italian)}", ChipKind.Plain));
            }

            if (r.Link is not null)
            {
                chips.Add(new Chip(r.Link, ChipKind.Plain));
            }

            var body = new StringBuilder($"*{Risks.Weight(r)}*");
            if (r.Signal is not null)
            {
                body.Append($"\n\n**Segnale:** {r.Signal}");
            }

            body.Append(r.Mitigation is null ? "\n\n**Mitigazione:** — *(nessuna: cosa si può fare adesso?)*" : $"\n\n**Mitigazione:** {r.Mitigation}");
            var actions = new List<PageCardAction>
            {
                new("✏ Modifica", "Cambia probabilità, impatto, chi lo segue, segnale, mitigazione, stato", "") { Local = RiskEditAction + r.Raw },
            };
            if (r.IsOpen)
            {
                actions.Add(new PageCardAction("✓ Mitigato", "Il rischio è sotto controllo: resta in elenco, non conta più tra gli aperti", "") { Local = RiskStateAction + Risks.Mitigated + "|" + r.Raw });
                if (r.State != Risks.Happened)
                {
                    actions.Add(new PageCardAction("⚠ È successo", "Non è più un rischio ma un problema: va in cima finché non lo chiudi", "") { Local = RiskStateAction + Risks.Happened + "|" + r.Raw });
                }
            }

            actions.Add(new PageCardAction("✕ Chiudi", "Non è più un rischio", "") { Local = RiskStateAction + Risks.Closed + "|" + r.Raw });
            if (r.IsOpen && (r.State == Risks.Happened || r.Level == RiskLevel.High))
            {
                actions.Add(new PageCardAction("📣 Escalation", "Claude scrive la bozza del messaggio per chi può sbloccarlo: impatto, opzioni, cosa serve (non la manda)", "")
                    { Local = ChatCommandAction + $"/escalation {(r.State == Risks.Happened ? "è successo" : "rischio alto")}: {r.Title} ({Risks.Weight(r)})"
                                                + (r.Mitigation is null ? ", nessuna mitigazione" : $", mitigazione: {r.Mitigation}") + (r.Link is null ? "" : $" · {r.Link}") });
            }
            return new PageCard(r.Title, r.Date?.ToString("d MMMM yyyy", Italian), chips, NoteLinks.ToMarkdown(body.ToString()), NoteTitled(Risks.Note)?.RelativePath,
                r.IsOpen ? r.Level switch { RiskLevel.High => "#E8857A", RiskLevel.Medium => "#E0B05C", _ => "#7BC47F" } : "#A0A4B8")
            {
                OpensPanel = true,
                TaskId = r.Link is { } link && System.Text.RegularExpressions.Regex.IsMatch(link, _settings.TaskIdPattern) ? link : null,
                Actions = actions,
            };
        }).ToList();

        var high = open.Count(r => r.Level == RiskLevel.High);
        var happened = open.Count(r => r.State == Risks.Happened);
        var noMitigation = open.Count(r => r.Mitigation is null);
        var subtitle = all.Count == 0
            ? "Cosa potrebbe andare storto nel progetto: probabilità, impatto, chi lo segue, il segnale che arriva e cosa si fa"
            : $"{open.Count} rischi aperti" + (high > 0 ? $" · {high} alti" : "") + (happened > 0 ? $" · {happened} già successi" : "")
              + (noMitigation > 0 ? $" · {noMitigation} senza mitigazione" : "") + (others.Count > 0 ? $" · {others.Count} chiusi o mitigati" : "");
        return new PageContent(subtitle, null, cards,
            [
                new PageButton("＋ Nuovo rischio", "risk:new", "Una riga in Rischi.md: cosa può andare storto, quanto è probabile, quanto farebbe male"),
                new PageButton("🧠 Pre-mortem…", "risk:premortem", "Immagina che sia fallito: Claude trova perché, i segnali e le mitigazioni, e propone i rischi da registrare"),
            ],
            filter.Length > 0 ? "Nessun rischio corrisponde alla ricerca." : "Nessun rischio registrato: un pre-mortem è un buon modo per cominciare.")
        {
            Charts = open.Count == 0 || filter.Length > 0 ? []
                : [ChartPanels.Panel("Matrice dei rischi aperti", $"{high} alti · {noMitigation} senza mitigazione", new RiskMatrixChart { Cells = Risks.Matrix(open) })],
            ChartsFirst = true,
        };
    }

    /// <param name="isNew">The form starts from <paramref name="risk"/> but writes a new line (a draft from a signal).</param>
    private async Task NewRiskAsync(Risk? risk = null, bool isNew = false)
    {
        var values = await Settings.Dialogs.FormAsync(this, risk is null || isNew ? "Nuovo rischio" : "Modifica il rischio",
            new("Cosa può andare storto", risk?.Title ?? "", Required: true, Multiline: true, Height: 70, Hint: "Una frase concreta: «il fornitore non consegna l'API entro gennaio»", Prepare: SuggestLinks),
            new("Probabilità", Risks.Probabilities[(risk?.Probability ?? 2) - 1], Choices: Risks.Probabilities, Required: true),
            new("Impatto", Risks.Impacts[(risk?.Impact ?? 2) - 1], Choices: Risks.Impacts, Required: true),
            new("Chi lo segue", risk?.Owner ?? "", Prepare: SuggestPeople),
            new("Segnale", risk?.Signal ?? "", Hint: "Cosa ti direbbe che sta per succedere"),
            new("Mitigazione", risk?.Mitigation ?? "", Multiline: true, Height: 70, Hint: "Cosa si fa adesso per renderlo meno probabile o meno grave"),
            new("Collegato a", risk?.Link ?? "", Hint: "Facoltativo: un task (T-004), un obiettivo, una decisione"),
            new("Stato", risk?.State ?? Risks.Open, Choices: Risks.States, Required: true),
            new("Da rivedere il", IsoDay(risk?.Review), IsDate: true, Hint: "Facoltativo"));
        if (values is null)
        {
            return;
        }

        var line = Risks.Format(risk?.Date ?? DateOnly.FromDateTime(DateTime.Today), values[0], Risks.Probabilities.ToList().IndexOf(values[1]) + 1,
            Risks.Impacts.ToList().IndexOf(values[2]) + 1, values[3], values[4], values[5], values[7], ParseDay(values[8]), values[6]);
        var path = ProjectNotePath(Risks.Note);
        if (await WriteAsync(() => WriteFlowLine(path, Risks.Template, Risks.Section, isNew ? null : risk?.Raw, line)))
        {
            _vault.Refresh();
            AfterEdit();
        }
    }

    /// <summary>A line of a project note written: in place of <paramref name="old"/>, or first in the section of a note created when missing.</summary>
    private static void WriteFlowLine(string path, string template, string section, string? old, string line)
    {
        if (old is not null)
        {
            VaultWriter.ReplaceBlock(path, old, line);
            return;
        }

        if (!File.Exists(path))
        {
            File.WriteAllText(path, template);
        }

        VaultWriter.InsertItemFirst(path, section, line);
    }

    private async Task SetRiskStateAsync(string state, string raw)
    {
        if (Risks.Parse(raw).FirstOrDefault() is { } risk
            && await WriteAsync(() => VaultWriter.ReplaceBlock(ProjectNotePath(Risks.Note), raw, Risks.Format(risk, state, keepReview: state is Risks.Open or Risks.Happened))))
        {
            _vault.Refresh();
            AfterEdit();
        }
    }

    private async Task PremortemAsync()
    {
        if (await Settings.Dialogs.AskAsync(this, "Pre-mortem",
                "Su cosa? Una decisione, un obiettivo, un rilascio o tutto il progetto (es. «rilascio della nuova sincronizzazione a febbraio»)") is { } subject
            && subject.Trim().Length > 0)
        {
            ChatCommandRequested?.Invoke("/premortem " + subject.Trim());
        }
    }

    private async Task DecideAskAsync(string initial = "")
    {
        if (await Settings.Dialogs.AskAsync(this, "Aiutami a decidere", "Qual è la scelta? (es. «rifacciamo il login o correggiamo quello che c'è?»)", initial) is { } question
            && question.Trim().Length > 0)
        {
            ChatCommandRequested?.Invoke("/decidi " + question.Trim());
        }
    }

    // ---- Da decidere --------------------------------------------------------------------------------------------

    private PageContent PendingPage(string filter)
    {
        var all = LoadPending();
        var today = DateOnly.FromDateTime(DateTime.Today);
        var cards = all.Where(p => filter.Length == 0 || p.Raw.Contains(filter, StringComparison.CurrentCultureIgnoreCase)).Select(p =>
        {
            var chips = new List<Chip>();
            if (p.By is { } by)
            {
                chips.Add(p.IsLate(today) ? new Chip($"⏰ scaduta il {by.ToString("d MMM", Italian)}", ChipKind.Hot)
                    : by == today ? new Chip("⏰ oggi", ChipKind.Hot)
                    : new Chip($"⏰ entro il {by.ToString("d MMM", Italian)}", p.IsDueWithin(today, 3) ? ChipKind.Warm : ChipKind.Plain));
            }

            if (p.Who is not null)
            {
                chips.Add(new Chip("👤 decide " + p.Who, ChipKind.Plain));
            }

            if (p.Link is not null)
            {
                chips.Add(new Chip(p.Link, ChipKind.Plain));
            }

            var body = new StringBuilder();
            if (p.Options is not null)
            {
                body.Append($"**Opzioni:** {p.Options}\n\n");
            }

            body.Append(p.IfNot is null ? "**Se non si decide:** — *(cosa costa aspettare?)*" : $"**Se non si decide:** {p.IfNot}");
            return new PageCard(p.Question, p.Date is { } d ? "aperta il " + d.ToString("d MMMM yyyy", Italian) : null, chips, NoteLinks.ToMarkdown(body.ToString()),
                NoteTitled(PendingDecisions.Note)?.RelativePath, p.IsLate(today) ? "#E8857A" : "#E0B05C")
            {
                OpensPanel = true,
                Actions =
                [
                    new PageCardAction("⚖ Decidi", "È deciso: scrivi la scelta in Decisioni (con cosa ti aspetti) e toglila da qui", "") { Local = PendingDecideAction + p.Raw },
                    new PageCardAction("🧠 Aiutami a decidere", "Claude mette in fila opzioni, criteri, cosa non sappiamo e ti dà una raccomandazione", "")
                        { Local = ChatCommandAction + "/decidi " + p.Question + (p.Options is null ? "" : $" (opzioni: {p.Options})") },
                    new PageCardAction("✏ Modifica", "Cambia la domanda, chi decide, entro quando, cosa costa aspettare", "") { Local = PendingEditAction + p.Raw },
                    .. p.IsLate(today)
                        ? new[]
                        {
                            new PageCardAction("📣 Escalation", "Claude scrive la bozza del messaggio per chi deve decidere: cosa costa aspettare, opzioni, entro quando (non la manda)", "")
                            {
                                Local = ChatCommandAction + $"/escalation decisione scaduta il {p.By!.Value:yyyy-MM-dd}: {p.Question}"
                                        + (p.Who is null ? "" : $" (decide {p.Who})") + (p.IfNot is null ? "" : $"; se non si decide: {p.IfNot}"),
                            },
                        }
                        : [],
                ],
            };
        }).ToList();
        var late = all.Count(p => p.IsLate(today));
        var soon = all.Count(p => !p.IsLate(today) && p.IsDueWithin(today, 7));
        return new PageContent(
            all.Count == 0 ? "Le scelte che aspettano qualcuno: chi deve decidere, entro quando, cosa costa non decidere"
                : $"{all.Count} decisioni in sospeso" + (late > 0 ? $" · {late} scadute" : "") + (soon > 0 ? $" · {soon} entro una settimana" : ""),
            null, cards,
            [
                new PageButton("＋ Da decidere", "pending:new", "Una riga in Da decidere.md: la domanda, chi decide, entro quando"),
                new PageButton("🧠 Aiutami a decidere…", "decide:ask", "Claude ti aiuta a scegliere: opzioni, criteri pesati, costo del rimandare, raccomandazione"),
            ],
            filter.Length > 0 ? "Nessuna decisione in sospeso corrisponde alla ricerca." : "Nessuna decisione in sospeso.");
    }

    private async Task NewPendingAsync(PendingDecision? pending = null)
    {
        var values = await Settings.Dialogs.FormAsync(this, pending is null ? "Da decidere" : "Modifica la decisione in sospeso",
            new("La domanda", pending?.Question ?? "", Required: true, Multiline: true, Height: 70, Hint: "La scelta da fare, in una frase", Prepare: SuggestLinks),
            new("Chi decide", pending?.Who ?? "", Prepare: SuggestPeople),
            new("Entro il", IsoDay(pending?.By), IsDate: true, Hint: "Facoltativo, ma una data aiuta"),
            new("Se non si decide", pending?.IfNot ?? "", Multiline: true, Height: 60, Hint: "Cosa costa aspettare: cosa slitta, chi resta bloccato"),
            new("Opzioni", pending?.Options ?? "", Hint: "Facoltativo: «rifare / correggere / rimandare»"),
            new("Collegata a", pending?.Link ?? "", Hint: "Facoltativo: un task, un obiettivo, un rischio"));
        if (values is null)
        {
            return;
        }

        var line = PendingDecisions.Format(pending?.Date ?? DateOnly.FromDateTime(DateTime.Today), values[0], values[1], ParseDay(values[2]), values[3], values[4], values[5]);
        if (await WriteAsync(() => WriteFlowLine(ProjectNotePath(PendingDecisions.Note), PendingDecisions.Template, PendingDecisions.Section, pending?.Raw, line)))
        {
            _vault.Refresh();
            AfterEdit();
        }
    }

    /// <summary>"⚖ Decidi": the choice written in Decisioni (with what to expect and when to look again), then taken off the list.</summary>
    private async Task DecidePendingAsync(PendingDecision pending)
    {
        var values = await Settings.Dialogs.FormAsync(this, $"Decisione: {PlainTitle(pending.Question, 70)}",
            new("Cosa si è deciso", "", Required: true, Multiline: true, Height: 80, Hint: pending.Options is null ? "La scelta, in una frase" : $"Opzioni: {pending.Options}", Prepare: SuggestLinks),
            new("Perché", "", Multiline: true, Height: 80, Hint: "Il motivo e chi l'ha deciso", Prepare: SuggestLinks),
            new("Cosa ti aspetti", "", Multiline: true, Height: 60, Hint: ExpectedHint),
            new("Da rivedere il", "", IsDate: true, Hint: "Facoltativo: quando guardare se è andata come ti aspetti"));
        if (values is null)
        {
            return;
        }

        var task = pending.Link is { } link && System.Text.RegularExpressions.Regex.IsMatch(link, _settings.TaskIdPattern) ? link : null;
        var decision = Decisions.Format(DateOnly.FromDateTime(DateTime.Today), values[0], values[1], task, ParseDay(values[3]), values[2]);
        if (await WriteAsync(() =>
            {
                WriteFlowLine(ProjectNotePath(Decisions.Note), Decisions.Template, Decisions.Section, null, decision);
                VaultWriter.ReplaceBlock(ProjectNotePath(PendingDecisions.Note), pending.Raw, "");
            }))
        {
            _vault.Refresh();
            AfterEdit();
            ShowToast("⚖ Decisione registrata e tolta da Da decidere");
        }
    }

    /// <summary>The local actions of these two pages; false when <paramref name="local"/> is not one of them.</summary>
    private async Task<bool> RunRiskActionAsync(string local)
    {
        string? Rest(string prefix) => local.StartsWith(prefix, StringComparison.Ordinal) ? local[prefix.Length..] : null;
        if (Rest(RiskEditAction) is { } riskRaw)
        {
            if (Risks.Parse(riskRaw).FirstOrDefault() is { } risk)
            {
                await NewRiskAsync(risk);
            }
        }
        else if (Rest(RiskStateAction) is { } stateAndRaw && stateAndRaw.IndexOf('|') is > 0 and var bar)
        {
            await SetRiskStateAsync(stateAndRaw[..bar], stateAndRaw[(bar + 1)..]);
        }
        else if (Rest(PendingEditAction) is { } editRaw)
        {
            if (PendingDecisions.Parse(editRaw).FirstOrDefault() is { } pending)
            {
                await NewPendingAsync(pending);
            }
        }
        else if (Rest(PendingDecideAction) is { } decideRaw)
        {
            if (PendingDecisions.Parse(decideRaw).FirstOrDefault() is { } pending)
            {
                await DecidePendingAsync(pending);
            }
        }
        else
        {
            return false;
        }

        return true;
    }
}
