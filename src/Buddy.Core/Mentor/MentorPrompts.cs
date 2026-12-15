using Buddy.Core.Prompts;

namespace Buddy.Core.Mentor;

/// <summary>
/// The mentor's instructions. The goal is growth, not convenience: the mentor asks before it tells, pushes
/// reflection on the approach, connects day-to-day work with habits, and keeps company. Every prompt starts with
/// <see cref="Persona"/>, which carries the personality chosen at first run and the user's name.
/// The wording lives in Prompts/Mentor/*.md (see <see cref="PromptLibrary"/>).
/// </summary>
public static class MentorPrompts
{
    public static string Persona(MentorSettings settings) => PromptLibrary.Render("Mentor/persona",
        ("name", string.IsNullOrWhiteSpace(settings.UserName) ? "" : $" Si chiama {settings.UserName.Trim()}."),
        ("personality", Personalities.Describe(settings)));

    /// <summary>The mentor's reply ends with (or contains) a question: it waits for an answer.</summary>
    public static bool AsksSomething(string reply) => reply.TrimEnd().TrimEnd('*', '_', ' ', ')', '"', '»').EndsWith('?')
                                                     || reply.Split('\n').TakeLast(2).Any(l => l.Contains('?'));

    /// <summary>One more turn of a dialogue the mentor started (check-in, pill, chat…), with what was said so far.</summary>
    public static string FollowUp(MentorSettings settings, string kind, IReadOnlyList<MentorExchange> thread, string mentorReply,
        string answer, string today) => PromptLibrary.Render("Mentor/follow-up",
        ("persona", Persona(settings)), ("journal_layout", JournalLayout), ("profile_rules", PersonalProfileRules), ("today", today),
        ("kind", kind), ("thread", string.Join("\n", thread.Select(t => $"- Tu: {t.Mentor}\n- Lui: {t.User}"))),
        ("mentor_reply", mentorReply), ("answer", answer));

    public static string JournalLayout => PromptLibrary.Render("Mentor/journal-layout");

    /// <summary>
    /// Brings Risultati.md up to date from the journal and the project; <paramref name="year"/> set: also the year's story
    /// for the annual review, else the quarter's summary.
    /// </summary>
    public static string Results(MentorSettings settings, string today, int? year) => PromptLibrary.Render("Mentor/results",
        ("persona", Persona(settings)), ("journal_layout", JournalLayout), ("today", today),
        ("scope", year is null ? "per il trimestre in corso" : $"per tutto il {year}"),
        ("summary_step", year is { } y ? PromptLibrary.Render("Mentor/results-summary-year", ("year", y.ToString(System.Globalization.CultureInfo.InvariantCulture)))
            : PromptLibrary.Render("Mentor/results-summary-quarter")));

    /// <summary>Where the user wants to be in one or two years, written as "## Direzione" in Profilo.md.</summary>
    public static string SaveDirection(MentorSettings settings, string today, string answer) => PromptLibrary.Render("Mentor/direction",
        ("persona", Persona(settings)), ("journal_layout", JournalLayout), ("today", today), ("answer", answer));

    /// <summary>The 1:1 with the manager prepared in Colloqui/&lt;day&gt;.md: done, help needed, questions, last commitments.</summary>
    public static string OneToOne(MentorSettings settings, string today, string day, string manager, string? managerCard) =>
        PromptLibrary.Render("Mentor/one-to-one",
            ("persona", Persona(settings)), ("journal_layout", JournalLayout), ("today", today), ("day", day), ("manager", manager),
            ("manager_card", managerCard is null ? "" : $"Scheda di {manager} (da Persone):\n{managerCard}"));

    /// <summary>How the 1:1 went: feedback and commitments in the meeting's note and the feedback in Profilo.md.</summary>
    public static string OneToOneOutcome(MentorSettings settings, string today, string day, string manager, string answer) =>
        PromptLibrary.Render("Mentor/one-to-one-outcome",
            ("persona", Persona(settings)), ("journal_layout", JournalLayout), ("profile_rules", PersonalProfileRules), ("today", today),
            ("day", day), ("manager", manager), ("answer", answer));

    /// <summary>How the personal profile is kept: useful to the mentor, respectful, never clinical.</summary>
    public static string PersonalProfileRules => PromptLibrary.Render("Mentor/personal-profile-rules");

    public static string CheckIn(MentorSettings settings, string priorities) =>
        PromptLibrary.Render("Mentor/check-in", ("persona", Persona(settings)), ("priorities", priorities));

    public const string CheckOut = """
        Fine giornata. Fammi un breve check-out: cosa è andato bene, cosa ti ha bloccato o rallentato,
        cosa faresti diversamente domani, e come ti senti da 1 a 5.
        """;

    public static string SaveAnswer(MentorSettings settings, string kind, string question, string answer, string today) =>
        PromptLibrary.Render("Mentor/save-answer",
            ("persona", Persona(settings)), ("journal_layout", JournalLayout), ("profile_rules", PersonalProfileRules), ("today", today),
            ("kind", kind), ("question", question), ("answer", answer));

    /// <summary>The three kinds of friendly questions, picked at random for each chat slot.</summary>
    public static IReadOnlyList<string> ChatKinds { get; } = ["crescita", "fuori tema", "conoscerti"];

    /// <param name="topic">What the user asked to talk about ("/chiacchiera scacchi", or a line written in the side
    /// chat); when given, it replaces <paramref name="kind"/>.</param>
    public static string Chat(MentorSettings settings, string today, string kind, string? interest, string? topic = null) =>
        PromptLibrary.Render("Mentor/chat",
            ("persona", Persona(settings)), ("journal_layout", JournalLayout), ("today", today),
            ("request", ChatRequest(kind, interest, topic)),
            ("length", string.IsNullOrWhiteSpace(topic) ? "1-2 frasi" : "al massimo 4 frasi"));

    private static string ChatRequest(string kind, string? interest, string? topic) =>
        !string.IsNullOrWhiteSpace(topic)
            ? PromptLibrary.Render("Mentor/chat-topic", ("topic", topic.Trim()))
            : kind switch
            {
                "fuori tema" => PromptLibrary.Render("Mentor/chat-off-topic", ("interest", interest ?? "un suo interesse")),
                "conoscerti" => PromptLibrary.Render("Mentor/chat-know-you"),
                _ => PromptLibrary.Render("Mentor/chat-growth"),
            };

    public static string Pill(MentorSettings settings, string today, IEnumerable<string> topics, string kind, string? work = null) =>
        PromptLibrary.Render("Mentor/pill",
            ("persona", Persona(settings)), ("journal_layout", JournalLayout), ("today", today),
            ("topics", string.Join(", ", topics)), ("work_hint", WorkHint(work)), ("kind", kind));

    /// <summary>What he is working on, so the pill teaches something behind it: learning on the real job sticks.</summary>
    internal static string WorkHint(string? work) =>
        string.IsNullOrWhiteSpace(work) ? "" : PromptLibrary.Render("Mentor/work-hint", ("work", work));

    /// <summary>The quarter's goals the user gave: written in Profilo.md, then a short confirmation.</summary>
    public static string SaveQuarterGoals(MentorSettings settings, string today, DateOnly quarterEnd, string answer) =>
        PromptLibrary.Render("Mentor/quarter-goals",
            ("persona", Persona(settings)), ("journal_layout", JournalLayout), ("today", today),
            ("quarter_end", quarterEnd.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)), ("answer", answer));

    /// <summary>A task just went to review: one question to learn from it while it is fresh.</summary>
    public static string TaskRetro(MentorSettings settings, string today, string task) =>
        PromptLibrary.Render("Mentor/task-retro", ("persona", Persona(settings)), ("today", today), ("task", task));

    public static IReadOnlyList<string> PillKinds { get; } =
    [
        "pillola di conoscenza tecnica: un concetto spiegato bene (es. differenza tra TCP e UDP), con un esempio concreto",
        "consiglio di metodo: un approccio o un'abitudine da sviluppatore (stime, debugging, code review, comunicazione, focus)",
        "spiegamelo tu: NON spiegare; chiedigli di spiegarti in parole sue un concetto che dovrebbe conoscere o che sta imparando, per consolidarlo",
        "approccio quotidiano: uno spunto per affrontare meglio le cose di tutti i giorni (decisioni, priorità, gestione degli errori, feedback)",
    ];

    public static string Retro(MentorSettings settings, string today, string gitLog, string stats) =>
        PromptLibrary.Render("Mentor/retro",
            ("persona", Persona(settings)), ("journal_layout", JournalLayout), ("today", today), ("git_log", gitLog), ("stats", stats));

    /// <summary>Marker returned by <see cref="Review"/> when no pill is due.</summary>
    public const string NothingToReview = "NESSUNO";

    /// <summary>Spaced repetition: picks the most overdue pill and asks a recall question, without the answer.</summary>
    public static string Review(MentorSettings settings, string today) =>
        PromptLibrary.Render("Mentor/review",
            ("persona", Persona(settings)), ("journal_layout", JournalLayout), ("today", today), ("nothing_to_review", NothingToReview));

    public static string ReviewAnswer(MentorSettings settings, string question, string answer, string today) =>
        PromptLibrary.Render("Mentor/review-answer",
            ("persona", Persona(settings)), ("journal_layout", JournalLayout), ("today", today), ("day", today[..10]),
            ("question", question), ("answer", answer));

    /// <summary>First journal entry after the first-run wizard: seeds Profilo.md with what the user told.</summary>
    public static string Welcome(MentorSettings settings, string today) =>
        PromptLibrary.Render("Mentor/welcome",
            ("persona", Persona(settings)), ("journal_layout", JournalLayout), ("today", today),
            ("interests", settings.Interests.Count > 0 ? string.Join(", ", settings.Interests) : "nessuno"));

    public const string ApproachQuestion =
        "Prima di passarlo a Claude: **come lo affronteresti tu?** Approccio, flusso, punti a rischio. " +
        "Scrivi la tua idea (anche a grandi linee) oppure *salta*.";

    public static string ApproachForClaude(string action, string approach) =>
        PromptLibrary.Render("Mentor/approach-for-claude", ("action", action), ("approach", approach));

    public static string SaveApproach(string today, string task, string approach) =>
        PromptLibrary.Render("Mentor/save-approach", ("journal_layout", JournalLayout), ("today", today), ("task", task), ("approach", approach));

    public static string Break(int minutes) =>
        $"Sei al PC da più di {minutes} minuti di fila. Alzati 5 minuti: acqua, sguardo lontano dallo schermo, due passi. 🙂";
}

/// <summary>One turn of a dialogue with the mentor: what it said and what the user answered.</summary>
public sealed record MentorExchange(string Mentor, string User);
