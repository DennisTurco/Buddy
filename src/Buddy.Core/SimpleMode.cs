namespace Buddy.Core;

/// <summary>
/// What simple mode (<see cref="AssistantSettings.SimpleMode"/>) tucks away: the people side and the pages and
/// commands a first look does not need. Nothing is switched off: typed commands still run, and the pages come back
/// when the mode is turned off.
/// </summary>
public static class SimpleMode
{
    /// <summary>Project window pages hidden from the side bar (their ids).</summary>
    public static readonly IReadOnlySet<string> AdvancedPages = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "webtests", "graph", "flow", "costs", "people", "episodes", "aichanges", "calls", "registry", "commitments",
    };

    /// <summary>Commands not suggested.</summary>
    public static readonly IReadOnlySet<string> AdvancedCommands = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "/sentita", "/prepara", "/episodio", "/registro", "/detto", "/accordo", "/impegno", "/impegni", "/chiedi", "/trascrizione-persone",
    };
}
