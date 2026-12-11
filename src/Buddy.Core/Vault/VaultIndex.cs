using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;

namespace Buddy.Core.Vault;

/// <summary>
/// Read-only view of the markdown notes of the active project folder. The first use reads them all; after that a
/// change re-reads only the notes it names (a big vault stays quick), and only what is unclear (a folder renamed, too
/// many events at once) reads everything again. Writes go through <see cref="VaultWriter"/>.
/// </summary>
public sealed class VaultIndex : IDisposable
{
    private readonly string _root;
    private readonly FileSystemWatcher? _watcher;
    private readonly Lock _gate = new();
    private List<VaultNote>? _all;
    private IReadOnlyList<VaultNote>? _notes;

    /// <summary>Full paths of the notes changed since the last read (null with them: everything).</summary>
    private readonly HashSet<string> _dirty = new(StringComparer.OrdinalIgnoreCase);

    public VaultIndex(IOptions<BuddySettings> settings)
    {
        _root = settings.Value.ProjectPath;
        if (!Directory.Exists(_root))
        {
            return;
        }

        try
        {
            _watcher = Watch();
        }
        catch (IOException)
        {
            // No watcher to be had (on Linux: the user's inotify instances are all taken, by IDEs and the like): the
            // notes are read again when older than WatcherlessMaxAge instead of on each change.
            _watcher = null;
        }
    }

    /// <summary>Without a file watcher, how long the notes read stay good.</summary>
    private static readonly TimeSpan WatcherlessMaxAge = TimeSpan.FromSeconds(5);

    /// <summary>When the notes were last read, to expire them without a watcher.</summary>
    private long _readAt;

    private FileSystemWatcher Watch()
    {
        var watcher = new FileSystemWatcher(_root, "*.md")
        {
            IncludeSubdirectories = true,
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.DirectoryName,
        };
        try
        {
            watcher.Changed += (_, e) => Invalidate(e.FullPath);
            watcher.Created += (_, e) => Invalidate(e.FullPath);
            watcher.Deleted += (_, e) => Invalidate(e.FullPath);
            watcher.Renamed += (_, e) => Invalidate(e.OldFullPath, e.FullPath);
            // Too many changes at once (the queue overflowed): which notes changed is unknown, so read them all again.
            watcher.Error += (_, _) => Invalidate();
            watcher.EnableRaisingEvents = true;
            return watcher;
        }
        catch
        {
            watcher.Dispose();
            throw;
        }
    }

    public bool IsAvailable => Directory.Exists(_root);

    public IReadOnlyList<VaultNote> Notes
    {
        get
        {
            lock (_gate)
            {
                if (_watcher is null && _all is not null && Environment.TickCount64 - _readAt > WatcherlessMaxAge.TotalMilliseconds)
                {
                    _notes = null;
                    _all = null;
                    _dirty.Clear();
                }

                if (_notes is not null)
                {
                    return _notes;
                }

                _readAt = Environment.TickCount64;

                if (_all is null)
                {
                    _all = Load();
                }
                else
                {
                    Update(_all);
                }

                return _notes = _all.ToList();
            }
        }
    }

    public VaultNote? Find(string relativePath) =>
        Notes.FirstOrDefault(n => string.Equals(NormalizeSeparators(n.RelativePath), NormalizeSeparators(relativePath), StringComparison.OrdinalIgnoreCase));

    private static string NormalizeSeparators(string path) => path.Replace('\\', '/');

    /// <summary>
    /// Returns every block that mentions <paramref name="id"/>: a top-level list item or heading whose
    /// first line contains the id, together with its nested lines.
    /// </summary>
    public IReadOnlyList<VaultBlock> FindBlocks(string id)
    {
        var pattern = new Regex($@"(?<![\w-]){Regex.Escape(id)}(?!\d)", RegexOptions.IgnoreCase);
        var result = new List<VaultBlock>();
        foreach (var note in Notes)
        {
            result.AddRange(MarkdownBlocks.Split(note.Content)
                .Where(b => pattern.IsMatch(b.FirstLine))
                .Select(b => new VaultBlock(note.RelativePath, b.Text)));
        }

        return result;
    }

    /// <summary>Reads the vault again on next use: after Buddy itself moved files (the watcher may be late, or miss a folder).</summary>
    public void Refresh() => Invalidate();

    /// <summary>A note was added, changed, renamed or deleted. Raised on a background thread.</summary>
    public event Action? Changed;

    private void Invalidate() => Invalidate(null);

    /// <summary>
    /// The named notes are read again at next use; a path that is not a note (a folder renamed or deleted, whose notes
    /// the watcher does not list one by one), or none, means everything.
    /// </summary>
    private void Invalidate(params string?[]? paths)
    {
        lock (_gate)
        {
            _notes = null;
            if (paths is null || paths.Length == 0 || paths.Any(p => p is null || !p.EndsWith(".md", StringComparison.OrdinalIgnoreCase)))
            {
                _all = null;
                _dirty.Clear();
            }
            else
            {
                _dirty.UnionWith(paths!);
            }
        }

        Changed?.Invoke();
    }

    /// <summary>Re-reads the changed notes in place, drops the deleted ones, adds the new ones at the end.</summary>
    private void Update(List<VaultNote> notes)
    {
        foreach (var path in _dirty.ToList())
        {
            var relative = Path.GetRelativePath(_root, path);
            var at = notes.FindIndex(n => string.Equals(n.RelativePath, relative, StringComparison.OrdinalIgnoreCase));
            if (!File.Exists(path) || Hidden(relative))
            {
                if (at >= 0)
                {
                    notes.RemoveAt(at);
                }

                _dirty.Remove(path);
                continue;
            }

            try
            {
                var note = new VaultNote(relative, File.ReadAllText(path, Encoding.UTF8));
                if (at >= 0)
                {
                    notes[at] = note;
                }
                else
                {
                    notes.Add(note);
                }

                _dirty.Remove(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Obsidian may hold the file while saving: the old text stays, and it is tried again next time.
            }
        }
    }

    /// <summary>Hidden folders: Obsidian's .trash (notes deleted from Buddy), .obsidian, .git.</summary>
    private static bool Hidden(string relative) => relative.Split('/', '\\').Any(part => part.StartsWith('.'));

    private List<VaultNote> Load()
    {
        if (!IsAvailable)
        {
            return [];
        }

        _dirty.Clear();
        var notes = new List<VaultNote>();
        foreach (var path in Directory.EnumerateFiles(_root, "*.md", SearchOption.AllDirectories))
        {
            if (Hidden(Path.GetRelativePath(_root, path)))
            {
                continue;
            }

            try
            {
                notes.Add(new VaultNote(Path.GetRelativePath(_root, path), File.ReadAllText(path, Encoding.UTF8)));
            }
            catch (IOException)
            {
                // Obsidian may hold the file while saving; it is picked up on the next change event.
            }
        }

        return notes;
    }

    public void Dispose() => _watcher?.Dispose();
}

public sealed record VaultNote(string RelativePath, string Content)
{
    public string Title => Path.GetFileNameWithoutExtension(RelativePath);
}

public sealed record VaultBlock(string RelativePath, string Text);
