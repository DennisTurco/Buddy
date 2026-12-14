using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Buddy.Core.Vault;

/// <summary>
/// Since when each open task has not changed: its text and column are remembered with the day they were first seen
/// so, in Buddy's data folder (<c>card-activity.json</c>, not in the vault). A task in progress or waiting that has
/// not moved for <see cref="StaleDays"/> days shows "ferma da N giorni". The count starts the first time Buddy sees
/// the card: nothing is guessed about before.
/// </summary>
public static class CardActivity
{
    /// <summary>The file (set by the app); null keeps nothing (tests, tools): no card is ever stale.</summary>
    public static string? Path { get; set; }

    /// <summary>Days without a change after which a task in progress or waiting is pointed out.</summary>
    public const int StaleDays = 5;

    private static readonly Lock Gate = new();

    private sealed record Seen(string Hash, DateOnly Since)
    {
        /// <summary>The columns the task was seen in, with the day it got there (oldest first): its moves.</summary>
        public List<Step> Steps { get; init; } = [];
    }

    /// <summary>A column the task got to, on a day.</summary>
    public sealed record Step(DateOnly Day, string Column);



    private static Dictionary<string, Seen>? _data;

    /// <summary>
    /// Records the board's open tasks (by ID) and returns, for each, the day since which it is unchanged. Tasks no
    /// longer open are forgotten. A failure to write is ignored (the count restarts).
    /// </summary>
    public static IReadOnlyDictionary<string, DateOnly> Update(ProjectBoard board, DateOnly today, string? path = null)
    {
        path ??= Path;
        if (path is null)
        {
            return new Dictionary<string, DateOnly>();
        }

        lock (Gate)
        {
            _data ??= Load(path);
            var open = board.Columns.Where(c => c.Key is not ("fatti" or "rifiutati" or "appunti"))
                .SelectMany(c => c.Items.Where(i => i.Id is not null).Select(i => (Id: i.Id!, Hash: Hash(c.Key + "\n" + i.Raw),
                    Column: i.InProgress ? "corso" : i.Waiting ? "attesa" : c.Key)))
                .GroupBy(x => x.Id).Select(g => g.First()).ToList();
            var changed = false;
            var next = new Dictionary<string, Seen>(StringComparer.Ordinal);
            foreach (var (id, hash, column) in open)
            {
                var steps = _data.TryGetValue(id, out var seen) ? seen.Steps : [];
                if (steps.Count == 0 || steps[^1].Column != column)
                {
                    steps = [.. steps.TakeLast(19), new Step(today, column)];
                    changed = true;
                }

                if (seen is not null && seen.Hash == hash)
                {
                    next[id] = seen with { Steps = steps };
                }
                else
                {
                    next[id] = new Seen(hash, today) { Steps = steps };
                    changed = true;
                }
            }

            changed |= next.Count != _data.Count;
            _data = next;
            if (changed)
            {
                try
                {
                    Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
                    File.WriteAllText(path, JsonSerializer.Serialize(next));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                }
            }

            return next.ToDictionary(x => x.Key, x => x.Value.Since);
        }
    }

    /// <summary>The tasks that reached a column on <paramref name="day"/> (while Buddy was watching), with that column.</summary>
    public static IReadOnlyList<(string Id, string Column)> MovedOn(DateOnly day)
    {
        lock (Gate)
        {
            return _data is null ? [] : _data.Where(x => x.Value.Steps.Count > 1 && x.Value.Steps[^1].Day == day)
                .Select(x => (x.Key, x.Value.Steps[^1].Column)).ToList();
        }
    }

    /// <summary>The columns an open task went through while Buddy was watching (for its history in the panel).</summary>
    public static IReadOnlyList<Step> Moves(string id)
    {
        lock (Gate)
        {
            return _data is not null && _data.TryGetValue(id, out var seen) ? seen.Steps : [];
        }
    }

    /// <summary>"ferma da 6 giorni" when <paramref name="since"/> is at least <see cref="StaleDays"/> days ago; null otherwise.</summary>
    public static string? Label(DateOnly? since, DateOnly today) =>
        since is { } day && today.DayNumber - day.DayNumber >= StaleDays ? $"ferma da {today.DayNumber - day.DayNumber} giorni" : null;

    /// <summary>Forgets what was loaded (tests).</summary>
    public static void Reset()
    {
        lock (Gate)
        {
            _data = null;
        }
    }

    private static Dictionary<string, Seen> Load(string path)
    {
        try
        {
            return File.Exists(path) ? JsonSerializer.Deserialize<Dictionary<string, Seen>>(File.ReadAllText(path)) ?? [] : [];
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.Replace("\r\n", "\n"))))[..16];
}
