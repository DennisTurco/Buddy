using System.Globalization;
using System.Text;
using Buddy.Core.Chat;

namespace Buddy.Core.Context;

/// <summary>Where a searched text comes from.</summary>
public enum SearchSourceKind
{
    /// <summary>The project's vault (<see cref="BuddySettings.ProjectPath"/>).</summary>
    Vault,

    /// <summary>The notes shared by every project (<see cref="BuddySettings.SharedNotesPath"/>).</summary>
    Shared,

    /// <summary>The journal folder: diary, profile, retros (<see cref="MentorSettings.JournalPath"/>).</summary>
    Journal,

    /// <summary>A saved chat conversation (&lt;data&gt;/conversations).</summary>
    Conversation,
}

/// <summary>
/// One text the search reads: a note of the vault, of the shared folder or of the journal, or a saved conversation.
/// <paramref name="Path"/> is relative to its folder (the conversation's id for a conversation); <paramref name="Link"/>
/// opens it (Obsidian, or "buddy:riapri/ID" for a conversation).
/// </summary>
public sealed record SearchDocument(SearchSourceKind Kind, string Path, string Title, string Content, DateTimeOffset LastWrite, string? Link)
{
    /// <summary>The source as votes and rankings name it: "vault:Decisioni.md", "conversation:20261203-101010-123".</summary>
    public string Key => SearchSources.Key(Kind, Path);
}

/// <summary>The texts besides the vault the search reads, each folder re-read only when something in it changed.</summary>
public static class SearchSources
{
    private static readonly CultureInfo Italian = CultureInfo.GetCultureInfo("it-IT");

    /// <summary>The link to a saved conversation: clicked in the chat, it reopens it (/riapri).</summary>
    public const string ConversationLinkPrefix = "buddy:riapri/";

    public static string Key(SearchSourceKind kind, string path) => $"{kind.ToString().ToLowerInvariant()}:{path.Replace('\\', '/')}";

    /// <summary>"Decisioni", "comune · Come scrivo i test", "diario · Profilo", "conversazione del 3 dic · retention dati".</summary>
    public static string Label(SearchSourceKind kind, string title) => kind switch
    {
        SearchSourceKind.Shared => $"comune · {title}",
        SearchSourceKind.Journal => $"diario · {title}",
        _ => title,
    };

    private static readonly Lock Gate = new();
    private static readonly Dictionary<string, (string Stamp, IReadOnlyList<SearchDocument> Documents)> Cache = [];

    /// <summary>
    /// The markdown notes of <paramref name="folder"/> (hidden folders skipped), none when it is empty, missing, or
    /// inside <paramref name="skipInside"/> (the vault, already read: a journal kept in the project is not read twice).
    /// </summary>
    public static IReadOnlyList<SearchDocument> Notes(SearchSourceKind kind, string? folder, string? skipInside = null)
    {
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder) || IsInside(folder, skipInside))
        {
            return [];
        }

        try
        {
            var files = Directory.EnumerateFiles(folder, "*.md", SearchOption.AllDirectories)
                .Where(f => !System.IO.Path.GetRelativePath(folder, f).Split('/', '\\').Any(part => part.StartsWith('.')))
                .Select(f => new FileInfo(f))
                .ToList();
            return Cached($"{kind}|{folder}", Stamp(files.Select(f => (f.FullName, f.LastWriteTimeUtc, f.Length))), () =>
                files.Select(f => Read(kind, folder, f)).OfType<SearchDocument>().ToList());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>The saved conversations of <paramref name="folder"/>: what you and the models wrote, the buddy's own lines left out.</summary>
    public static IReadOnlyList<SearchDocument> Conversations(string? folder)
    {
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
        {
            return [];
        }

        try
        {
            var files = Directory.EnumerateFiles(folder, "*.json").Select(f => new FileInfo(f)).ToList();
            return Cached($"conversations|{folder}", Stamp(files.Select(f => (f.FullName, f.LastWriteTimeUtc, f.Length))), () =>
                new ConversationArchive(folder).List(ConversationArchive.MaxConversations).Select(FromConversation).OfType<SearchDocument>().ToList());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    internal static SearchDocument? FromConversation(SavedConversation conversation)
    {
        var text = new StringBuilder();
        foreach (var entry in conversation.Entries.Where(e => e.Speaker is Speaker.User or Speaker.Local or Speaker.Claude))
        {
            text.Append(entry.Speaker == Speaker.User ? "Io: " : entry.Speaker == Speaker.Claude ? "Claude: " : "Buddy: ")
                .AppendLine(entry.Text.Trim()).AppendLine();
        }

        if (text.Length == 0)
        {
            return null;
        }

        var title = $"conversazione del {conversation.Updated.ToLocalTime().ToString("d MMM", Italian)} · {conversation.AiTitle ?? conversation.Title}";
        return new SearchDocument(SearchSourceKind.Conversation, conversation.Id, title, text.ToString(), conversation.Updated,
            ConversationLinkPrefix + conversation.Id);
    }

    private static SearchDocument? Read(SearchSourceKind kind, string folder, FileInfo file)
    {
        try
        {
            var relative = System.IO.Path.GetRelativePath(folder, file.FullName);
            return new SearchDocument(kind, relative, System.IO.Path.GetFileNameWithoutExtension(file.Name),
                File.ReadAllText(file.FullName, Encoding.UTF8), new DateTimeOffset(file.LastWriteTimeUtc, TimeSpan.Zero), Links.Obsidian(file.FullName));
        }
        catch (IOException)
        {
            return null; // held by Obsidian while saving: read at the next search
        }
    }

    private static IReadOnlyList<SearchDocument> Cached(string key, string stamp, Func<IReadOnlyList<SearchDocument>> load)
    {
        lock (Gate)
        {
            if (Cache.TryGetValue(key, out var cached) && cached.Stamp == stamp)
            {
                return cached.Documents;
            }
        }

        var documents = load();
        lock (Gate)
        {
            Cache[key] = (stamp, documents);
        }

        return documents;
    }

    private static string Stamp(IEnumerable<(string Path, DateTime Written, long Length)> files) =>
        string.Join('|', files.OrderBy(f => f.Path, StringComparer.Ordinal).Select(f => $"{f.Path}:{f.Written.Ticks}:{f.Length}"));

    internal static bool IsInside(string folder, string? parent)
    {
        if (string.IsNullOrWhiteSpace(parent))
        {
            return false;
        }

        try
        {
            var relative = System.IO.Path.GetRelativePath(System.IO.Path.GetFullPath(parent), System.IO.Path.GetFullPath(folder));
            return relative == "." || (!relative.StartsWith("..", StringComparison.Ordinal) && !System.IO.Path.IsPathRooted(relative));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }
}
