namespace Buddy.Core;

/// <summary>
/// How the project is looked at (<see cref="BuddySettings.WorkMode"/>): everything; the strategy, that is goals,
/// decisions, people and agreements, to reason about why and where to; or the execution, that is the flow of tasks,
/// tests and the costs, to get things done. A mode only chooses what is in sight: the hidden pages stay reachable with
/// Ctrl+K and every command still works. In strategy Claude also answers as a partner on the strategy.
/// </summary>
public static class WorkModes
{
    public const string All = "";
    public const string Strategy = "strategy";
    public const string Execution = "execution";

    /// <summary>The project window's pages of the strategy (your own pages are always shown).</summary>
    public static readonly IReadOnlySet<string> StrategyPages = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "overview", "company", "goals", "notes", "graph", "decisions", "pending", "risks", "notdoing", "health", "glossary", "cleanup", "people", "commitments", "registry", "calls", "episodes",
        "week", "profile", "features",
    };

    /// <summary>The project window's pages of the execution (your own pages are always shown).</summary>
    public static readonly IReadOnlySet<string> ExecutionPages = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "overview", "board", "archive", "manualtests", "webtests", "notes", "cleanup", "week", "flow", "costs", "aichanges",
        "features",
    };

    /// <summary>A known mode, or <see cref="All"/> for anything else (an empty or old value).</summary>
    public static string Normalize(string? mode) => mode switch
    {
        Strategy => Strategy,
        Execution => Execution,
        _ => All,
    };

    public static bool Shows(string? mode, string page) => Normalize(mode) switch
    {
        Strategy => StrategyPages.Contains(page),
        Execution => ExecutionPages.Contains(page),
        _ => true,
    };

    /// <summary>"🧭 Strategia", "⚙ Operativa", "Tutto".</summary>
    public static string Label(string? mode) => Normalize(mode) switch
    {
        Strategy => "🧭 Strategia",
        Execution => "⚙ Operativa",
        _ => "Tutto",
    };

    /// <summary>What the chat says when the mode changes.</summary>
    public static string Announcement(string? mode) => Normalize(mode) switch
    {
        Strategy => "🧭 Modalità strategia: nel progetto vedi obiettivi, decisioni, persone e accordi; Claude ragiona con te su priorità, alternative e rischi invece che sul codice.",
        Execution => "⚙ Modalità operativa: nel progetto vedi il flusso dei task, i test e i costi.",
        _ => "Modalità completa: nel progetto vedi di nuovo tutte le pagine.",
    };

    /// <summary>Appended to Claude's system prompt in strategy (null otherwise).</summary>
    public static string? Instruction(string? mode) =>
        Normalize(mode) == Strategy ? Prompts.PromptLibrary.Render("Claude/strategy-mode") : null;
}
