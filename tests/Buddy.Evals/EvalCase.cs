using System.Globalization;
using System.Text.Json;
using Buddy.Core.Vault;

namespace Buddy.Evals;

/// <summary>
/// One test case of a prompt, read from Cases/&lt;area&gt;/&lt;name&gt;.json:
/// <code>
/// {
///   "kind": "call-people",              // which prompt function (see Kinds)
///   "description": "…",                 // what the case is about
///   "today": "2026-11-20",              // optional, the day the prompt is written on
///   "me": "Andrea Galli",               // optional, the developer
///   "people": ["## Laura Neri", "…"],   // optional, the Persone note (a string or a list of lines)
///   "input": { … },                     // what the kind needs
///   "expect": { … }                     // the checks on the answer (see Checks)
/// }
/// </code>
/// Texts can be a string or a list of lines (joined with "\n"), to keep long notes readable in JSON.
/// Every name and fact is invented: no case may contain anything from a real vault.
/// </summary>
public sealed class EvalCase
{
    public required string Name { get; init; }          // "people/call-nothing-new"
    public required string Path { get; init; }
    public required string Kind { get; init; }
    public string Description { get; init; } = "";
    public DateOnly Today { get; init; }
    public string? Me { get; init; }
    public IReadOnlyList<Person> People { get; init; } = [];
    public string PeopleNote { get; init; } = "";
    public required JsonElement Input { get; init; }
    public required JsonElement Expect { get; init; }

    /// <summary>The problems of the file itself (unknown kind, missing inputs, misspelled checks); empty when it is fine.</summary>
    public List<string> Problems { get; } = [];

    private static readonly string[] TopLevel = ["kind", "description", "today", "me", "people", "input", "expect"];

    public static EvalCase Load(string path, string root)
    {
        var name = System.IO.Path.GetRelativePath(root, path).Replace('\\', '/');
        name = name.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ? name[..^5] : name;
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(File.ReadAllText(path), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        }
        catch (JsonException ex)
        {
            var broken = new EvalCase { Name = name, Path = path, Kind = "?", Input = default, Expect = default };
            broken.Problems.Add($"JSON non valido: {ex.Message}");
            return broken;
        }

        var root_ = document.RootElement;
        var peopleNote = Text(root_, "people");
        var evalCase = new EvalCase
        {
            Name = name,
            Path = path,
            Kind = Text(root_, "kind"),
            Description = Text(root_, "description"),
            Today = DateOnly.TryParseExact(Text(root_, "today"), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)
                ? day : new DateOnly(2026, 11, 20),
            Me = Text(root_, "me") is { Length: > 0 } me ? me : null,
            PeopleNote = peopleNote,
            People = peopleNote.Length > 0 ? Buddy.Core.Vault.People.Parse(peopleNote) : [],
            Input = root_.TryGetProperty("input", out var input) ? input.Clone() : default,
            Expect = root_.TryGetProperty("expect", out var expect) ? expect.Clone() : default,
        };

        foreach (var property in root_.EnumerateObject().Where(p => !TopLevel.Contains(p.Name)))
        {
            evalCase.Problems.Add($"campo sconosciuto «{property.Name}»");
        }

        if (evalCase.Description.Length == 0)
        {
            evalCase.Problems.Add("manca «description»: scrivi cosa verifica il caso");
        }

        if (Kinds.Find(evalCase.Kind) is not { } kind)
        {
            evalCase.Problems.Add($"«kind» sconosciuto: «{evalCase.Kind}» (validi: {string.Join(", ", Kinds.All.Select(k => k.Name))})");
            return evalCase;
        }

        if (evalCase.Input.ValueKind != JsonValueKind.Object)
        {
            evalCase.Problems.Add("manca «input»");
        }
        else
        {
            foreach (var required in kind.RequiredInputs.Where(r => !evalCase.Input.TryGetProperty(r, out _)))
            {
                evalCase.Problems.Add($"manca input.{required}");
            }

            foreach (var property in evalCase.Input.EnumerateObject().Where(p => !kind.RequiredInputs.Contains(p.Name) && !kind.OptionalInputs.Contains(p.Name)))
            {
                evalCase.Problems.Add($"input sconosciuto «{property.Name}» per {kind.Name}");
            }
        }

        if (evalCase.Expect.ValueKind != JsonValueKind.Object)
        {
            evalCase.Problems.Add("manca «expect»: un caso senza controlli non verifica niente");
        }
        else
        {
            evalCase.Problems.AddRange(Checks.Validate(evalCase.Expect, kind));
        }

        return evalCase;
    }

    /// <summary>A text field: a string, or a list of lines joined with "\n"; "" when missing.</summary>
    public static string Text(JsonElement parent, string name) =>
        parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var value) ? Text(value) : "";

    public static string Text(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString() ?? "",
        JsonValueKind.Array => string.Join("\n", value.EnumerateArray().Select(Text)),
        JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False => value.GetRawText(),
        _ => "",
    };

    /// <summary>A list of strings (a single string counts as a list of one).</summary>
    public static IReadOnlyList<string> List(JsonElement parent, string name) =>
        parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var value) ? Items(value) : [];

    /// <summary>The strings of a list, or the single string.</summary>
    public static IReadOnlyList<string> Items(JsonElement value) =>
        value.ValueKind == JsonValueKind.Array ? value.EnumerateArray().Select(Text).ToList() : [Text(value)];

    public static DateOnly Date(JsonElement parent, string name, DateOnly fallback) =>
        DateOnly.TryParseExact(Text(parent, name), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) ? day : fallback;
}
