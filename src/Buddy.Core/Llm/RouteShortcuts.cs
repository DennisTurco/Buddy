using System.Text.RegularExpressions;

namespace Buddy.Core.Llm;

/// <summary>
/// The messages whose route is plain from their words, decided in no time without asking the local model: code or a
/// stack trace goes to Claude, "segnami che…" is an appunto, "a che punto è T-12" a status, "cosa c'è oggi" the day.
/// Anything less clear returns null and goes on to the examples and the model.
/// </summary>
public static partial class RouteShortcuts
{
    public static RouteDecision? Match(string message, string? taskIdPattern = null)
    {
        var text = message.Trim();
        if (text.Length == 0)
        {
            return null;
        }

        // Code, logs and stack traces: reading them is Claude's job.
        if (text.Contains("```", StringComparison.Ordinal) || StackTrace().IsMatch(text))
        {
            return new RouteDecision(RouteKind.Claude) { Source = RouteSource.Rule, Reason = "contiene codice o un errore" };
        }

        if (Note().Match(text) is { Success: true } note && Clean(Duty().Replace(note.Groups["what"].Value, "")) is { Length: > 2 } what)
        {
            return new RouteDecision(RouteKind.Action, "appunto", what) { Source = RouteSource.Rule, Reason = "chiede di annotare" };
        }

        if (Today().IsMatch(text))
        {
            return new RouteDecision(RouteKind.Action, "oggi") { Source = RouteSource.Rule, Reason = "chiede il riepilogo di oggi" };
        }

        if (Changes().IsMatch(text))
        {
            return new RouteDecision(RouteKind.Action, "modifiche") { Source = RouteSource.Rule, Reason = "chiede i file modificati" };
        }

        var id = TaskId(text, taskIdPattern);
        if (id is not null && Status().IsMatch(text))
        {
            return new RouteDecision(RouteKind.Action, "stato", id) { Source = RouteSource.Rule, Reason = $"chiede lo stato di {id}" };
        }

        if (Search().Match(text) is { Success: true } search && Clean(search.Groups["what"].Value) is { Length: > 1 } words)
        {
            return new RouteDecision(RouteKind.Action, "cerca", words) { Source = RouteSource.Rule, Reason = "chiede di cercare nelle note" };
        }

        return null;
    }

    private static string? TaskId(string text, string? pattern)
    {
        try
        {
            var match = string.IsNullOrWhiteSpace(pattern) ? DefaultId().Match(text) : Regex.Match(text, pattern, RegexOptions.None, TimeSpan.FromMilliseconds(200));
            return match.Success ? match.Value.ToUpperInvariant() : null;
        }
        catch (Exception ex) when (ex is ArgumentException or RegexMatchTimeoutException)
        {
            return null;
        }
    }

    /// <summary>The thing to note or search, without the trailing question mark and with a capital letter.</summary>
    private static string Clean(string text)
    {
        var clean = text.Trim().TrimEnd('?', '.', '!', ' ').Trim();
        return clean.Length == 0 ? clean : char.ToUpperInvariant(clean[0]) + clean[1..];
    }

    [GeneratedRegex(@"^\s*(?:segna(?:mi|ti)?|annota(?:mi|ti)?|appunta(?:mi)?|aggiungi agli appunti|metti negli appunti|prendi nota)\b[\s:,]*(?:(?:che|di|del|della|dello|degli|delle)\s+)?(?<what>.+)$",
        RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex Note();

    [GeneratedRegex(@"^\s*(?:cosa|che)\s+(?:c'è|ce|c’è|ho|abbiamo)\s+(?:da\s+fare\s+)?oggi\b|^\s*(?:riepilogo|programma)\s+(?:di\s+)?oggi\b|^\s*/?oggi\s*\??$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Today();

    [GeneratedRegex(@"\b(?:quali|che)\s+file\s+(?:ho|abbiamo|hai)\s+(?:modificato|cambiato|toccato)\b|\bmodifiche\s+(?:nel|al)\s+repo",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Changes();

    [GeneratedRegex(@"\b(?:a\s+che\s+punto|stato\s+(?:di|del)|com'è\s+messo|come\s+(?:va|sta))\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Status();

    [GeneratedRegex(@"^\s*(?:cerca(?:mi)?(?:\s+nelle\s+note)?|dove\s+(?:abbiamo|ho|hanno|è\s+stato)\s+(?:scritto|annotato|parlato|deciso))\s*(?:(?:di|del|della|dello|degli|delle|su|sul|sulla)\s+)?(?<what>.+)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Search();

    /// <summary>"devo sentire Chiara" is noted as "Sentire Chiara".</summary>
    [GeneratedRegex(@"^\s*(?:devo|dobbiamo|bisogna|occorre|devi)\s+", RegexOptions.IgnoreCase)]
    private static partial Regex Duty();

    [GeneratedRegex(@"\b[A-Z][A-Z0-9]+-\d+\b")]
    private static partial Regex DefaultId();

    [GeneratedRegex(@"(?:Exception|Traceback \(most recent call last\)|^\s+at [\w.<>]+\(|error CS\d{4}|\bat .+:line \d+|^\s*File "".+"", line \d+)",
        RegexOptions.Multiline)]
    private static partial Regex StackTrace();
}
