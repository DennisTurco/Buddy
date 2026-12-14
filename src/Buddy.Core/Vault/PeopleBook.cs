namespace Buddy.Core.Vault;

/// <summary>
/// The people of the project: its Persone note and the one in the shared notes folder (the company's people, common
/// to its projects), read as one list. A person written in both is the project's. Each change goes to the note the
/// person is written in; a new person goes to the project's note, or to the shared one when the project has none.
/// </summary>
public sealed class PeopleBook
{
    private readonly string _projectFolder;
    private readonly HashSet<Person> _shared;

    private PeopleBook(string projectFolder, string? projectFile, string? sharedFile, IReadOnlyList<Person> all, HashSet<Person> shared)
    {
        _projectFolder = projectFolder;
        ProjectFile = projectFile;
        SharedFile = sharedFile;
        All = all;
        _shared = shared;
    }

    /// <summary>The project's Persone note (full path), null when the vault has none.</summary>
    public string? ProjectFile { get; }

    /// <summary>The shared folder's Persone note (full path), null when there is none.</summary>
    public string? SharedFile { get; }

    /// <summary>Everyone, sorted by name: the project's people and the shared ones it does not have.</summary>
    public IReadOnlyList<Person> All { get; }

    /// <summary>True when at least one of the two notes exists.</summary>
    public bool Exists => ProjectFile is not null || SharedFile is not null;

    /// <summary>Where a new person is written: the project's note, the shared one when the project has none, or a new project note.</summary>
    public string NewPersonFile => ProjectFile ?? SharedFile ?? Path.Combine(_projectFolder, People.Note + ".md");

    /// <summary>The person written in the shared note (shown as «comune»).</summary>
    public bool IsShared(Person person) => _shared.Contains(person);

    /// <summary>The note <paramref name="person"/> is written in.</summary>
    public string FileOf(Person person) => IsShared(person) ? SharedFile! : ProjectFile ?? NewPersonFile;

    /// <summary>The note the person called <paramref name="name"/> is written in; null when nobody is called so.</summary>
    public string? FileOf(string name) => Find(name) is { } person ? FileOf(person) : null;

    public Person? Find(string name) => People.Find(All, name);

    /// <summary>The project's people and, when <see cref="BuddySettings.SharedNotesPath"/> has a Persone note, the shared ones.</summary>
    public static PeopleBook Load(VaultIndex vault, BuddySettings settings) =>
        Load(vault.IsAvailable ? vault.Notes : [], settings.ProjectPath, settings.SharedNotesPath);

    public static PeopleBook Load(IEnumerable<VaultNote> projectNotes, string projectFolder, string? sharedFolder)
    {
        var note = projectNotes.Where(n => n.Title.Equals(People.Note, StringComparison.OrdinalIgnoreCase))
            .OrderBy(n => n.RelativePath.Length).FirstOrDefault();
        var projectFile = note is null ? null : Path.GetFullPath(Path.Combine(projectFolder, note.RelativePath));
        var projectPeople = note is null ? [] : People.Parse(note.Content);

        var sharedFile = SharedNotes.PathOf(sharedFolder, People.Note);
        if (sharedFile is not null && string.Equals(sharedFile, projectFile, PathComparison))
        {
            sharedFile = null; // the shared folder is the vault itself: one note, not two
        }

        IReadOnlyList<Person> sharedPeople = [];
        try
        {
            sharedPeople = sharedFile is null ? [] : People.Parse(File.ReadAllText(sharedFile));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            sharedFile = null;
        }

        var extra = sharedPeople.Where(s => People.Find(projectPeople, s.Name) is null).ToHashSet();
        var all = projectPeople.Concat(extra).OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        return new PeopleBook(projectFolder, projectFile, sharedFile, all, extra);
    }

    private static StringComparison PathComparison => OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
}
