namespace Buddy.Core.Vault;

/// <summary>
/// What is said across the company, not only in the active project: the Registro of the shared notes folder (what
/// belongs to no project: "le ferie si chiedono a Simone") and the registries and calls of the other projects that use
/// the same shared folder (Shard/GestioPro, Shard/SupportTool…). Those entries carry the project they come from and
/// their full path as <see cref="SaidEntry.Source"/>, so they are ticked where they are written.
/// </summary>
public static partial class Said
{
    /// <summary>The label of the shared folder's entries.</summary>
    public const string SharedLabel = "comune";

    /// <summary>The project's entries and the shared registry's (the Registro page: what applies to this project).</summary>
    public static IReadOnlyList<SaidEntry> WithShared(VaultIndex vault, BuddySettings settings) =>
        Sorted(All(vault, settings.ProjectPath).Concat(SharedRegistry(settings)));

    /// <summary>
    /// The project's entries, the shared registry's and the other company projects' (Impegni, a person's commitments,
    /// /impegni, /chiedi: who owes what does not stop at one project).
    /// </summary>
    public static IReadOnlyList<SaidEntry> Company(VaultIndex vault, BuddySettings settings) =>
        Sorted(All(vault, settings.ProjectPath).Concat(SharedRegistry(settings)).Concat(OtherProjects(settings)));

    /// <summary>The Registro note of the shared notes folder, null when there is no shared folder.</summary>
    public static string? SharedPath(BuddySettings settings) =>
        string.IsNullOrWhiteSpace(settings.SharedNotesPath) || SameFolder(settings.SharedNotesPath, settings.ProjectPath)
            ? null
            : PathFor(settings.SharedNotesPath);

    /// <summary>The saved projects other than the active one that use the same shared notes folder.</summary>
    public static IReadOnlyList<ProjectPreset> CompanyProjects(BuddySettings settings) =>
        string.IsNullOrWhiteSpace(settings.SharedNotesPath)
            ? []
            : settings.Presets
                .Where(p => !string.IsNullOrWhiteSpace(p.ProjectPath) && !string.IsNullOrWhiteSpace(p.SharedNotesPath)
                            && SameFolder(p.SharedNotesPath, settings.SharedNotesPath)
                            && !SameFolder(p.ProjectPath, settings.ProjectPath)
                            && !p.Name.Equals(settings.ActivePreset, StringComparison.OrdinalIgnoreCase))
                .DistinctBy(p => Path.GetFullPath(p.ProjectPath))
                .ToList();

    /// <summary>"registro", "call «Rilascio»", "comune · registro", "BackupManager · call «Rilascio»".</summary>
    public static string SourceLabel(SaidEntry e)
    {
        var where = e.SourceTitle is { } title && title != Note ? $"call «{title}»" : "registro";
        return e.Project is { } project ? $"{project} · {where}" : where;
    }

    /// <summary>
    /// Adds an entry to the shared registry (created when missing); it comes back with its full path as source and
    /// marked as shared.
    /// </summary>
    public static SaidEntry AddShared(BuddySettings settings, SaidEntry entry)
    {
        var path = SharedPath(settings) ?? throw new IOException("Imposta prima la cartella delle note comuni (Impostazioni → Modelli e percorsi).");
        var added = Add(Path.GetDirectoryName(path)!, entry);
        return added with { Source = Path.GetFullPath(path), Project = SharedLabel };
    }

    /// <summary>The shared registry's entries and those of the company's calls (Comune/Trascrizioni).</summary>
    private static IEnumerable<SaidEntry> SharedRegistry(BuddySettings settings) =>
        (SharedPath(settings) is { } path ? Registry(path, SharedLabel) : [])
        .Concat(CallTranscripts.Shared(settings).SelectMany(FromCall).Select(e => e with { Project = SharedLabel }));

    private static IEnumerable<SaidEntry> OtherProjects(BuddySettings settings)
    {
        foreach (var project in CompanyProjects(settings))
        {
            var root = Path.GetFullPath(project.ProjectPath);
            if (!Directory.Exists(root))
            {
                continue;
            }

            var name = project.Name.Length > 0 ? project.Name : Path.GetFileName(root.TrimEnd('/', '\\'));
            foreach (var entry in Registry(PathFor(root), name))
            {
                yield return entry;
            }

            foreach (var entry in CallTranscripts.ListFolder(root, fullPaths: false).SelectMany(FromCall))
            {
                yield return entry with { Source = Path.Combine(root, entry.Source), Project = name };
            }
        }
    }

    private static IReadOnlyList<SaidEntry> Registry(string path, string project)
    {
        try
        {
            return File.Exists(path)
                ? ParseRegistry(File.ReadAllText(path), Path.GetFullPath(path)).Select(e => e with { Project = project }).ToList()
                : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return []; // being written: next refresh
        }
    }

    private static IReadOnlyList<SaidEntry> Sorted(IEnumerable<SaidEntry> entries) =>
        entries.OrderByDescending(e => e.Date).ThenBy(e => e.Source, StringComparer.OrdinalIgnoreCase).ThenBy(e => e.Line).ToList();

    private static bool SameFolder(string a, string b) =>
        string.Equals(Path.GetFullPath(a).TrimEnd('/', '\\'), Path.GetFullPath(b).TrimEnd('/', '\\'),
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
}
