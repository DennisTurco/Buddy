using Buddy.Core.Vault;

namespace Buddy.App.Project;

/// <summary>
/// 🧹 Da riordinare: the vault's files no one changed for three months (your notes, what Claude wrote), one card each
/// asking whether to delete it. «Elimina» moves it to the vault's .trash (recoverable); «Tienila» asks again in three
/// months. Transcripts, the flow's notes and what the buddy keeps are never offered (see <see cref="StaleNotes"/>).
/// </summary>
public partial class ProjectWindow
{
    private const string CleanupDeleteAction = "cleanup:delete:";
    private const string CleanupKeepAction = "cleanup:keep:";
    private const string CleanupOpenAction = "cleanup:open:";

    /// <summary>The stale files, read at most once a minute (it walks the whole vault).</summary>
    private (DateTime At, IReadOnlyList<StaleFile> List)? _stale;

    private IReadOnlyList<StaleFile> StaleFiles(bool refresh = false)
    {
        if (refresh || _stale is not { } cached || DateTime.Now - cached.At > TimeSpan.FromMinutes(1))
        {
            IReadOnlyList<StaleFile> list;
            try
            {
                list = _vault.IsAvailable ? StaleNotes.Find(_settings.ProjectPath, _vault.Notes, DateOnly.FromDateTime(DateTime.Today)) : [];
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                list = [];
            }

            _stale = (DateTime.Now, list);
        }

        return _stale!.Value.List;
    }

    private static string SizeLabel(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => $"{bytes / 1024.0:0} KB",
        _ => $"{bytes / (1024.0 * 1024):0.#} MB",
    };

    private PageContent CleanupPage(string filter)
    {
        var all = StaleFiles();
        var shown = all.Where(f => filter.Length == 0 || f.RelativePath.Contains(filter, StringComparison.CurrentCultureIgnoreCase)).ToList();
        var cards = shown.Select(f =>
        {
            var isNote = f.RelativePath.EndsWith(".md", StringComparison.OrdinalIgnoreCase);
            var months = Math.Max(3, (int)((DateTime.Now - f.Modified).TotalDays / 30));
            var chips = new List<Chip>
            {
                new($"⏳ ferma da {months} mesi", months >= 12 ? ChipKind.Warm : ChipKind.Plain),
                new(isNote ? "nota" : Path.GetExtension(f.Name).TrimStart('.').ToUpperInvariant() is { Length: > 0 } ext ? ext : "file", ChipKind.Plain),
                new(SizeLabel(f.Size), ChipKind.Plain),
            };
            string? preview = null;
            if (isNote && _vault.Find(f.RelativePath) is { } note)
            {
                var text = NoteView.StripFrontMatter(note.Content).Trim();
                preview = text.Length == 0 ? "*(nota vuota)*" : text.Length > 280 ? text[..280].TrimEnd() + "…" : text;
            }

            var key = f.RelativePath;
            return new PageCard(isNote ? Path.GetFileNameWithoutExtension(f.Name) : f.Name,
                (f.Folder.Length > 0 ? f.Folder.Replace('\\', '/') + " · " : "") + "ultima modifica il " + f.Modified.ToString("d MMMM yyyy", Italian),
                chips, preview is null ? null : NoteLinks.ToMarkdown(preview), null, "#A0A4B8")
            {
                Actions =
                [
                    new PageCardAction("🗑 Elimina", "Nel cestino del vault (.trash): si può ancora recuperare", "") { Local = CleanupDeleteAction + key },
                    new PageCardAction("✓ Tienila", $"Serve ancora: te lo richiedo tra {StaleNotes.Days / 30} mesi", "") { Local = CleanupKeepAction + key },
                    new PageCardAction(isNote ? "📖 Leggi" : "↗ Apri", isNote ? "Aprila nelle Note" : "Aprilo con il suo programma", "") { Local = CleanupOpenAction + key },
                ],
            };
        }).ToList();
        var total = all.Sum(f => f.Size);
        return new PageContent(
            all.Count == 0 ? $"Nessun file fermo da più di {StaleNotes.Days / 30} mesi: il vault è in ordine"
                : $"{all.Count} file non modificati da più di {StaleNotes.Days / 30} mesi ({SizeLabel(total)}) · le tue note e quelle create dall'AI; trascrizioni e note del flusso restano sempre",
            null, cards,
            all.Count == 0 ? [] : [new PageButton("🗑 Elimina tutti…", "cleanup:all", "Sposta nel cestino del vault tutti i file elencati (si possono recuperare da .trash)")],
            filter.Length > 0 ? "Nessun file corrisponde alla ricerca." : "Niente da riordinare: torna tra qualche settimana.");
    }

    private async Task<bool> RunCleanupActionAsync(string local)
    {
        string? Rest(string prefix) => local.StartsWith(prefix, StringComparison.Ordinal) ? local[prefix.Length..] : null;
        if (Rest(CleanupDeleteAction) is { } delete)
        {
            if (await WriteAsync(() => VaultTrash.Move(_settings.ProjectPath, FullPath(delete))))
            {
                ShowToast($"🗑 {Path.GetFileName(delete)} nel cestino del vault");
                AfterCleanup();
            }
        }
        else if (Rest(CleanupKeepAction) is { } keep)
        {
            StaleNotes.Keep(_settings.ProjectPath, keep, DateOnly.FromDateTime(DateTime.Today));
            ShowToast($"✓ Tenuta: te lo richiedo tra {StaleNotes.Days / 30} mesi");
            AfterCleanup();
        }
        else if (Rest(CleanupOpenAction) is { } open)
        {
            if (!open.EndsWith(".md", StringComparison.OrdinalIgnoreCase) || !OpenInNotesView(open))
            {
                Shell.Open(FullPath(open));
            }
        }
        else
        {
            return false;
        }

        return true;
    }

    private async Task DeleteAllStaleAsync()
    {
        var all = StaleFiles(refresh: true);
        if (all.Count == 0 || !await Settings.Dialogs.ConfirmAsync(this,
                $"Spostare nel cestino del vault (.trash) tutti i {all.Count} file fermi da più di {StaleNotes.Days / 30} mesi? Si possono ancora recuperare da lì.", "Elimina tutti"))
        {
            return;
        }

        if (await WriteAsync(() =>
            {
                foreach (var file in all)
                {
                    if (File.Exists(FullPath(file.RelativePath)))
                    {
                        VaultTrash.Move(_settings.ProjectPath, FullPath(file.RelativePath));
                    }
                }
            }))
        {
            ShowToast($"🗑 {all.Count} file nel cestino del vault");
            AfterCleanup();
        }
    }

    private void AfterCleanup()
    {
        _stale = null;
        _vault.Refresh();
        AfterEdit();
    }

}
