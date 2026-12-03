using System.Globalization;
using System.Text;
using System.Text.Json;
using Buddy.Core.Prompts;

namespace Buddy.Core.Vault;

/// <summary>
/// A line of the vault that is probably no longer true: a contradiction with another line, or a fact the AI wrote long
/// ago. <paramref name="Proposal"/> is the corrected line (without stamp), empty when the model could not say.
/// </summary>
public sealed record FactProblem(string NotePath, string Note, string Line, string Kind, string Why, string Proposal);

/// <summary>
/// "/controlla-fatti": the cheap model reads Persone, Decisioni, Glossario and Appreso and points out contradictions and
/// old facts; each becomes a proposal (still true, correct, remove) applied through <see cref="AiChanges"/>.
/// </summary>
public static class FactCheck
{
    /// <summary>The notes read, cut when very long.</summary>
    public const int MaxChars = 30000;

    public static string Prompt(IEnumerable<VaultNote> notes, DateOnly today, int days)
    {
        var text = new StringBuilder();
        foreach (var note in Read(notes))
        {
            text.AppendLine($"## Nota: {note.Title}").AppendLine(Decisions.StripExamples(note.Content).Trim()).AppendLine();
        }

        var all = text.ToString().Trim();
        return PromptLibrary.Render("Facts/check",
            ("today", today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
            ("days", days),
            ("notes", all.Length > MaxChars ? all[..MaxChars] + "\n[…]" : all));
    }

    /// <summary>The notes the check reads, among the vault's.</summary>
    public static IReadOnlyList<VaultNote> Read(IEnumerable<VaultNote> notes) =>
        notes.Where(n => DatedFacts.Notes.Contains(n.Title, StringComparer.OrdinalIgnoreCase))
            .GroupBy(n => n.Title, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.OrderBy(n => n.RelativePath.Length).First())
            .ToList();

    /// <summary>
    /// The model's answer as problems on lines that really are in those notes (matched by their trimmed text); null
    /// when the answer is not the JSON asked for.
    /// </summary>
    public static IReadOnlyList<FactProblem>? Parse(string answer, IEnumerable<VaultNote> notes)
    {
        var start = answer.IndexOf('{');
        var end = answer.LastIndexOf('}');
        if (start < 0 || end <= start)
        {
            return null;
        }

        var read = Read(notes);
        try
        {
            using var json = JsonDocument.Parse(answer[start..(end + 1)]);
            if (!json.RootElement.TryGetProperty("problemi", out var list) || list.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            var problems = new List<FactProblem>();
            foreach (var item in list.EnumerateArray())
            {
                string Str(string name) => item.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()!.ReplaceLineEndings(" ").Trim() : "";
                var wanted = Str("riga");
                if (wanted.Length < 3)
                {
                    continue;
                }

                // The line as it really is in the note: the model may drop the dash or spaces at the ends.
                var match = read.Where(n => Str("nota").Length == 0 || n.Title.Equals(Str("nota"), StringComparison.OrdinalIgnoreCase))
                    .SelectMany(n => n.Content.ReplaceLineEndings("\n").Split('\n').Select(l => (Note: n, Line: l)))
                    .FirstOrDefault(x => x.Line.Trim() == wanted || x.Line.Trim().TrimStart('-', '*', ' ') == wanted.TrimStart('-', '*', ' '));
                if (match.Note is null || problems.Any(p => p.Line == match.Line))
                {
                    continue;
                }

                problems.Add(new FactProblem(match.Note.RelativePath, match.Note.Title, match.Line,
                    Str("tipo").ToLowerInvariant() == "contraddizione" ? "contraddizione" : "vecchia", Str("perche"), DatedFacts.Strip(Str("proposta"))));
            }

            return problems.Take(8).ToList();
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// Applies the user's answer to a problem in the note at <paramref name="path"/>: "conferma" refreshes the line's
    /// date, "correggi" puts the proposal in its place (dated today), "togli" removes it. Through the log of the AI's
    /// changes; refused (<see cref="VaultConflictException"/>) when the line is no longer there.
    /// </summary>
    public static (string Line, AiChange? Change) Apply(string path, FactProblem problem, string action, DateOnly today)
    {
        var (replacement, summary) = action switch
        {
            "conferma" => (DatedFacts.Refresh(problem.Line, today), $"confermata: {DatedFacts.Strip(problem.Line).Trim()}"),
            "correggi" when problem.Proposal.Length > 0 =>
                (Indent(problem.Line) + ListMark(problem.Line) + DatedFacts.Stamp(WithoutDash(problem.Proposal), "corretta", today),
                    $"corretta: {problem.Proposal}"),
            "togli" => ("", $"tolta: {DatedFacts.Strip(problem.Line).Trim()}"),
            _ => throw new ArgumentException($"Azione sconosciuta: {action}", nameof(action)),
        };

        var change = AiChanges.Write(path, "controllo dei fatti", summary, () => VaultWriter.ReplaceBlock(path, problem.Line, replacement));
        return (action switch
        {
            "conferma" => $"✅ Confermata in {problem.Note}: {DatedFacts.Strip(problem.Line).Trim()}",
            "correggi" => $"✏ Corretta in {problem.Note}: {problem.Proposal}",
            _ => $"🗑 Tolta da {problem.Note}: {DatedFacts.Strip(problem.Line).Trim()}",
        }, change);
    }

    private static string Indent(string line) => line[..(line.Length - line.TrimStart().Length)];

    /// <summary>The original line's list mark ("- "), so the corrected line stays a list item.</summary>
    private static string ListMark(string line)
    {
        var trimmed = line.TrimStart();
        return trimmed.StartsWith("- ", StringComparison.Ordinal) || trimmed.StartsWith("* ", StringComparison.Ordinal) ? trimmed[..2] : "";
    }

    private static string WithoutDash(string text)
    {
        text = text.Trim();
        return text.StartsWith("- ", StringComparison.Ordinal) || text.StartsWith("* ", StringComparison.Ordinal) ? text[2..].Trim() : text;
    }
}
