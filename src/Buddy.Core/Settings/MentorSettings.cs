namespace Buddy.Core;

/// <summary>
/// The buddy as a mentor: daily check-in/out, breaks and focus, weekly retrospective, knowledge pills,
/// friendly chats and "how would you do it?" before delegating. What you answer is written by Claude into
/// <see cref="JournalPath"/> (diary, profile, pills log); the buddy itself never writes there.
/// </summary>
public sealed class MentorSettings
{
    public bool Enabled { get; set; } = true;

    /// <summary>How the buddy calls the user.</summary>
    public string UserName { get; set; } = "";

    /// <summary>Who the user reports to: the default person of /colloquio (the 1:1s); empty: asked in the command.</summary>
    public string Manager { get; set; } = "";

    /// <summary>The user's interests (music, films, chess...): topics of the off-topic chats that keep company.</summary>
    public List<string> Interests { get; set; } = [];

    /// <summary>Key of a built-in personality (see <see cref="Mentor.Personalities"/>) or "custom".</summary>
    public string Personality { get; set; } = "mentore";

    /// <summary>Description of the personality when <see cref="Personality"/> is "custom".</summary>
    public string CustomPersonality { get; set; } = "";

    /// <summary>Folder of the journal, profile and pills log (e.g. a "Personale/Buddy" folder of the vault).</summary>
    public string JournalPath { get; set; } = "";

    /// <summary>Working days, e.g. "Monday,Tuesday,Wednesday,Thursday,Friday".</summary>
    public string WorkDays { get; set; } = "Monday,Tuesday,Wednesday,Thursday,Friday";

    /// <summary>Morning check-in time (HH:mm); empty disables it. Proactive messages only come between check-in and check-out.</summary>
    public string CheckInTime { get; set; } = "09:00";

    /// <summary>End-of-day check-out time (HH:mm); empty disables it.</summary>
    public string CheckOutTime { get; set; } = "17:30";

    /// <summary>Suggest a break after this many minutes of continuous activity at the PC; 0 disables it.</summary>
    public int BreakAfterMinutes { get; set; } = 90;

    /// <summary>Default length of /focus.</summary>
    public int FocusMinutes { get; set; } = 50;

    /// <summary>Weekly retrospective day and time; empty time disables it.</summary>
    public string RetroDay { get; set; } = "Friday";
    public string RetroTime { get; set; } = "16:00";

    /// <summary>Knowledge pills, method tips and "explain it to me" questions per working day.</summary>
    public int PillsPerDay { get; set; } = 1;

    /// <summary>
    /// Spaced reviews per working day: a quick question on a pill given days ago (intervals 2, 7, 21, 60 days;
    /// a wrong answer brings it back after 2 days). Nothing is asked when no pill is due.
    /// </summary>
    public int ReviewsPerDay { get; set; } = 1;

    /// <summary>
    /// No mentor messages while you are in a call (microphone used by another app), in full screen or presenting,
    /// or with Windows "do not disturb" on: they wait until you are free.
    /// </summary>
    public bool QuietWhenBusy { get; set; } = true;

    /// <summary>
    /// Pills, reviews and friendly chats wait until the chat has been quiet this long (minutes): right after working
    /// with Claude or the local model you are still on the task. 0 = no wait. Check-in, check-out, retro and breaks
    /// are not held.
    /// </summary>
    public int QuietAfterChatMinutes { get; set; } = 20;

    /// <summary>
    /// Friendly questions per working day: growth (books, what you are learning), off-topic on your interests just
    /// for company, and questions to get to know you better.
    /// </summary>
    public int ChatsPerDay { get; set; } = 2;

    /// <summary>Before sending a task action to Claude, ask how you would approach it and have Claude review your idea.</summary>
    public bool AskApproachBeforeDelegating { get; set; } = true;

    /// <summary>
    /// Commands that delegate real work, for which the approach is asked (comma separated, e.g. "/lavora").
    /// Others, like /contesto or /analisi, go straight to Claude.
    /// </summary>
    public string ApproachCommands { get; set; } = "/lavora";

    /// <summary>True when <paramref name="action"/> (e.g. "/lavora NUSR-1 autonomo") starts with one of <see cref="ApproachCommands"/>.</summary>
    public bool AsksApproachFor(string action)
    {
        var command = action.Trim().Split(' ', 2)[0];
        return Enabled && AskApproachBeforeDelegating
            && ApproachCommands.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Any(c => command.Equals(c.StartsWith('/') ? c : "/" + c, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Topics the pills draw from (empty uses <see cref="DefaultTopics"/>); your profile adds more.
    /// No default list here: the configuration binder would append to it instead of replacing it.
    /// </summary>
    public List<string> Topics { get; set; } = [];

    public static IReadOnlyList<string> DefaultTopics { get; } =
    [
        "reti e protocolli", "database e SQL", "C# e .NET", "architettura del software", "sicurezza applicativa",
        "testing", "git", "frontend e Angular", "stime e pianificazione", "comunicazione nel team", "code review",
        "produttività e focus",
    ];

    /// <summary>Claude model for mentor messages (cheap and fast is fine).</summary>
    public string Model { get; set; } = "haiku";

    /// <summary>
    /// When a conversation is closed (or replaced by a new one), the mentor proposes what is worth remembering from it
    /// (decisions, context, ideas, open points, terms, facts learned): nothing is written without a click. /ricorda
    /// works anyway. When on, what was saved is also given to Claude at the start of each session.
    /// </summary>
    public bool RememberConversations { get; set; } = true;

    /// <summary>Days after which a fact the AI wrote (dated "_(call 2026-11-20)_") is listed as "da riconfermare"; 0 = never.</summary>
    public int StaleFactDays { get; set; } = 180;

    /// <summary>
    /// Most messages per day the mentor sends on its own besides check-in, check-out and the retro (pills, reviews,
    /// chats, breaks, task retros, tips): past it they wait for tomorrow. 0 = no limit. What you ask for is never counted.
    /// </summary>
    public int MaxInterruptionsPerDay { get; set; } = 4;

    /// <summary>Once a working day, a feature of the buddy you have never used, with a button to try it.</summary>
    public bool FeatureTips { get; set; } = true;

    /// <summary>
    /// Episodes (Episodi.md) older than this many months are proposed for removal, once a month, with a button (and
    /// ↶ Annulla): notes about colleagues should not be kept forever. 0 = never proposed.
    /// </summary>
    public int EpisodeRetentionMonths { get; set; } = 12;
}
