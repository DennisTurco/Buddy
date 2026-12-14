using System.Text;
using System.Text.RegularExpressions;
using Buddy.Core.Vault;
using Microsoft.Extensions.Options;

namespace Buddy.Core.Context;

/// <summary>
/// Builds the vault excerpt sent to the local model: today's date, the always-included notes and,
/// for every task id found in the question, the blocks that describe it. Deterministic, no embeddings.
/// </summary>
public sealed class ContextBuilder(
    VaultIndex vault,
    IOptions<BuddySettings> options,
    TimeProvider clock,
    KnowledgeIndex? knowledge = null)
{
    private readonly BuddySettings _settings = options.Value;

    /// <param name="question">The user's question; task ids found in it select the vault blocks.</param>
    /// <param name="currentTaskId">Task of the current branch, used when the question names none.</param>
    /// <param name="attachment">Text the user attached (clipboard, dropped file); it comes first in the context.</param>
    /// <param name="related">Pieces of notes found by meaning (<see cref="SemanticIndex"/>), added after the task blocks.</param>
    public BuiltContext Build(string question, string? currentTaskId = null, string? attachment = null,
        IReadOnlyList<SemanticHit>? related = null)
    {
        var built = BuildCore(question, currentTaskId, attachment, related ?? []);
        return built;
    }

    private BuiltContext BuildCore(string question, string? currentTaskId, string? attachment, IReadOnlyList<SemanticHit> related)
    {
        var budget = new Budget(_settings.MaxContextChars);
        var sb = new StringBuilder();
        sb.AppendLine($"Oggi: {clock.GetLocalNow():dddd d MMMM yyyy}");
        var sources = new List<ContextSource>();

        if (!string.IsNullOrWhiteSpace(attachment))
        {
            // At most half of the budget, so the vault still has room.
            var text = attachment.Length > _settings.MaxContextChars / 2 ? attachment[..(_settings.MaxContextChars / 2)] + "\n[…tagliato]" : attachment;
            budget.TryAppend(sb, $"\n## ALLEGATO\n{text}\n");
            sources.Add(new ContextSource("allegato", null));
        }

        if (currentTaskId is not null)
        {
            sb.AppendLine($"Task del ramo git corrente: {currentTaskId}");
        }

        foreach (var section in knowledge?.Search(question) ?? [])
        {
            if (budget.Used < _settings.MaxContextChars * 0.6
                && budget.TryAppend(sb, $"\n## {section.RelativePath} › {section.Heading}\n{section.Text}\n"))
            {
                sources.Add(new ContextSource($"{section.RelativePath} › {section.Heading}",
                    section.FullPath.Length > 0 ? Links.File(section.FullPath) : null));
            }
        }

        if (!vault.IsAvailable)
        {
            sb.AppendLine($"(Cartella del progetto non trovata: {_settings.ProjectPath})");
            return Finish(sb, sources, budget);
        }

        var ids = FindIds(question).ToList();

        // "la 2367" means the branch task NUSR-2367 when the number matches.
        if (currentTaskId is not null && !ids.Contains(currentTaskId)
            && currentTaskId.Split('-').LastOrDefault() is { Length: > 0 } number
            && Regex.IsMatch(question, $@"(?<![\w-]){Regex.Escape(number)}\b"))
        {
            ids.Add(currentTaskId);
        }

        // No task named: the branch task is background, useful to the model but not a source of the answer.
        var background = ids.Count == 0;
        if (background && currentTaskId is not null)
        {
            ids.Add(currentTaskId);
        }

        foreach (var id in ids)
        {
            foreach (var block in vault.FindBlocks(id))
            {
                if (budget.TryAppend(sb, $"\n## {block.RelativePath} ({id})\n{block.Text}\n"))
                {
                    sources.Add(new ContextSource($"{block.RelativePath} ({id})", Links.Obsidian(Path.Combine(_settings.ProjectPath, block.RelativePath)), background,
                        SearchSources.Key(SearchSourceKind.Vault, block.RelativePath)));
                }
            }
        }

        AppendPeople(sb, sources, budget, question);

        foreach (var hit in related)
        {
            // Notes of the vault by their path, as always; the others (shared notes, journal, conversations) by their label.
            var where = hit.Kind == SearchSourceKind.Vault ? hit.RelativePath : hit.Title;
            var label = hit.Heading == hit.Title ? hit.Title : $"{hit.Title} › {hit.Heading}";
            if (budget.Used < _settings.MaxContextChars * 0.8
                && budget.TryAppend(sb, $"\n## {where} › {hit.Heading}\n{hit.Text}\n"))
            {
                sources.Add(new ContextSource(label, hit.Link ?? Links.Obsidian(Path.Combine(_settings.ProjectPath, hit.RelativePath)), Key: hit.Key));
            }
        }

        foreach (var relativePath in _settings.AlwaysIncludedNotes.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var note = vault.Find(relativePath);
            if (note is not null && budget.TryAppend(sb, $"\n## {note.RelativePath}\n{note.Content}\n"))
            {
                sources.Add(new ContextSource(note.RelativePath, Links.Obsidian(Path.Combine(_settings.ProjectPath, note.RelativePath)), Background: true));
            }
        }

        return Finish(sb, sources, budget);
    }

    /// <summary>
    /// The people of the Persone note the question is about (named in it or in its task, or all when it asks who to talk to), so the
    /// buddy can suggest who to contact about what and when, from the role, description and notes written there.
    /// </summary>
    private void AppendPeople(StringBuilder sb, List<ContextSource> sources, Budget budget, string question)
    {
        // The project's people and the shared ones (the company's, common to its projects).
        var book = PeopleBook.Load(vault, _settings);
        if (!book.Exists)
        {
            return;
        }

        // Also the people named in the task blocks already picked ([chi:: Chicca]): "a che punto è la 2700?" can then
        // answer "aspetta Chicca, meglio sentirla la mattina".
        var all = book.All;
        var people = People.RelevantTo(all, question).Union(People.Named(all, sb.ToString())).ToList();
        if (people.Count == 0)
        {
            return;
        }

        // Their last episodes too: "l'ultima volta con Chicca ha funzionato mandarle prima i dati".
        var episodes = Episodes.Read(Episodes.PathFor(_settings));
        string WithEpisodes(Person person) => People.Describe(person) + string.Concat(Episodes.Involving(episodes, person).Take(2).Select(e =>
            $"\n  Episodio {e.Date:yyyy-MM-dd} «{e.Title}»: {Short(People.Inline(e.Facts))}"
            + (e.Outcome.Length > 0 ? $" — com'è finita: {Short(People.Inline(e.Outcome))}" : "")
            + (e.Lesson.Length > 0 ? $" — da ricordare: {Short(People.Inline(e.Lesson))}" : "")));
        static string Short(string text) => text.Length > 220 ? text[..220] + "…" : text;

        var text = "\n## PERSONE (chi sentire, per cosa e quando: consiglia la persona giusta e il momento in base a compito, note ed episodi)\n"
                   + string.Join("\n", people.Select(WithEpisodes)) + "\n";
        if (budget.Used < _settings.MaxContextChars * 0.8 && budget.TryAppend(sb, text))
        {
            if (book.ProjectFile is { } projectFile && people.Any(p => !book.IsShared(p)))
            {
                var relative = Path.GetRelativePath(_settings.ProjectPath, projectFile);
                sources.Add(new ContextSource(relative, Links.Obsidian(projectFile), Key: SearchSources.Key(SearchSourceKind.Vault, relative)));
            }

            if (book.SharedFile is { } sharedFile && people.Any(book.IsShared))
            {
                var relative = Path.GetRelativePath(_settings.SharedNotesPath, sharedFile);
                sources.Add(new ContextSource(SearchSources.Label(SearchSourceKind.Shared, People.Note), Links.Obsidian(sharedFile),
                    Key: SearchSources.Key(SearchSourceKind.Shared, relative)));
            }
        }
    }

    /// <summary>
    /// With nothing from the notes, small models fill the gap with generic encouragement: say plainly that the
    /// context is empty, so the answer is "not in the notes" instead.
    /// </summary>
    private static BuiltContext Finish(StringBuilder sb, List<ContextSource> sources, Budget budget)
    {
        if (sources.Count == 0)
        {
            sb.AppendLine(NoNotes);
        }

        return new BuiltContext(sb.ToString(), sources, budget.Truncated);
    }

    public const string NoNotes =
        "(Nessuna nota del progetto riguarda questa domanda: rispondi che nelle note non trovi niente e suggerisci "
        + "di nominare un task per ID o di chiedere a Claude con /c. Non dare consigli generici.)";

    private IEnumerable<string> FindIds(string question) =>
        Regex.Matches(question, _settings.TaskIdPattern, RegexOptions.IgnoreCase)
            .Select(m => m.Value.ToUpperInvariant())
            .Distinct();

    private sealed class Budget(int maxChars)
    {
        private int _used;

        public bool Truncated { get; private set; }

        public int Used => _used;

        public bool TryAppend(StringBuilder sb, string text)
        {
            var left = maxChars - _used;
            if (left <= 200)
            {
                Truncated = true;
                return false;
            }

            if (text.Length > left)
            {
                text = string.Concat(text.AsSpan(0, left), "\n[…tagliato]\n");
                Truncated = true;
            }

            sb.Append(text);
            _used += text.Length;
            return true;
        }
    }
}

public sealed record BuiltContext(string Text, IReadOnlyList<ContextSource> Sources, bool Truncated)
{
    /// <summary>
    /// A "Fonti:" line with one link per note or guideline section picked for this question (task named in it,
    /// matching guideline sections), or null when there are none. Background context is not listed.
    /// </summary>
    public string? SourcesMarkdown()
    {
        var linked = Sources.Where(s => s.Link is not null && !s.Background).DistinctBy(s => s.Link).ToList();
        return linked.Count == 0 ? null : "Fonti: " + string.Join(" · ", linked.Select(s => $"[{s.Label}]({s.Link})"));
    }

    /// <summary>The key of each source of <see cref="SourcesMarkdown"/>, in its order (null where the search cannot weigh it).</summary>
    public IReadOnlyList<string?> LinkedKeys() =>
        Sources.Where(s => s.Link is not null && !s.Background).DistinctBy(s => s.Link).Select(s => s.Key).ToList();

    /// <summary>The sources listed under the answer that the search can weigh (the 👍 / 👎 apply to them).</summary>
    public IReadOnlyList<string> VotableKeys() =>
        Sources.Where(s => s.Link is not null && !s.Background && s.Key is not null).Select(s => s.Key!).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
}

/// <summary>
/// A piece of the context: the label shown to the user and a link that opens it (Obsidian or file).
/// <paramref name="Background"/>: always added (branch task not named, always-included notes), not shown as a source.
/// <paramref name="Key"/>: the source as the search names it ("vault:Decisioni.md"), for the 👍 / 👎 on the answer.
/// </summary>
public sealed record ContextSource(string Label, string? Link, bool Background = false, string? Key = null);

public static class Links
{
    public static string Obsidian(string fullPath) => "obsidian://open?path=" + Uri.EscapeDataString(fullPath);

    public static string File(string fullPath) => new Uri(fullPath).AbsoluteUri;
}
