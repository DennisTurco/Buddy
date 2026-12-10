using System.Text;
using Buddy.Core.Repo;
using Buddy.Core.Vault;
using Microsoft.Extensions.Options;

namespace Buddy.Core.Chat;

/// <summary>
/// Instant, deterministic answers (no model involved): task status, today's notes, vault search, changed files,
/// and the prompts for the commit/PR drafts that are then sent to Claude.
/// </summary>
public sealed partial class AssistantCommands(VaultIndex vault, GitRepo repo, IOptions<BuddySettings> options)
{
    private const int MaxSearchResults = 20;

    private BuddySettings Settings => options.Value;

    /// <summary>Short description of a task for the tooltip and the bubble: "NUSR-1 · title (Da controllare)".</summary>
    public TaskInfo? DescribeTask(string? id)
    {
        if (id is null)
        {
            return null;
        }

        var block = vault.IsAvailable ? vault.FindBlocks(id).FirstOrDefault(b => b.Text.TrimStart().StartsWith('-') || b.Text.StartsWith('#')) : null;
        if (block is null)
        {
            return new TaskInfo(id, null, null);
        }

        var title = block.Text.Split('\n')[0].TrimStart('-', ' ', '#').Replace("[ ]", "").Replace("[x]", "").Trim();
        var separator = title.IndexOf('·');
        if (separator >= 0)
        {
            title = title[(separator + 1)..].Trim();
        }

        var bracket = title.IndexOf(" [", StringComparison.Ordinal);
        if (bracket > 0)
        {
            title = title[..bracket];
        }

        return new TaskInfo(id, title, Path.GetFileNameWithoutExtension(block.RelativePath));
    }

    public string Status(string id)
    {
        var blocks = vault.FindBlocks(id);
        if (blocks.Count == 0)
        {
            return $"Non trovo **{id}** nelle note del progetto.";
        }

        const int maxBlockChars = 900;
        var sb = new StringBuilder();
        foreach (var block in blocks.Take(3))
        {
            var text = block.Text.Length > maxBlockChars ? block.Text[..maxBlockChars] + " …" : block.Text;
            sb.AppendLine($"**{Path.GetFileNameWithoutExtension(block.RelativePath)}** — [apri]({ObsidianUri(block.RelativePath)})")
                .AppendLine()
                .AppendLine(text)
                .AppendLine();
        }

        if (blocks.Count > 3)
        {
            sb.AppendLine($"…e altre {blocks.Count - 3} citazioni (`/cerca {id}`).");
        }

        return sb.ToString().TrimEnd();
    }

    public string Today()
    {
        var sb = new StringBuilder();
        foreach (var relative in Settings.AlwaysIncludedNotes.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (vault.Find(relative) is { } note)
            {
                sb.AppendLine($"**{note.Title}** — [apri]({ObsidianUri(note.RelativePath)})").AppendLine().AppendLine(note.Content).AppendLine();
            }
        }

        return sb.Length > 0 ? sb.ToString().TrimEnd() : "Nessuna nota configurata in \"Note sempre incluse\".";
    }

    public string Search(string query)
    {
        var words = query.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0)
        {
            return "Scrivi cosa cercare: `/cerca parole`.";
        }

        var hits = new List<(VaultNote Note, string Line)>();
        foreach (var note in vault.Notes)
        {
            foreach (var line in note.Content.Split('\n'))
            {
                if (words.All(w => line.Contains(w, StringComparison.OrdinalIgnoreCase)))
                {
                    hits.Add((note, line.Trim()));
                }
            }
        }

        if (hits.Count == 0)
        {
            return $"Nessun risultato per \"{query}\".";
        }

        var sb = new StringBuilder($"**{hits.Count} risultati** per \"{query}\"\n\n");
        foreach (var (note, line) in hits.Take(MaxSearchResults))
        {
            var text = line.Length > 160 ? line[..160] + "…" : line;
            sb.AppendLine($"- [{note.Title}]({ObsidianUri(note.RelativePath)}): {text.TrimStart('-', ' ')}");
        }

        if (hits.Count > MaxSearchResults)
        {
            sb.AppendLine($"\n…e altri {hits.Count - MaxSearchResults}.");
        }

        return sb.ToString();
    }

    public async Task<string> ChangesAsync()
    {
        if (!repo.IsAvailable)
        {
            return $"Repository non trovato: `{repo.RootPath}`.";
        }

        var changes = await repo.GetChangesAsync();
        return ChangeGroups.ToMarkdown(ChangeGroups.Group(changes, Settings.Repo.Groups), await repo.GetBranchAsync());
    }

    /// <summary>Prompt for Claude with the diff, or null (and a message) when there is nothing to describe.</summary>
    public async Task<(string? Prompt, string? Message)> CommitPromptAsync(string? taskId) =>
        await DraftPromptAsync(Settings.Repo.CommitInstructions, taskId, includeTemplate: false);

    /// <summary>The manual checklist of a task (Test manuali/), how many cases are ticked; null when it has none.</summary>
    public (int Done, int Total, string RelativePath)? ManualTestProgress(string taskId)
    {
        if (!vault.IsAvailable)
        {
            return null;
        }

        var doc = TestNotes.ManualTests(vault, Settings.TaskIdPattern)
            .FirstOrDefault(d => string.Equals(d.TaskId, taskId, StringComparison.OrdinalIgnoreCase));
        return doc is null ? null : (doc.Done, doc.Total, doc.RelativePath);
    }

    /// <summary>What the project remembers from past conversations, for Claude's system prompt; null when nothing.</summary>
    public string? ProjectMemory() => vault.IsAvailable ? Memory.Digest(vault.Notes) : null;

    /// <summary>The open appunti of To-do Appunti (title and nested lines), at most <paramref name="max"/>.</summary>
    public IReadOnlyList<string> OpenAppunti(int max = 20)
    {
        if (!vault.IsAvailable || ProjectBoard.Load(vault, Settings.TaskIdPattern).Columns.FirstOrDefault(c => c.Key == "appunti") is not { } inbox)
        {
            return [];
        }

        return inbox.Items.Where(i => !i.Done && !i.Rejected)
            .Select(i => string.Join(" — ", new[] { i.Title, i.Note }.Concat(i.Details).Where(t => !string.IsNullOrWhiteSpace(t))))
            .Take(max)
            .ToList();
    }

    /// <summary>
    /// "/appunto testo" (also Shift+🎤): a line in To-do Appunti, in the format written by hand ("- 2026-11-06 · testo").
    /// Returns what to show in the chat.
    /// </summary>
    public string AddQuickNote(string text)
    {
        text = string.Join(' ', text.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries));
        if (text.Length == 0)
        {
            return "Scrivi l'appunto dopo il comando: `/appunto chiamare Marco per il rilascio`.";
        }

        if (!vault.IsAvailable || ProjectBoard.Load(vault, Settings.TaskIdPattern).Columns.FirstOrDefault(c => c.Key == "appunti") is not { } inbox)
        {
            return "Nel vault non c'è la nota «To-do Appunti»: creala in Obsidian e riprova.";
        }

        try
        {
            VaultWriter.AppendItem(Path.Combine(Settings.ProjectPath, inbox.NotePath), "Appunti", $"- {DateTime.Today:yyyy-MM-dd} · {text}");
            return $"📝 Aggiunto agli appunti: {text}";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return $"Non riesco a scrivere l'appunto: {ex.Message}";
        }
    }

    /// <summary>
    /// "/sentita Chicca": writes today as the last time you talked to that person (Persone note, "- **Sentita:** …"),
    /// so the mentor stops flagging the cards waiting on them. Without a name: who you have not heard for longest.
    /// </summary>
    public string MarkContacted(string name, DateOnly today)
    {
        var note = vault.Notes.Where(n => n.Title.Equals(People.Note, StringComparison.OrdinalIgnoreCase))
            .OrderBy(n => n.RelativePath.Length).FirstOrDefault();
        if (note is null)
        {
            return "Nel vault non c'è ancora la nota «Persone»: aggiungi le persone dalla pagina 👥 Persone della bacheca.";
        }

        var people = People.Parse(note.Content);
        if (name.Trim().Length == 0)
        {
            var oldest = people.OrderBy(p => p.LastContact ?? DateOnly.MinValue).Take(5)
                .Select(p => $"- **{p.Display}** — {p.LastContactLabel(today)}");
            return "Scrivi chi hai sentito: `/sentita Chicca`. Quelle che non senti da più tempo:\n\n" + string.Join("\n", oldest);
        }

        try
        {
            if (People.MarkContacted(Path.Combine(Settings.ProjectPath, note.RelativePath), name, today) is not { } person)
            {
                return $"Nelle Persone non trovo «{name.Trim()}». Ci sono: {string.Join(", ", people.Select(p => p.Display))}.";
            }

            // What the user wanted to do differently last time with them: did it work this time?
            var lesson = Episodes.LessonsFor(Episodes.Read(Episodes.PathFor(Settings)), person, 1).FirstOrDefault();
            return $"👥 Segnato: hai sentito **{person.Display}** oggi."
                   + (lesson is null ? "" : $"\n\n💡 L'ultima volta ({lesson.Date:dd/MM}, «{lesson.Title}») ti eri ripromesso: _{People.Inline(lesson.Lesson)}_. Com'è andata?");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return $"Non riesco a scrivere nella nota Persone: {ex.Message}";
        }
    }

    /// <summary>
    /// Changed files that are on the "do not commit" list (Impostazioni: local config and the like). A line matches
    /// the whole path or its end ("app.Debug.config" matches "Common/.../Config/app.Debug.config"); "*" is a wildcard.
    /// </summary>
    public async Task<IReadOnlyList<string>> DoNotCommitChangesAsync()
    {
        var rules = Settings.Claude.DoNotCommit.Where(r => !string.IsNullOrWhiteSpace(r)).Select(r => r.Trim().Replace('\\', '/')).ToList();
        return rules.Count == 0 ? [] : await ChangesMatchingAsync(rules);
    }

    /// <summary>
    /// Changed files that are private notes (episodes, profile, people's cards, the registry, calls: see
    /// <see cref="Vault.PrivateNotes.CommitRules"/>): never to commit, whatever the user's list says.
    /// </summary>
    public Task<IReadOnlyList<string>> PrivateNoteChangesAsync() => ChangesMatchingAsync(Vault.PrivateNotes.CommitRules);

    private async Task<IReadOnlyList<string>> ChangesMatchingAsync(IReadOnlyList<string> rules)
    {
        if (!repo.IsAvailable)
        {
            return [];
        }

        var changes = await repo.GetChangesAsync();
        return changes.Select(c => c.Path.Replace('\\', '/'))
            .Where(path => rules.Any(rule => MatchesRule(path, rule)))
            .ToList();
    }

    internal static bool MatchesRule(string path, string rule)
    {
        var pattern = "(^|/)" + System.Text.RegularExpressions.Regex.Escape(rule.TrimStart('/')).Replace(@"\*", "[^/]*") + "$";
        return System.Text.RegularExpressions.Regex.IsMatch(path, pattern, System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    }

    public async Task<(string? Prompt, string? Message)> PullRequestPromptAsync(string? taskId) =>
        await DraftPromptAsync(Settings.Repo.PullRequestInstructions, taskId, includeTemplate: true);

    private async Task<(string? Prompt, string? Message)> DraftPromptAsync(string instructions, string? taskId, bool includeTemplate)
    {
        if (!repo.IsAvailable)
        {
            return (null, $"Repository non trovato: `{repo.RootPath}`.");
        }

        if ((await repo.GetChangesAsync()).Count == 0)
        {
            return (null, "Nessuna modifica rispetto all'ultimo commit.");
        }

        var sb = new StringBuilder();
        sb.AppendLine(instructions.Replace("[ID]", taskId is null ? "[ID]" : $"[{taskId}]"));
        sb.AppendLine("Rispondi solo con il testo pronto da copiare. Non usare strumenti, non eseguire comandi git, non fare commit.");
        if (taskId is not null && DescribeTask(taskId) is { Title: { } title })
        {
            sb.AppendLine($"Task: {taskId} — {title}");
        }

        if (includeTemplate && repo.ReadPullRequestTemplate() is { } template)
        {
            sb.AppendLine().AppendLine("TEMPLATE DELLA PR:").AppendLine(template);
        }

        // Private notes (episodes, people, calls…) are left out of the diff: their text is never sent to a model.
        sb.AppendLine().AppendLine("MODIFICHE:").AppendLine(await repo.GetDiffAsync(maxChars: 40_000, excluded: await PrivateNoteChangesAsync()));
        return (sb.ToString(), null);
    }

    public string ObsidianUri(string relativePath) =>
        "obsidian://open?path=" + Uri.EscapeDataString(Path.Combine(Settings.ProjectPath, relativePath));
}

public sealed record TaskInfo(string Id, string? Title, string? Note)
{
    public override string ToString() =>
        Title is null ? Id : Note is null ? $"{Id} · {Title}" : $"{Id} · {Title} ({Note})";
}
