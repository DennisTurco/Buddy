using System.Text.RegularExpressions;

namespace Buddy.Core.Chat;

/// <summary>
/// The lines Claude ends a decision or a pre-mortem with ("RISCHIO: …", "DECISIONE: …", "DA DECIDERE: …"), taken out
/// of the answer and shown as buttons: each writes its line in Rischi, Decisioni or Da decidere only when clicked.
/// </summary>
public static partial class StrategyProposals
{
    /// <summary>The answer without the proposal lines, and one button per proposal (none: the text unchanged).</summary>
    public static (string Text, IReadOnlyList<ChatAction> Actions) Extract(string text)
    {
        var actions = new List<ChatAction>();
        var kept = Proposal().Replace(text, match =>
        {
            var payload = match.Groups["rest"].Value.Trim();
            var title = payload.Split('|')[0].Trim().Trim('*', '_', '`').Trim();
            if (title.Length == 0)
            {
                return "";
            }

            var short_ = title.Length > 48 ? title[..47].TrimEnd() + "…" : title;
            actions.Add(match.Groups["kind"].Value switch
            {
                "RISCHIO" => new ChatAction($"⚠ Rischio: {short_}", $"/rischio {payload}", "Lo registra in Rischi (si può annullare)"),
                "DECISIONE" => new ChatAction($"⚖ Decisione: {short_}", $"/decisione {payload}", "La registra in Decisioni, con cosa ti aspetti (si può annullare)"),
                "NON FACCIAMO" => new ChatAction($"🚫 Non facciamo: {short_}", $"/non-facciamo {payload}", "La aggiunge alla lista dei no: non verrà riproposta (si può annullare)"),
                _ => new ChatAction($"❓ Da decidere: {short_}", $"/da-decidere {payload}", "La aggiunge alle decisioni in sospeso (si può annullare)"),
            });
            return "";
        });
        return actions.Count == 0 ? (text, []) : (TrailingBlank().Replace(kept, "\n\n").TrimEnd(), actions);
    }

    /// <summary>"a | b | c" in its parts, trimmed, as many as asked (missing ones empty).</summary>
    public static string[] Parts(string payload, int count)
    {
        var parts = payload.Split('|').Select(p => p.Trim().Trim('*', '_', '`').Trim()).ToList();
        while (parts.Count < count)
        {
            parts.Add("");
        }

        return [.. parts.Take(count - 1), string.Join(" | ", parts.Skip(count - 1)).Trim(' ', '|')];
    }

    [GeneratedRegex(@"^[ \t]*(?:[-*]\s*)?\**(?<kind>RISCHIO|DECISIONE|DA DECIDERE|NON FACCIAMO)\**\s*:\**\s*(?<rest>[^\n]+)\n?", RegexOptions.Multiline)]
    private static partial Regex Proposal();

    [GeneratedRegex(@"\n{3,}")]
    private static partial Regex TrailingBlank();
}
