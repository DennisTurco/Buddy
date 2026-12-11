using System.Text.RegularExpressions;

namespace Buddy.Core.Vault;

/// <summary>
/// Someone the notes talk about who has no card in Persone yet: the name, why it looks like a person (the strongest
/// signals first) and the notes it is in.
/// </summary>
public sealed record PersonCandidate(string Name, IReadOnlyList<string> Reasons, IReadOnlyList<string> Notes, int Score);

/// <summary>
/// "Forse manca qualcuno": names written in the notes that look like people and have no card in Persone. A person is
/// never added from here without a click. Strong signals are where the flow writes people: [chi:: Nome] on a card,
/// "Assegnato da:", "Indicazioni da:", "Chi chiedere:", the registry's who, and [[Nome]] links to notes that do not exist;
/// a weak one is a capitalised name after "con", "da", "secondo"…, enough alone only in four notes or more. Plain words, note titles,
/// glossary terms and the user are left out.
/// </summary>
public static partial class PeopleCandidates
{
    private const int Strong = 3;
    private const int Link = 2;
    private const int Weak = 1;

    /// <summary>A candidate needs at least this score: one strong signal, a link and a mention, or a name met in 4+ notes.</summary>
    public const int MinScore = 3;

    /// <summary>Capitalised words that are not people (tools, the flow's own words, days and months).</summary>
    private static readonly HashSet<string> NotNames = new(StringComparer.CurrentCultureIgnoreCase)
    {
        "Claude", "Buddy", "Obsidian", "GitHub", "Git", "Jira", "Azure", "Teams", "Slack", "Google", "Microsoft", "Windows", "Linux",
        "Persona", "Persona A", "Persona B", "Cliente", "Utente", "Team", "Io", "Me", "Noi", "Tutti", "Nessuno",
        "Lunedì", "Martedì", "Mercoledì", "Giovedì", "Venerdì", "Sabato", "Domenica",
        "Gennaio", "Febbraio", "Marzo", "Aprile", "Maggio", "Giugno", "Luglio", "Agosto", "Settembre", "Ottobre", "Novembre", "Dicembre",
        "Prod", "Produzione", "Test", "Staging", "Fatto", "Contesto", "Dove", "Commit", "File",
    };

    public static IReadOnlyList<PersonCandidate> Find(IReadOnlyList<VaultNote> notes, IReadOnlyList<Person> people,
        IReadOnlyList<SaidEntry> said, string userName, IReadOnlySet<string> dismissed, int max = 6)
    {
        var titles = new HashSet<string>(notes.Select(n => n.Title), StringComparer.CurrentCultureIgnoreCase);
        var terms = notes.Where(n => n.Title.Equals(Glossary.Note, StringComparison.OrdinalIgnoreCase))
            .SelectMany(n => Glossary.Parse(n.Content)).Select(t => t.Term).ToHashSet(StringComparer.CurrentCultureIgnoreCase);
        var found = new Dictionary<string, (Dictionary<string, int> Reasons, HashSet<string> Notes)>(StringComparer.CurrentCultureIgnoreCase);

        void Add(string raw, string reason, int score, string? note)
        {
            var name = Clean(raw);
            if (!LooksLikeName(name) || NotNames.Contains(name) || terms.Contains(name) || dismissed.Contains(name)
                || Same(name, userName) || People.Find(people, name) is not null || People.Named(people, name).Count > 0)
            {
                return;
            }

            if (!found.TryGetValue(name, out var entry))
            {
                found[name] = entry = (new Dictionary<string, int>(), new HashSet<string>(StringComparer.CurrentCultureIgnoreCase));
            }

            entry.Reasons[reason] = Math.Max(entry.Reasons.GetValueOrDefault(reason), score);
            if (note is not null)
            {
                entry.Notes.Add(note);
            }
        }

        foreach (var note in notes.Where(n => !n.Title.Equals(People.Note, StringComparison.OrdinalIgnoreCase)))
        {
            var content = Decisions.StripExamples(note.Content);
            foreach (Match match in Who().Matches(content))
            {
                Add(match.Groups["name"].Value, "su una card", Strong, note.Title);
            }

            foreach (Match match in Role().Matches(content))
            {
                var label = match.Groups["label"].Value.ToLowerInvariant();
                foreach (var name in Split(match.Groups["names"].Value))
                {
                    Add(name, label, Strong, note.Title);
                }
            }

            foreach (Match match in WikiLink().Matches(content))
            {
                if (!titles.Contains(Path.GetFileName(match.Groups["target"].Value.Replace('\\', '/'))))
                {
                    Add(match.Groups["target"].Value, "link a una nota che non c'è", Link, note.Title);
                }
            }

            foreach (Match match in Cue().Matches(content))
            {
                if (!titles.Contains(match.Groups["name"].Value))
                {
                    Add(match.Groups["name"].Value, "nominata nelle note", Weak, note.Title);
                }
            }
        }

        foreach (var entry in said.Where(e => !Same(e.Who, "io")))
        {
            Add(entry.Who, "nel Registro", Strong, entry.SourceTitle);
        }

        return found
            .Select(f =>
            {
                // A weak signal counts once per note: a name met in several notes is more likely someone.
                var score = f.Value.Reasons.Where(r => r.Value > Weak).Sum(r => r.Value)
                            + (f.Value.Reasons.ContainsKey("nominata nelle note") ? Math.Min(f.Value.Notes.Count, 4) - 1 : 0);
                return new PersonCandidate(f.Key, f.Value.Reasons.OrderByDescending(r => r.Value).Select(r => r.Key).ToList(),
                    f.Value.Notes.OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase).ToList(), score);
            })
            .Where(c => c.Score >= MinScore)
            .OrderByDescending(c => c.Score).ThenByDescending(c => c.Notes.Count).ThenBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase)
            .Take(max)
            .ToList();
    }

    /// <summary>"Mario Rossi", "Alì", "D'Angelo": one or two capitalised words with a lowercase letter, no digits.</summary>
    public static bool LooksLikeName(string name) =>
        name.Length is >= 3 and <= 40 && NameShape().IsMatch(name) && name.Any(char.IsLower);

    private static IEnumerable<string> Split(string names) =>
        AndSplit().Split(names).Select(n => n.Trim()).Where(n => n.Length > 0);

    private static string Clean(string raw) =>
        raw.Replace("*", "").Replace("[[", "").Replace("]]", "").Split('|')[0].Split('(')[0].Trim().TrimEnd('.', ',', ';', ':').Trim();

    private static bool Same(string a, string b) =>
        b.Trim().Length > 0 && string.Equals(a.Trim(), b.Trim(), StringComparison.CurrentCultureIgnoreCase);

    [GeneratedRegex(@"\[chi::\s*(?<name>[^\]]+)\]", RegexOptions.IgnoreCase)]
    private static partial Regex Who();

    [GeneratedRegex(@"(?<label>Assegnato da|Indicazioni da|Chi chiedere)\s*:?\**\s*:?\s*(?<names>[^\n·\[]+)", RegexOptions.IgnoreCase)]
    private static partial Regex Role();

    [GeneratedRegex(@"(?<!!)\[\[(?<target>[^\]|#\n]+)(?:[#|][^\]\n]*)?\]\]")]
    private static partial Regex WikiLink();

    [GeneratedRegex(@"\b(?:con|da|secondo|chiedere a|sentire|parlato con|detto)\s+(?<name>\p{Lu}[\p{Ll}'’]+(?:\s\p{Lu}[\p{Ll}'’]+)?)(?!\w)")]
    private static partial Regex Cue();

    [GeneratedRegex(@"^\p{Lu}[\p{L}'’]+(?:[ \-]\p{Lu}[\p{L}'’]+)?$")]
    private static partial Regex NameShape();

    [GeneratedRegex(@"\s*(?:,|;|/|\be\b)\s*")]
    private static partial Regex AndSplit();
}
