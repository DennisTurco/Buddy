using System.Text;
using Buddy.Core.Vault;

namespace Buddy.App.Project;

/// <summary>
/// "🤖 Modifiche dell'AI": what the AI and the mentor wrote in the notes by themselves (cards after a call, people
/// added, episodes analysed, things remembered), newest first, each with the lines it changed, ↶ Annulla and the note.
/// </summary>
public partial class ProjectWindow
{
    private const string AiChangeUndoAction = "aichange:undo:";
    private const string AiChangeOpenAction = "aichange:open:";

    /// <summary>Lines of the diff shown on a card, per side.</summary>
    private const int AiDiffLines = 6;

    private PageContent AiChangesPage(string filter)
    {
        var changes = AiChanges.List()
            .Where(c => filter.Length == 0 || $"{c.Source} {c.Summary} {c.File}".Contains(filter, StringComparison.CurrentCultureIgnoreCase))
            .ToList();
        var cards = changes.Select(c =>
        {
            var (removed, added) = c.Diff;
            var body = new StringBuilder();
            if (removed.Count + added.Count > 0)
            {
                body.AppendLine("```diff");
                foreach (var line in removed.Take(AiDiffLines))
                {
                    body.AppendLine("- " + line);
                }

                if (removed.Count > AiDiffLines)
                {
                    body.AppendLine($"- … altre {removed.Count - AiDiffLines} righe");
                }

                foreach (var line in added.Take(AiDiffLines))
                {
                    body.AppendLine("+ " + line);
                }

                if (added.Count > AiDiffLines)
                {
                    body.AppendLine($"+ … altre {added.Count - AiDiffLines} righe");
                }

                body.AppendLine("```");
            }

            var chips = new List<Chip>
            {
                new("📄 " + Path.GetFileNameWithoutExtension(c.File), ChipKind.Plain),
                new("🕘 " + c.When, ChipKind.Plain),
            };
            if (c.Undone is { } undone)
            {
                chips.Add(new Chip($"↶ annullata il {undone.ToLocalTime():d MMM HH:mm}", ChipKind.Warm));
            }

            var actions = new List<PageCardAction>();
            if (c.Undone is null)
            {
                actions.Add(new PageCardAction("↶ Annulla", "Rimette la nota com'era prima di questa modifica (solo le righe che ha scritto, se la nota è cambiata dopo)", "")
                    { Local = AiChangeUndoAction + c.Id });
            }

            actions.Add(new PageCardAction("📄 Apri la nota", c.File, "") { Local = AiChangeOpenAction + c.Id });
            return new PageCard(c.Summary.Length > 0 ? c.Summary : Path.GetFileNameWithoutExtension(c.File), c.Source, chips, body.ToString().TrimEnd(),
                null, c.Undone is null ? "#8FB8E8" : "#9A9A9A") { Actions = actions };
        }).ToList();

        return new PageContent(
            AiChanges.Folder is null ? "Il registro delle modifiche non è attivo."
                : $"{changes.Count} modifich{(changes.Count == 1 ? "a" : "e")} scritt{(changes.Count == 1 ? "a" : "e")} dall'AI senza che tu le battessi · le più recenti in alto · ogni modifica si può annullare",
            null, cards,
            [new PageButton("↻ Aggiorna", "refresh", "Rilegge il registro")],
            filter.Length > 0 ? "Nessuna modifica corrisponde alla ricerca."
                : "L'AI non ha ancora scritto niente da sola: qui compariranno le schede aggiornate dopo una call o un episodio, le persone aggiunte e quanto salvi con /ricorda.");
    }

    private async Task UndoAiChangeAsync(string id)
    {
        var result = AiChanges.Undo(id);
        if (!result.Ok)
        {
            await Settings.Dialogs.ShowMessageAsync(this, result.Message);
            return;
        }

        ShowToast(result.Message);
        _vault.Refresh();
        Reload();
        if (_view == "aichanges")
        {
            await RenderPageAsync("aichanges");
        }
    }

    private void OpenAiChangeFile(string id)
    {
        if (AiChanges.Find(id) is not { } change || !File.Exists(change.File))
        {
            return;
        }

        var project = Path.GetFullPath(_settings.ProjectPath).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (change.File.StartsWith(project, StringComparison.OrdinalIgnoreCase))
        {
            OpenInNotesView(Path.GetRelativePath(_settings.ProjectPath, change.File).Replace('\\', '/'));
        }
        else
        {
            Shell.Open(change.File); // a note outside the vault (Episodi.md in the journal)
        }
    }
}
