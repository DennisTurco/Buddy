using System.Text.RegularExpressions;

namespace Buddy.Core.Vault;

/// <summary>
/// The side bar's "Nuovo appunto" read with its shorthands: "#bug" a tag, "p1" a priority, "@Gino" the person it
/// depends on. What is left is the title; the line is written in the Appunti format with those fields.
/// </summary>
public static partial class QuickNotes
{
    public sealed record Parsed(string Title, IReadOnlyList<string> Tags, string Priority, string Person);

    public static Parsed Parse(string text)
    {
        var tags = Tag().Matches(text).Select(m => m.Groups[1].Value).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var priority = Priority().Match(text) is { Success: true } p ? "P" + p.Groups[1].Value : "";
        var person = Person().Match(text) is { Success: true } at ? at.Groups[1].Value : "";
        var title = Spaces().Replace(Person().Replace(Priority().Replace(Tag().Replace(text, ""), ""), ""), " ").Trim();
        return new Parsed(title.Length > 0 ? title : text.Trim(), tags, priority, person);
    }

    /// <summary>
    /// The board's filter with the same shorthands: "#bug p1 @Gino login" keeps the cards tagged bug, with priority P1,
    /// that depend on Gino and mention "login". Without shorthands it is the plain text search.
    /// </summary>
    public static bool Matches(BoardItem item, string filter)
    {
        var parsed = Parse(filter);
        var rest = Spaces().Replace(Person().Replace(Priority().Replace(Tag().Replace(filter, ""), ""), ""), " ").Trim();
        return parsed.Tags.All(t => item.TagList.Contains(t, StringComparer.OrdinalIgnoreCase))
               && (parsed.Priority.Length == 0 || string.Equals(item.Field("priorita", "priority")?.Trim(), parsed.Priority, StringComparison.OrdinalIgnoreCase))
               && (parsed.Person.Length == 0 || item.Field(People.CardField)?.Contains(parsed.Person, StringComparison.CurrentCultureIgnoreCase) == true)
               && item.Matches(rest);
    }

    /// <summary>The Appunti line: "- 2026-12-14 · title [tag:: bug] [priorita:: P1] [chi:: Gino]".</summary>
    public static string Line(string text, DateOnly day)
    {
        var parsed = Parse(text);
        var line = BoardEntries.Appunto(new NewEntry { Title = parsed.Title, Tags = parsed.Tags }, day);
        if (parsed.Priority.Length > 0)
        {
            line = ItemFields.Set(line, "priorita", parsed.Priority);
        }

        return parsed.Person.Length > 0 ? ItemFields.Set(line, People.CardField, parsed.Person) : line;
    }

    [GeneratedRegex(@"(?<![\w#])#([\p{L}][\p{L}\d_-]*)")]
    private static partial Regex Tag();

    [GeneratedRegex(@"(?<!\w)[pP]([123])(?!\w)")]
    private static partial Regex Priority();

    [GeneratedRegex(@"(?<![\w@])@([\p{L}][\p{L}\d._-]*)")]
    private static partial Regex Person();

    [GeneratedRegex(@"\s{2,}")]
    private static partial Regex Spaces();
}
