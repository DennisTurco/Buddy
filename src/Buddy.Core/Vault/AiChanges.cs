using System.Globalization;
using System.Text.Json;

namespace Buddy.Core.Vault;

/// <summary>
/// One write the AI or the mentor made in a note without the user typing it (a card changed after a call, a person
/// added from an episode, a fact remembered from a conversation…): where, when, why, and the file before and after,
/// so it can be read again and undone (<see cref="AiChanges.Undo"/>).
/// </summary>
public sealed record AiChange(
    string Id, DateTimeOffset Time, string File, string Source, string Summary, string Before, string After, bool Created,
    DateTimeOffset? Undone = null)
{
    /// <summary>The lines the change took away and put in (one block, "\n" text): the compact diff shown on its card.</summary>
    public (IReadOnlyList<string> Removed, IReadOnlyList<string> Added) Diff
    {
        get
        {
            var hunk = AiChanges.Hunk(AiChanges.Lines(Before), AiChanges.Lines(After));
            return (hunk.Removed, hunk.Added);
        }
    }

    /// <summary>"3 dic 10:22".</summary>
    public string When => Time.ToLocalTime().ToString("d MMM HH:mm", CultureInfo.GetCultureInfo("it-IT"));
}

/// <summary>What an undo did: <paramref name="Ok"/> false with the reason when the note changed too much to undo safely.</summary>
public sealed record UndoResult(bool Ok, string Message, string? File = null);

/// <summary>
/// "Modifiche dell'AI": the log of the automatic writes in the vault (one JSON file per change in
/// <see cref="Folder"/>, the latest <see cref="MaxChanges"/> kept) and their undo. A write goes through
/// <see cref="Write{T}"/>, which reads the file before and after it: nothing else to remember for the callers.
/// </summary>
public static class AiChanges
{
    public const int MaxChanges = 500;

    /// <summary>Where the changes are kept (&lt;data&gt;/ai-changes, set by the app); null keeps no log (tests, tools).</summary>
    public static string? Folder { get; set; }

    /// <summary>The default folder: &lt;data&gt;/ai-changes.</summary>
    public static string DefaultFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Buddy", "ai-changes");

    /// <summary>Raised after a change is logged or undone (the "Modifiche dell'AI" page refreshes).</summary>
    public static event Action? Changed;

    private static readonly Lock Gate = new();

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false };

    /// <summary>
    /// Runs <paramref name="write"/> on <paramref name="path"/> and logs what it changed there, with
    /// <paramref name="source"/> ("call del 20 nov «Rilascio»") and <paramref name="summary"/> (one line). Returns the
    /// write's result and the change (null when nothing changed or nothing is logged). Exceptions of the write pass through.
    /// </summary>
    public static (T Result, AiChange? Change) Write<T>(string path, string source, string summary, Func<T> write)
    {
        var existed = System.IO.File.Exists(path);
        var before = existed ? ReadOrEmpty(path) : "";
        var result = write();
        var after = System.IO.File.Exists(path) ? ReadOrEmpty(path) : "";
        if (Folder is null || after == before)
        {
            return (result, null);
        }

        var change = new AiChange(NewId(), DateTimeOffset.Now, Path.GetFullPath(path), source.Trim(), summary.ReplaceLineEndings(" ").Trim(),
            before, after, Created: !existed);
        Save(change);
        Prune();
        Changed?.Invoke();
        return (result, change);
    }

    /// <summary><see cref="Write{T}"/> for a write without a result; the change, or null.</summary>
    public static AiChange? Write(string path, string source, string summary, Action write) =>
        Write(path, source, summary, () =>
        {
            write();
            return true;
        }).Change;

    /// <summary>The changes, newest first.</summary>
    public static IReadOnlyList<AiChange> List(int max = 200)
    {
        if (Folder is not { } folder || !Directory.Exists(folder))
        {
            return [];
        }

        return Directory.EnumerateFiles(folder, "*.json")
            .OrderByDescending(f => Path.GetFileName(f), StringComparer.Ordinal)
            .Take(max)
            .Select(Load)
            .OfType<AiChange>()
            .ToList();
    }

    public static AiChange? Find(string id)
    {
        if (Folder is not { } folder || id.Trim().Length == 0 || id.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            return null;
        }

        var file = Path.Combine(folder, id.Trim() + ".json");
        return System.IO.File.Exists(file) ? Load(file) : null;
    }

    /// <summary>
    /// Undoes a change. The note as the change left it: back to before. Changed since: only the block the change
    /// wrote is put back, when it is still there, once, between the same lines; otherwise nothing is touched and the
    /// reason is given (the note is then to be fixed by hand).
    /// </summary>
    public static UndoResult Undo(string id)
    {
        lock (Gate)
        {
            if (Find(id) is not { } change)
            {
                return new UndoResult(false, "Non trovo più questa modifica nel registro.");
            }

            var name = Path.GetFileNameWithoutExtension(change.File);
            if (change.Undone is not null)
            {
                return new UndoResult(false, $"La modifica a «{name}» è già stata annullata.", change.File);
            }

            if (!System.IO.File.Exists(change.File))
            {
                return change.Created
                    ? Mark(change, $"«{name}» non c'è più: niente da annullare.")
                    : new UndoResult(false, $"«{name}» non c'è più: non posso rimetterla com'era.", change.File);
            }

            var current = ReadOrEmpty(change.File);
            string? restored;
            if (current == change.After)
            {
                restored = change.Before;
            }
            else
            {
                restored = UndoBlock(change.Before, change.After, current);
                if (restored is null)
                {
                    return new UndoResult(false,
                        $"«{name}» è cambiata anche dopo, proprio dove aveva scritto l'AI: non la tocco. Aprila e sistemala a mano.", change.File);
                }
            }

            if (change.Created && restored.Trim().Length == 0)
            {
                System.IO.File.Delete(change.File); // the note did not exist: it goes away again
            }
            else
            {
                VaultWriter.WriteAtomic(change.File, restored);
            }

            return Mark(change, $"↶ Annullata la modifica a «{name}»: {change.Summary}");
        }
    }

    /// <summary>
    /// The current text with the change's block taken back out: the lines the change wrote, found once in the current
    /// text with the same line before and after them as when written, are replaced by the lines it had removed. Null
    /// when the block is not there exactly once (edited since, or ambiguous). Line endings of the current text are kept.
    /// </summary>
    internal static string? UndoBlock(string before, string after, string current)
    {
        var newline = current.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var b = Lines(before);
        var a = Lines(after);
        var c = Lines(current);
        var hunk = Hunk(b, a);

        // The block with one line of context on each side (when there is one), to find it again.
        var contextBefore = hunk.Start > 0 ? a[hunk.Start - 1] : null;
        var contextAfter = hunk.Start + hunk.Added.Count < a.Count ? a[hunk.Start + hunk.Added.Count] : null;
        var matches = new List<int>();
        for (var i = 0; i + hunk.Added.Count <= c.Count; i++)
        {
            if (!hunk.Added.Select((line, k) => c[i + k] == line).All(x => x))
            {
                continue;
            }

            var beforeOk = contextBefore is null ? i == 0 : i > 0 && c[i - 1] == contextBefore;
            var afterIndex = i + hunk.Added.Count;
            var afterOk = contextAfter is null ? afterIndex == c.Count : afterIndex < c.Count && c[afterIndex] == contextAfter;
            if (beforeOk && afterOk)
            {
                matches.Add(i);
            }
        }

        if (matches.Count != 1)
        {
            return null;
        }

        var at = matches[0];
        var result = c.Take(at).Concat(hunk.Removed).Concat(c.Skip(at + hunk.Added.Count)).ToList();
        return string.Join(newline, result);
    }

    /// <summary>The block that differs between two texts: where it starts, the lines it had and the lines it has.</summary>
    internal static (int Start, IReadOnlyList<string> Removed, IReadOnlyList<string> Added) Hunk(IReadOnlyList<string> before, IReadOnlyList<string> after)
    {
        var start = 0;
        while (start < before.Count && start < after.Count && before[start] == after[start])
        {
            start++;
        }

        var end = 0;
        while (end < before.Count - start && end < after.Count - start && before[before.Count - 1 - end] == after[after.Count - 1 - end])
        {
            end++;
        }

        return (start, before.Skip(start).Take(before.Count - start - end).ToList(), after.Skip(start).Take(after.Count - start - end).ToList());
    }

    internal static List<string> Lines(string text) => text.ReplaceLineEndings("\n").Split('\n').ToList();

    private static UndoResult Mark(AiChange change, string message)
    {
        Save(change with { Undone = DateTimeOffset.Now });
        Changed?.Invoke();
        return new UndoResult(true, message, change.File);
    }

    private static string ReadOrEmpty(string path)
    {
        try
        {
            return System.IO.File.ReadAllText(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return "";
        }
    }

    /// <summary>Sortable by time, unique: "20261203-102233-123-ab12".</summary>
    private static string NewId() =>
        DateTimeOffset.Now.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N")[..4];

    private static void Save(AiChange change)
    {
        if (Folder is not { } folder)
        {
            return;
        }

        try
        {
            Directory.CreateDirectory(folder);
            System.IO.File.WriteAllText(Path.Combine(folder, change.Id + ".json"), JsonSerializer.Serialize(change, Json));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The log is a help: a write that cannot be logged is still made.
        }
    }

    private static AiChange? Load(string file)
    {
        try
        {
            return JsonSerializer.Deserialize<AiChange>(System.IO.File.ReadAllText(file), Json);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    private static void Prune()
    {
        if (Folder is not { } folder)
        {
            return;
        }

        try
        {
            foreach (var old in Directory.EnumerateFiles(folder, "*.json").OrderByDescending(f => Path.GetFileName(f), StringComparer.Ordinal).Skip(MaxChanges))
            {
                System.IO.File.Delete(old);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Old changes stay: next time.
        }
    }
}
