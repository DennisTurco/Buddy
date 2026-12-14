namespace Buddy.Core;

/// <summary>The saved projects of one company (those sharing a shared notes folder), or the ones of no company (null).</summary>
public sealed record ProjectGroup(string? Company, IReadOnlyList<ProjectPreset> Projects);

/// <summary>
/// The saved projects grouped by company, for the project menus: projects with the same shared notes folder belong to
/// one company, named after that folder ("Note Acme"), or after the folder holding it when its name is a generic one
/// (Shard/Comune → "Shard").
/// </summary>
public static class ProjectGroups
{
    /// <summary>The companies by name, then the projects of no company; projects by name in each group.</summary>
    public static IReadOnlyList<ProjectGroup> Of(BuddySettings settings)
    {
        string? Shared(ProjectPreset p) =>
            string.Equals(p.Name, settings.ActivePreset, StringComparison.OrdinalIgnoreCase) ? settings.SharedNotesPath : p.SharedNotesPath;

        var byName = StringComparer.CurrentCultureIgnoreCase;
        var groups = settings.Presets
            .GroupBy(p => Key(Shared(p)), StringComparer.Ordinal)
            .Select(g => new ProjectGroup(g.Key is null ? null : CompanyName(Shared(g.First())),
                g.OrderBy(p => p.Name, byName).ToList()))
            .ToList();
        return groups.Where(g => g.Company is not null).OrderBy(g => g.Company, byName)
            .Concat(groups.Where(g => g.Company is null))
            .ToList();
    }

    /// <summary>The company of a project, from its shared notes folder: null without one.</summary>
    public static string? CompanyName(string? sharedNotesPath)
    {
        if (string.IsNullOrWhiteSpace(sharedNotesPath))
        {
            return null;
        }

        var shared = Trim(sharedNotesPath);
        var name = Path.GetFileName(shared);
        return Generic.Contains(name) && Path.GetFileName(Path.GetDirectoryName(shared)) is { Length: > 0 } parent ? parent : name;
    }

    /// <summary>Names that say "shared", not whose: the company is then the folder above.</summary>
    private static readonly HashSet<string> Generic = new(StringComparer.OrdinalIgnoreCase)
    {
        "Comune", "Comuni", "Condiviso", "Condivise", "Condivisi", "Note comuni", "Shared", "Common",
    };

    private static string? Key(string? sharedNotesPath) => string.IsNullOrWhiteSpace(sharedNotesPath) ? null : Normalize(Trim(sharedNotesPath));

    private static string Trim(string path) => Path.GetFullPath(path).TrimEnd('/', '\\');

    private static string Normalize(string path) => OperatingSystem.IsWindows() ? path.ToUpperInvariant() : path;
}
