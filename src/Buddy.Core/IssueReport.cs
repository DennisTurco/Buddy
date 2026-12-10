using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace Buddy.Core;

/// <summary>
/// /segnala: the text of a bug report, to read and paste in an issue: version, system, what is configured (never
/// paths, names or keys) and the latest warnings of the log with paths, names, emails and anything that looks like a
/// key replaced. Nothing is sent: the user copies it.
/// </summary>
public static partial class IssueReport
{
    public const string NewIssueUrl = "https://github.com/DennisTurco/Buddy/issues/new";

    /// <summary>The report; <paramref name="what"/> is what the user wrote after /segnala (may be empty).</summary>
    public static string Build(BuddySettings settings, string what, IEnumerable<string> logLines, string version)
    {
        var log = logLines
            .Where(l => l.Contains(" WRN ", StringComparison.Ordinal) || l.Contains(" ERR ", StringComparison.Ordinal)
                        || l.Contains(" CRT ", StringComparison.Ordinal) || l.StartsWith("   at ", StringComparison.Ordinal))
            .TakeLast(25)
            .Select(l => Scrub(l.Length > 400 ? l[..400] + "…" : l, settings))
            .ToList();
        return $"""
            ### Cosa è successo
            {(string.IsNullOrWhiteSpace(what) ? "(descrivi cosa facevi e cosa ti aspettavi)" : Scrub(what.Trim(), settings))}

            ### Ambiente
            - Buddy {version}
            - {RuntimeInformation.OSDescription} ({RuntimeInformation.OSArchitecture}), .NET {Environment.Version}
            - Modello locale: {(string.IsNullOrWhiteSpace(settings.Ollama.Model) ? "nessuno" : settings.Ollama.Model)} · Claude: {(string.IsNullOrWhiteSpace(settings.Claude.Model) ? "predefinito" : settings.Claude.Model)}
            - Progetto: {(Directory.Exists(settings.ProjectPath) ? "sì" : "no")} · repository: {(Directory.Exists(settings.Repo.Path) ? "sì" : "no")} · diario: {(Directory.Exists(settings.Mentor.JournalPath) ? "sì" : "no")} · mentore: {(settings.Mentor.Enabled ? "attivo" : "spento")} · modo semplice: {(settings.Assistant.SimpleMode ? "sì" : "no")}

            ### Ultimi avvisi del log
            ```
            {(log.Count == 0 ? "(nessuno)" : string.Join("\n", log))}
            ```
            """;
    }

    /// <summary>Paths of the user's folders, their names, emails and long tokens replaced by placeholders.</summary>
    public static string Scrub(string text, BuddySettings settings)
    {
        var replacements = new List<(string Value, string Placeholder)>
        {
            (settings.ProjectPath, "<progetto>"),
            (settings.Repo.Path, "<repository>"),
            (settings.Mentor.JournalPath, "<diario>"),
            (Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "<home>"),
        };
        foreach (var (value, placeholder) in replacements.Where(r => !string.IsNullOrWhiteSpace(r.Value)).OrderByDescending(r => r.Value.Length))
        {
            text = text.Replace(value, placeholder, StringComparison.OrdinalIgnoreCase)
                .Replace(value.Replace('\\', '/'), placeholder, StringComparison.OrdinalIgnoreCase);
        }

        text = Email().Replace(text, "<email>");
        text = Token().Replace(text, "<chiave>");
        foreach (var name in new[] { settings.Mentor.UserName, Environment.UserName }.Where(n => n is { Length: >= 3 }))
        {
            text = Regex.Replace(text, $@"(?<![\p{{L}}\d]){Regex.Escape(name)}(?![\p{{L}}\d])", "<utente>", RegexOptions.IgnoreCase);
        }

        return text;
    }

    [GeneratedRegex(@"[\w.+-]+@[\w-]+(\.[\w-]+)+")]
    private static partial Regex Email();

    /// <summary>A run of 32+ letters, digits, "-" or "_" with at least one digit: API keys, tokens, hashes.</summary>
    [GeneratedRegex(@"\b(?=[A-Za-z0-9_\-]*\d)[A-Za-z0-9_\-]{32,}\b")]
    private static partial Regex Token();
}
