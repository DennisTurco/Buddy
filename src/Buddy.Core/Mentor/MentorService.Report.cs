using System.Text;
using Buddy.Core.Vault;

namespace Buddy.Core.Mentor;

/// <summary>
/// "/resoconto": the periodic report on the user, written by Claude from the journal.
/// </summary>
public sealed partial class MentorService
{
    private bool _reporting;

    /// <summary>
    /// "/resoconto": Claude reads the journal (profile, episodes, diary, retros) and answers with a portrait of the user,
    /// marks on a few aspects, strengths, things to improve and the interventions that went well or not. The buddy
    /// writes it on top of Resoconto.md (the older ones stay, to see the marks move) and posts the gist.
    /// </summary>
    internal async Task ReportAsync()
    {
        if (!HasJournal)
        {
            _conversation.PostMentor("Per il resoconto mi serve la cartella del diario: impostala in Impostazioni → Mentore.");
            return;
        }

        if (_reporting)
        {
            _conversation.PostMentor("Sto già preparando il resoconto: un attimo.");
            return;
        }

        _reporting = true;
        try
        {
            var path = ProfileReports.PathFor(_settings);
            var previous = ProfileReports.Read(path).FirstOrDefault();
            var today = DateOnly.FromDateTime(Now);
            _conversation.PostMentor("🪞 Rileggo diario, profilo ed episodi per il tuo resoconto: ci vuole un minuto.");
            _conversation.SetThinking(true);
            var result = await _claude.RunAsync(ProfileReports.Prompt(MentorPrompts.Persona(Settings), today, previous),
                Settings.JournalPath, Settings.Model, timeout: TimeSpan.FromMinutes(8));
            _conversation.SetThinking(false);
            if (!result.Success || ProfileReports.Parse(result.Text, today) is not { } report)
            {
                _conversation.PostMentor("Non sono riuscito a preparare il resoconto" + (result.Success ? "." : $": {result.Text}") + " Riprova con `/andamento profilo`.");
                return;
            }

            try
            {
                AiChanges.Write(path, "resoconto del profilo", $"nuovo resoconto in {ProfileReports.FileName}", () => ProfileReports.Add(path, report));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _conversation.PostMentor($"Non riesco a salvare {ProfileReports.FileName}: {ex.Message}");
                return;
            }

            _conversation.PostMentor(ReportMessage(report, previous));
        }
        finally
        {
            _reporting = false;
        }
    }

    /// <summary>The report in the chat, short: the portrait, the marks with how they moved, one strength and one thing to improve.</summary>
    internal static string ReportMessage(ProfileReport report, ProfileReport? previous)
    {
        var text = new StringBuilder("🪞 **Il tuo resoconto**\n\n").AppendLine(report.Summary).AppendLine();
        var rated = report.Rated.ToList();
        if (rated.Count > 0)
        {
            text.AppendLine(string.Join(" · ", rated.Select(s =>
            {
                var change = ProfileReports.Change(report, previous, s.Aspect);
                return $"{s.Aspect} **{s.Shown}**" + (change is > 0 ? $" ↑{change}" : change is < 0 ? $" ↓{-change}" : "");
            }))).AppendLine();
        }

        // Marks on one or two facts are not given as numbers: they would weigh more than they are worth.
        var forming = report.Forming.Select(s => s.Aspect).ToList();
        if (forming.Count > 0)
        {
            text.AppendLine($"In formazione, con meno di {ProfileReports.MinEvidence} indizi: {string.Join(", ", forming)}. "
                            + "Il voto comparirà quando il diario ne racconterà di più.").AppendLine();
        }

        if (report.Strengths.Count > 0)
        {
            text.AppendLine($"💪 {report.Strengths[0]}");
        }

        if (report.Improvements.Count > 0)
        {
            text.AppendLine($"🎯 {report.Improvements[0]}");
        }

        text.AppendLine().Append($"Tutto il resto (interventi riusciti e no, motivi dei voti) è nella pagina 🪞 Il mio profilo e in {ProfileReports.FileName}.");
        return text.ToString();
    }
}
