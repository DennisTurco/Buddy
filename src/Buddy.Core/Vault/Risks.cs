using System.Globalization;
using System.Text.RegularExpressions;

namespace Buddy.Core.Vault;

/// <summary>
/// One line of the Rischi note: "- 2026-12-15 · Il fornitore non consegna l'API in tempo [probabilita:: alta]
/// [impatto:: alto] [chi:: Mario] [segnale:: …] [mitigazione:: …] [stato:: aperto] [rivedere:: 2027-01-10] [collega:: T-004]".
/// What could go wrong, how likely and how bad, who watches it, what would tell it is coming and what is done about it.
/// </summary>
public sealed record Risk(DateOnly? Date, string Title, int Probability, int Impact, string? Owner, string? Signal, string? Mitigation,
    string State, DateOnly? Review, string? Link, string Raw)
{
    /// <summary>Probability × impact, 1 to 9.</summary>
    public int Score => Probability * Impact;

    /// <summary>Still to handle: open, or it happened and is now a problem.</summary>
    public bool IsOpen => State is Risks.Open or Risks.Happened;

    /// <summary>High (score 6-9), medium (3-4) or low (1-2).</summary>
    public RiskLevel Level => Score >= 6 ? RiskLevel.High : Score >= 3 ? RiskLevel.Medium : RiskLevel.Low;

    /// <summary>Its review date has come and it is still open.</summary>
    public bool IsDue(DateOnly today) => IsOpen && Review is { } review && review <= today;
}

public enum RiskLevel
{
    Low,
    Medium,
    High,
}

public static partial class Risks
{
    public const string Note = "Rischi";
    public const string Section = "Voci";

    public const string Open = "aperto";
    public const string Mitigated = "mitigato";
    public const string Happened = "accaduto";
    public const string Closed = "chiuso";

    /// <summary>The states of a risk, in the order they are offered.</summary>
    public static readonly IReadOnlyList<string> States = [Open, Mitigated, Happened, Closed];

    /// <summary>The words of a probability, 1 to 3.</summary>
    public static readonly IReadOnlyList<string> Probabilities = ["bassa", "media", "alta"];

    /// <summary>The words of an impact, 1 to 3.</summary>
    public static readonly IReadOnlyList<string> Impacts = ["basso", "medio", "alto"];

    /// <summary>The text of a new Rischi note, with its empty list.</summary>
    public const string Template = "# Rischi\n\nCosa potrebbe andare storto, quanto è probabile, quanto farebbe male e cosa si fa.\n\n## " + Section + "\n\n";

    public static IReadOnlyList<Risk> Parse(string content)
    {
        var risks = new List<Risk>();
        foreach (Match match in Line().Matches(Decisions.StripExamples(content)))
        {
            var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var text = Field().Replace(match.Groups["text"].Value, m =>
            {
                fields[m.Groups["key"].Value] = m.Groups["value"].Value.Trim();
                return "";
            }).Trim();
            string? Get(string key) => fields.TryGetValue(key, out var value) && value.Length > 0 ? value : null;
            DateOnly? Day(string? value) => DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;
            var state = Get("stato")?.ToLowerInvariant() is { } s && States.Contains(s) ? s : Open;
            risks.Add(new Risk(Day(match.Groups["date"].Value), text, LevelOf(Get("probabilita") ?? Get("probabilità"), Probabilities),
                LevelOf(Get("impatto"), Impacts), Get("chi"), Get("segnale"), Get("mitigazione"), state, Day(Get("rivedere")), Get("collega"),
                match.Value.Trim()));
        }

        return risks;
    }

    /// <summary>1 to 3 from the word (or the number) written; 2 when missing or unknown.</summary>
    private static int LevelOf(string? word, IReadOnlyList<string> words)
    {
        if (word is null)
        {
            return 2;
        }

        var index = words.ToList().FindIndex(w => w.Equals(word.Trim(), StringComparison.OrdinalIgnoreCase));
        return index >= 0 ? index + 1 : int.TryParse(word, out var n) && n is >= 1 and <= 3 ? n : 2;
    }

    /// <summary>The line of a risk, in the note's format.</summary>
    public static string Format(DateOnly date, string title, int probability, int impact, string? owner, string? signal, string? mitigation,
        string state = Open, DateOnly? review = null, string? link = null)
    {
        static string Clean(string text) => text.ReplaceLineEndings(" ").Replace('[', '(').Replace(']', ')').Trim();
        string Optional(string key, string? value) => string.IsNullOrWhiteSpace(value) ? "" : $" [{key}:: {Clean(value)}]";
        return $"- {date:yyyy-MM-dd} · {Clean(title)} [probabilita:: {Probabilities[Math.Clamp(probability, 1, 3) - 1]}] [impatto:: {Impacts[Math.Clamp(impact, 1, 3) - 1]}]"
               + Optional("chi", owner) + Optional("segnale", signal) + Optional("mitigazione", mitigation) + $" [stato:: {state}]"
               + (review is { } day ? $" [rivedere:: {day:yyyy-MM-dd}]" : "") + Optional("collega", link);
    }

    /// <summary>The same risk written again with its fields changed (its date kept).</summary>
    public static string Format(Risk risk, string? state = null, DateOnly? review = null, bool keepReview = true) =>
        Format(risk.Date ?? DateOnly.FromDateTime(DateTime.Today), risk.Title, risk.Probability, risk.Impact, risk.Owner, risk.Signal, risk.Mitigation,
            state ?? risk.State, review ?? (keepReview ? risk.Review : null), risk.Link);

    /// <summary>"alta × alto": how the risk is weighed, in words.</summary>
    public static string Weight(Risk risk) => $"probabilità {Probabilities[risk.Probability - 1]} · impatto {Impacts[risk.Impact - 1]}";

    /// <summary>How many open risks fall in each cell of the 3×3 matrix: [probability - 1, impact - 1].</summary>
    public static int[,] Matrix(IEnumerable<Risk> risks)
    {
        var cells = new int[3, 3];
        foreach (var risk in risks.Where(r => r.IsOpen))
        {
            cells[risk.Probability - 1, risk.Impact - 1]++;
        }

        return cells;
    }

    /// <summary>The open risks, the worst first (score, then the oldest).</summary>
    public static IReadOnlyList<Risk> Ranked(IEnumerable<Risk> risks) =>
        risks.Where(r => r.IsOpen).OrderByDescending(r => r.State == Happened).ThenByDescending(r => r.Score).ThenBy(r => r.Date ?? DateOnly.MaxValue).ToList();

    [GeneratedRegex(@"^- (?<date>\d{4}-\d{2}-\d{2})\s*·\s*(?<text>[^\n]+)$", RegexOptions.Multiline)]
    private static partial Regex Line();

    [GeneratedRegex(@"\s*\[(?<key>[\p{L}-]+)::\s*(?<value>[^\]]*)\]")]
    internal static partial Regex Field();
}
