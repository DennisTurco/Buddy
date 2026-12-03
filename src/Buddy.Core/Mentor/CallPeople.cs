using System.Text;
using System.Text.RegularExpressions;
using Buddy.Core.Vault;

namespace Buddy.Core.Mentor;

/// <summary>
/// What a call says about the people in it, for their cards in Persone: the request to Claude after a transcript is
/// cleaned. The answer has the JSON of <see cref="EpisodeAnalysis"/> ("modifiche", "nuove_persone"), read with its parser.
/// </summary>
public static class CallPeople
{
    /// <summary>The call's text Claude reads: the summary and the cleaned transcript (not the original), cut if very long.</summary>
    public const int MaxChars = 24000;

    public static string Prompt(CallTranscript call, IReadOnlyList<Person> people, string? me)
    {
        var prompt = new StringBuilder();
        prompt.AppendLine(Prompts.PromptLibrary.Render("People/call-people"));
        if (!string.IsNullOrWhiteSpace(me))
        {
            prompt.AppendLine($"Lo sviluppatore è {me.Trim()} («io» nei partecipanti): non proporre modifiche né schede per lui.");
        }

        prompt.AppendLine().AppendLine($"## Call del {call.Date:yyyy-MM-dd}: {call.Title}");
        if (call.People.Count > 0)
        {
            prompt.AppendLine($"Partecipanti: {string.Join(", ", call.People)}");
        }

        if (call.Task is { } task)
        {
            prompt.AppendLine($"Task: {task}");
        }

        prompt.AppendLine().AppendLine(Body(call));
        prompt.AppendLine().AppendLine("## Schede delle persone coinvolte");
        if (people.Count == 0)
        {
            prompt.AppendLine("(nessuna: le persone della call non hanno una scheda)");
        }

        foreach (var person in people)
        {
            prompt.AppendLine().AppendLine(person.Raw);
        }

        return prompt.ToString();
    }

    /// <summary>The note without front matter, title and original text: summary, decisions, actions, cleaned transcript.</summary>
    internal static string Body(CallTranscript call)
    {
        var text = call.Content.ReplaceLineEndings("\n");
        text = Regex.Replace(text, @"\A---\n[\s\S]*?\n---[ \t]*\n", "");
        text = Regex.Replace(text, @"^#[ \t]+[^\n]*\n", "", RegexOptions.Multiline);
        var original = text.IndexOf(CallTranscripts.OriginalHeading, StringComparison.Ordinal);
        if (original >= 0)
        {
            text = text[..original];
        }

        text = text.Trim();
        return text.Length > MaxChars ? text[..MaxChars] + "\n[…trascrizione tagliata…]" : text;
    }
}
