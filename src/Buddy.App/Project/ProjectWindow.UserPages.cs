using System.Globalization;
using System.Text.RegularExpressions;
using Buddy.Core.Vault;

namespace Buddy.App.Project;

/// <summary>
/// Your own pages: the sub-folders of Pagine/ in the vault, created, renamed and deleted from the side bar, with
/// their notes as cards.
/// </summary>
public partial class ProjectWindow
{
    /// <summary>The side bar's extra entries (the group «Le tue pagine»): your pages, then "＋ Nuova pagina…".</summary>
    private IEnumerable<NavItem> CustomPageNav() =>
        CustomPages.List(_settings.ProjectPath)
            .Select(p => new NavItem(PagePrefix + p, $"📁  {p}", CustomPages.Notes(_vault, p).Count is var n and > 0 ? n.ToString(CultureInfo.InvariantCulture) : ""))
            .Append(new NavItem(NewPageKey, "＋  Nuova pagina…", ""));

    private async Task CreatePageAsync()
    {
        var name = await Settings.Dialogs.AskAsync(this, "Nuova pagina",
            "Nome della pagina (diventa la cartella Pagine/<nome> nel vault; dentro ci metti le tue note):");
        if (name is null)
        {
            ShowView(_lastRealView);
            return;
        }

        try
        {
            var page = CustomPages.CreatePage(_settings.ProjectPath, name);
            Reload();
            ShowView(PagePrefix + page);
        }
        catch (IOException ex)
        {
            await Settings.Dialogs.ShowMessageAsync(this, ex.Message);
            ShowView(_lastRealView);
        }
    }

    private string _lastRealView = "overview";

    internal async Task RenamePageAsync(string page)
    {
        if (await Settings.Dialogs.AskAsync(this, "Rinomina pagina", "Nuovo nome della pagina:", page) is not { } name)
        {
            return;
        }

        string renamed = page;
        if (await WriteAsync(() => renamed = CustomPages.RenamePage(_settings.ProjectPath, page, name)))
        {
            _vault.Refresh();
            Reload();
            ShowView(PagePrefix + renamed);
        }
    }

    internal async Task DeletePageAsync(string page)
    {
        var count = CustomPages.Notes(_vault, page).Count;
        var what = count == 0 ? "La pagina è vuota." : $"Contiene {count} not{(count == 1 ? "a" : "e")}.";
        if (!await Settings.Dialogs.ConfirmAsync(this,
                $"Eliminare la pagina «{page}»? {what} Finisce nel cestino del vault (.trash), da cui si può recuperare.", "Elimina"))
        {
            return;
        }

        if (await WriteAsync(() => CustomPages.DeletePage(_settings.ProjectPath, page)))
        {
            _vault.Refresh();
            Reload();
            ShowView("overview");
        }
    }

    // ---- Your pages -------------------------------------------------------------------------------------------

    private PageContent CustomPage(string page, string filter)
    {
        var notes = CustomPages.Notes(_vault, page)
            .Where(n => filter.Length == 0 || n.Title.Contains(filter, StringComparison.CurrentCultureIgnoreCase)
                                           || n.Content.Contains(filter, StringComparison.CurrentCultureIgnoreCase))
            .ToList();
        var cards = notes.Select(n =>
        {
            var body = CustomPages.Body(n);
            var created = CustomPages.Created(n);
            var task = Regex.Match(n.Content, @"^task:\s*(\S+)", RegexOptions.Multiline) is { Success: true } t ? t.Groups[1].Value : null;
            var chips = new List<Chip>();
            if (task is not null)
            {
                chips.Add(new Chip(task, ChipKind.Plain));
            }

            return new PageCard(n.Title, created?.ToString("d MMMM yyyy", Italian), chips,
                NoteLinks.ToMarkdown(body.Length > 600 ? body[..600] + " …" : body), n.RelativePath, "#B99BF5");
        }).ToList();
        return new PageContent(
            $"{notes.Count} not{(notes.Count == 1 ? "a" : "e")} in {CustomPages.Folder}/{page} · click su una nota per leggerla o modificarla",
            null, cards,
            [
                new PageButton("＋ Nuova nota", "note:new", "Scrivi una nota in questa pagina (titolo e testo, in markdown)"),
                new PageButton("📂 Apri la cartella", "page:folder"),
                new PageButton("✏ Rinomina", "page:rename", "Cambia il nome della pagina (e della sua cartella)"),
                new PageButton("🗑 Elimina", "page:delete", "Sposta la pagina e le sue note nel cestino del vault (.trash)"),
            ],
            filter.Length > 0 ? "Nessuna nota corrisponde alla ricerca." : "Ancora nessuna nota: aggiungine una con «＋ Nuova nota».");
    }

    private async Task NewPageNoteAsync(string page)
    {
        var values = await Settings.Dialogs.FormAsync(this, $"Nuova nota in «{page}»",
            new Settings.Dialogs.Field("Titolo", Required: true),
            new Settings.Dialogs.Field("Testo (markdown; Ctrl+Invio per salvare)", Multiline: true));
        if (values is null)
        {
            return;
        }

        if (await WriteAsync(() => CustomPages.CreateNote(_settings.ProjectPath, page, values[0], values[1])))
        {
            AfterEdit();
        }
    }

    /// <summary>A card title from markdown: no bold or code marks, cut at a word near <paramref name="max"/> characters.</summary>
    private static string PlainTitle(string markdown, int max)
    {
        var text = Regex.Replace(markdown, @"\*\*|__|`|\[\[|\]\]", "").Trim();
        if (text.Length <= max)
        {
            return text;
        }

        var cut = text.LastIndexOf(' ', max);
        return text[..(cut > max / 2 ? cut : max)].TrimEnd(',', ';', ':', ' ') + "…";
    }
}
