using Buddy.Core.Vault;

namespace Buddy.App.Project;

/// <summary>
/// 🚫 Non facciamo: the list of things decided not to do, with why and who said no. Claude reads it (session memory,
/// /decidi, /premortem) and does not propose them again; a line with a day to look at it again comes first when due.
/// «↩ Riconsidera» takes it off the list.
/// </summary>
public partial class ProjectWindow
{
    private const string NotDoingEditAction = "notdoing:edit:";
    private const string NotDoingDropAction = "notdoing:drop:";

    private IReadOnlyList<NotDoingItem> LoadNotDoing() => NoteTitled(NotDoing.Note) is { } note ? NotDoing.Parse(note.Content) : [];

    private PageContent NotDoingPage(string filter)
    {
        var today = DateOnly.FromDateTime(DateTime.Today);
        var all = LoadNotDoing();
        var cards = all.Where(i => filter.Length == 0 || i.Raw.Contains(filter, StringComparison.CurrentCultureIgnoreCase)).Select(i =>
        {
            var chips = new List<Chip>();
            if (i.Who is not null)
            {
                chips.Add(new Chip("👤 " + i.Who, ChipKind.Plain));
            }

            if (i.Reconsider is { } day)
            {
                chips.Add(i.IsDue(today) ? new Chip($"⏰ da riconsiderare dal {day.ToString("d MMM", Italian)}", ChipKind.Warm)
                    : new Chip($"⏰ si riguarda il {day.ToString("d MMM yyyy", Italian)}", ChipKind.Plain));
            }

            return new PageCard(i.What, i.Date is { } d ? "deciso il " + d.ToString("d MMMM yyyy", Italian) : null, chips,
                NoteLinks.ToMarkdown(i.Why is null ? "**Perché:** — *(scrivilo: è quello che evita di ridiscuterla)*" : $"**Perché:** {i.Why}"),
                NoteTitled(NotDoing.Note)?.RelativePath, i.IsDue(today) ? "#E0B05C" : "#A0A4B8")
            {
                OpensPanel = true,
                Actions =
                [
                    new PageCardAction("✏ Modifica", "Cambia cosa, perché, chi l'ha deciso, quando riguardarla", "") { Local = NotDoingEditAction + i.Raw },
                    new PageCardAction("↩ Riconsidera", "Toglila dalla lista: si potrà di nuovo proporre", "") { Local = NotDoingDropAction + i.Raw },
                ],
            };
        }).ToList();
        var due = all.Count(i => i.IsDue(today));
        return new PageContent(
            all.Count == 0 ? "Le cose che avete deciso di non fare, e perché: Claude le legge e non le ripropone"
                : $"{all.Count} cose che non facciamo" + (due > 0 ? $" · {due} da riconsiderare" : "") + " · Claude le legge e non le ripropone",
            null, cards,
            [new PageButton("＋ Non lo facciamo", "notdoing:new", "Una riga in Non facciamo.md: cosa, perché, chi l'ha deciso")],
            filter.Length > 0 ? "Niente corrisponde alla ricerca." : "La lista è vuota: dire di no a qualcosa è una decisione anche quella.");
    }

    private async Task NewNotDoingAsync(NotDoingItem? item = null)
    {
        var values = await Settings.Dialogs.FormAsync(this, item is null ? "Non lo facciamo" : "Modifica",
            new("Cosa non facciamo", item?.What ?? "", Required: true, Multiline: true, Height: 60, Hint: "«App mobile nativa», «Supporto a Internet Explorer»", Prepare: SuggestLinks),
            new("Perché", item?.Why ?? "", Multiline: true, Height: 70, Hint: "Il motivo: è quello che evita di ridiscuterla ogni mese"),
            new("Chi l'ha deciso", item?.Who ?? "", Prepare: SuggestPeople),
            new("Da riconsiderare il", IsoDay(item?.Reconsider), IsDate: true, Hint: "Facoltativo: se le cose potrebbero cambiare"));
        if (values is null)
        {
            return;
        }

        var line = NotDoing.Format(item?.Date ?? DateOnly.FromDateTime(DateTime.Today), values[0], values[1], values[2], ParseDay(values[3]));
        if (await WriteAsync(() => WriteFlowLine(ProjectNotePath(NotDoing.Note), NotDoing.Template, NotDoing.Section, item?.Raw, line)))
        {
            _vault.Refresh();
            AfterEdit();
        }
    }

    private async Task<bool> RunNotDoingActionAsync(string local)
    {
        if (local.StartsWith(NotDoingEditAction, StringComparison.Ordinal))
        {
            if (NotDoing.Parse(local[NotDoingEditAction.Length..]).FirstOrDefault() is { } item)
            {
                await NewNotDoingAsync(item);
            }
        }
        else if (local.StartsWith(NotDoingDropAction, StringComparison.Ordinal))
        {
            var raw = local[NotDoingDropAction.Length..];
            if (await Settings.Dialogs.ConfirmAsync(this, "Toglierla dalla lista dei no? Claude potrà di nuovo proporla (si può annullare).", "Togli")
                && await WriteAsync(() => VaultWriter.ReplaceBlock(ProjectNotePath(NotDoing.Note), raw, "")))
            {
                _vault.Refresh();
                AfterEdit();
            }
        }
        else
        {
            return false;
        }

        return true;
    }
}
