using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Buddy.Core.Context;

/// <summary>
/// Search by words over pieces of text (BM25): rare words weigh more than common ones, a word repeated in a short
/// piece more than in a long one, and the heading counts double. Words are compared without accents and case, by a
/// light stem ("migrazione" / "migrazioni", "template" / "templates"); ids and names stay whole ("NUSR-2367",
/// "TaskExecutor") and also count by their parts ("2367", "executor"), so the things embeddings miss are found.
/// </summary>
public static partial class KeywordRanker
{
    private const double K1 = 1.2;
    private const double B = 0.75;

    /// <summary>Share of the question's weight a piece must contain: one generic word never pulls a piece in alone.</summary>
    public const double MinCoverage = 0.5;

    private static readonly HashSet<string> StopWords = new(StringComparer.Ordinal)
    {
        "come", "dove", "cosa", "quale", "quali", "quando", "perché", "perche", "sono", "della", "delle", "dello", "degli",
        "nella", "nelle", "sulla", "sulle", "questo", "questa", "quello", "quella", "anche", "devo", "posso", "fare",
        "faccio", "the", "and", "with", "what", "where", "which", "should", "stai", "bene", "grazie", "ciao", "abbiamo",
        "tutto", "tutti", "ancora", "serve", "servono", "dimmi", "sapere", "fammi", "vorrei", "che", "chi", "per", "con",
        "non", "una", "uno", "gli", "dei", "del", "dal", "dalla", "alla", "allo", "agli", "alle", "sul", "nel", "mi",
        "ti", "ci", "si", "lo", "la", "le", "il", "un", "di", "da", "in", "su", "tra", "fra", "ma", "se", "ho", "hai",
        "ha", "era", "sei", "mio", "mia", "tuo", "tua", "suo", "sua", "più", "piu", "poi", "già", "gia", "qui", "qua",
        "are", "for", "you", "how", "this", "that", "from", "about", "have", "has", "cosi", "ecco", "dopo", "prima",
        "quanto", "quanta", "quanti", "quante", "vuol", "dire", "significa", "cos", "dov", "com", "qual", "sai", "puoi",
        "mai", "sempre", "ogni", "molto", "poco", "essere", "avere", "stato", "stata",
    };

    /// <summary>
    /// The pieces that match <paramref name="query"/>, best first, with their score: those covering at least
    /// <see cref="MinCoverage"/> of the question's weight. <paramref name="pieces"/> are (heading, text).
    /// </summary>
    public static IReadOnlyList<(int Index, double Score)> Rank(IReadOnlyList<(string Heading, string Text)> pieces, string query)
    {
        var terms = Terms(query).Distinct().ToList();
        if (terms.Count == 0 || pieces.Count == 0)
        {
            return [];
        }

        var documents = pieces.Select(p =>
        {
            var counts = new Dictionary<string, int>(StringComparer.Ordinal);
            var heading = Terms(p.Heading).ToList();
            foreach (var term in Terms(p.Text).Concat(heading).Concat(heading)) // the heading counts double
            {
                counts[term] = counts.GetValueOrDefault(term) + 1;
            }

            return (Counts: counts, Length: counts.Values.Sum());
        }).ToList();

        var average = Math.Max(1, documents.Average(d => d.Length));
        var idf = terms.ToDictionary(t => t, t =>
        {
            var df = documents.Count(d => d.Counts.ContainsKey(t));
            return Math.Log(1 + (documents.Count - df + 0.5) / (df + 0.5));
        });
        // Words no piece has (the way the question is put: "teniamo", "lavora") say nothing about which piece answers:
        // they do not count against the coverage. One generic word still needs the question's other known words.
        var total = terms.Where(t => documents.Any(d => d.Counts.ContainsKey(t))).Sum(t => idf[t]);

        var ranked = new List<(int Index, double Score)>();
        for (var i = 0; i < documents.Count; i++)
        {
            var (counts, length) = documents[i];
            double score = 0, covered = 0;
            foreach (var term in terms)
            {
                if (!counts.TryGetValue(term, out var tf))
                {
                    continue;
                }

                covered += idf[term];
                score += idf[term] * tf * (K1 + 1) / (tf + K1 * (1 - B + B * length / average));
            }

            if (score > 0 && covered / total >= MinCoverage)
            {
                ranked.Add((i, score));
            }
        }

        return ranked.OrderByDescending(r => r.Score).ToList();
    }

    /// <summary>The words of a text as compared: no accents, lower case, stemmed; ids and CamelCase names also by their parts.</summary>
    public static IEnumerable<string> Terms(string text)
    {
        foreach (Match match in TokenRegex().Matches(text))
        {
            var token = match.Value;
            var parts = new List<string>();
            if (token.IndexOfAny(['-', '_', '.']) >= 0)
            {
                parts.AddRange(token.Split(['-', '_', '.'], StringSplitOptions.RemoveEmptyEntries));
            }

            // "TaskExecutor" → "task", "executor" (the whole name stays too).
            var camel = CamelRegex().Split(token).Where(p => p.Length > 0).ToList();
            if (camel.Count > 1)
            {
                parts.AddRange(camel.SelectMany(p => p.Split(['-', '_', '.'], StringSplitOptions.RemoveEmptyEntries)));
            }

            foreach (var term in parts.Prepend(token).Select(Normalize).Distinct())
            {
                if (Keep(term))
                {
                    yield return Stem(term);
                }
            }
        }
    }

    private static bool Keep(string term) =>
        !StopWords.Contains(term) && (term.Length >= 3 || (term.Length >= 2 && term.Any(char.IsDigit)));

    private static string Normalize(string token)
    {
        var plain = new StringBuilder(token.Length);
        foreach (var c in token.ToLowerInvariant().Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
            {
                plain.Append(c);
            }
        }

        return plain.ToString();
    }

    /// <summary>Italian verb endings removed from long words, so "conserviamo", "conservano" and "conservati" meet.</summary>
    private static readonly string[] VerbEndings = ["iamo", "ando", "endo", "ano", "ono", "are", "ere", "ire", "ato", "ati", "ata", "ate", "ito", "iti", "uto", "ava", "eva"];

    /// <summary>
    /// A light stem for Italian and English: a common verb ending on long words, a final "s" and up to two final vowels
    /// go ("migrazioni" → "migrazion", "cancelliamo" → "cancell").
    /// </summary>
    internal static string Stem(string term)
    {
        if (term.Length < 6 || !term.All(char.IsLetter))
        {
            return term;
        }

        if (term.Length >= 8 && VerbEndings.FirstOrDefault(e => term.EndsWith(e, StringComparison.Ordinal)) is { } ending)
        {
            term = term[..^ending.Length];
        }

        if (term.EndsWith('s') && !term.EndsWith("ss", StringComparison.Ordinal))
        {
            term = term[..^1];
        }

        for (var i = 0; i < 2 && term.Length > 5 && "aeiou".Contains(term[^1]); i++)
        {
            term = term[..^1];
        }

        return term;
    }

    [GeneratedRegex(@"[\p{L}\p{N}]+(?:[-_.][\p{L}\p{N}]+)*")]
    private static partial Regex TokenRegex();

    [GeneratedRegex(@"(?<=\p{Ll})(?=\p{Lu})")]
    private static partial Regex CamelRegex();
}
