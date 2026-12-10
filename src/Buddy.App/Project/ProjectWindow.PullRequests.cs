namespace Buddy.App.Project;

/// <summary>
/// 🔀 PR: the project's open pull requests, each card opening its PR in the browser.
/// </summary>
public partial class ProjectWindow
{
    private async Task<PageContent> PullRequestsPageAsync(string filter, bool refresh)
    {
        await LoadPullRequestsAsync(refresh);
        if (_prs is null)
        {
            return new PageContent("", null, [], [new PageButton("↻ Riprova", "refresh")], "Non riesco a leggere le PR.");
        }

        var (_, prs, error) = _prs!.Value;
        var columns = (_board?.Columns ?? []).SelectMany(c => c.Items.Where(i => i.Id is not null).Select(i => (Id: i.Id!, c.Title))).ToList();
        var cards = prs
            .Where(p => filter.Length == 0 || p.Title.Contains(filter, StringComparison.CurrentCultureIgnoreCase)
                                           || p.Branch.Contains(filter, StringComparison.CurrentCultureIgnoreCase))
            .Select(p =>
            {
                var chips = new List<Chip>();
                if (p.IsDraft)
                {
                    chips.Add(new Chip("bozza", ChipKind.Plain));
                }

                if (p.ChecksLabel.Length > 0)
                {
                    chips.Add(new Chip(p.ChecksLabel, p.Checks == "failure" ? ChipKind.Hot : p.Checks == "success" ? ChipKind.Good : ChipKind.Warm));
                }

                if (p.ReviewLabel.Length > 0)
                {
                    chips.Add(new Chip(p.ReviewLabel, p.Review == "APPROVED" ? ChipKind.Good : p.Review == "CHANGES_REQUESTED" ? ChipKind.Hot : ChipKind.Plain));
                }

                var task = p.TaskId is { } id && columns.FirstOrDefault(c => c.Id.Equals(id, StringComparison.OrdinalIgnoreCase)) is { Id: not null } where
                    ? $"Task **{id}** in «{where.Title}»"
                    : p.TaskId is { } loose ? $"Task {loose} (non trovato nella bacheca)" : null;
                if (p.TaskId is { } taskId)
                {
                    chips.Add(new Chip(taskId, ChipKind.Plain));
                }

                return new PageCard($"#{p.Number} · {p.Title}",
                    $"{p.Branch}{(p.Updated is { } u ? $" · aggiornata {u.LocalDateTime.ToString("d MMM HH:mm", Italian)}" : "")}",
                    chips, task, p.Url, p.Checks == "failure" ? "#E8857A" : "#6FA8DC");
            }).ToList();
        return new PageContent(
            error is null ? $"Le tue PR aperte su GitHub ({prs.Count}) · click per aprirla nel browser" : "PR aperte su GitHub",
            null, cards, [new PageButton("↻ Aggiorna", "refresh", "Rilegge le PR con gh")],
            error ?? "Nessuna PR aperta a tuo nome. 🎉");
    }
}
