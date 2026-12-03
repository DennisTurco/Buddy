using System.Collections.Concurrent;
using System.Reflection;
using System.Text.RegularExpressions;

namespace Buddy.Core.Prompts;

/// <summary>
/// The wording of the prompts sent to the models, kept in markdown files next to the code (Prompts/&lt;area&gt;/&lt;name&gt;.md,
/// embedded in the assembly) instead of inside it: easier to read, compare and change. A prompt is named by its path
/// without the extension ("Mentor/check-in"); "{{name}}" in its text is replaced by the value given for it. The file's
/// last line break is not part of the prompt.
/// A file with the same path in <see cref="OverrideFolder"/> (&lt;data&gt;/prompts) wins over the built-in one, so a prompt
/// can be tried out or adapted without rebuilding.
/// </summary>
public static partial class PromptLibrary
{
    private const string ResourcePrefix = "Prompts/";

    private static readonly Assembly Assembly = typeof(PromptLibrary).Assembly;

    private static readonly ConcurrentDictionary<string, string> BuiltIn = new(StringComparer.Ordinal);

    /// <summary>
    /// Where the user's own versions of the prompts are looked for (same relative path, e.g. "Mentor/check-in.md");
    /// null to use only the built-in ones (tests).
    /// </summary>
    public static string? OverrideFolder { get; set; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Buddy", "prompts");

    /// <summary>Prompt name → embedded resource (its folder separator depends on the system that built it).</summary>
    private static readonly Lazy<IReadOnlyDictionary<string, string>> Resources = new(() =>
        Assembly.GetManifestResourceNames()
            .Select(n => (Resource: n, Path: n.Replace('\\', '/')))
            .Where(r => r.Path.StartsWith(ResourcePrefix, StringComparison.Ordinal) && r.Path.EndsWith(".md", StringComparison.Ordinal))
            .ToDictionary(r => r.Path[ResourcePrefix.Length..^3], r => r.Resource, StringComparer.Ordinal));

    /// <summary>The names of the built-in prompts ("Mentor/check-in"…).</summary>
    public static IReadOnlyList<string> Names => Resources.Value.Keys.Order(StringComparer.Ordinal).ToList();

    /// <summary>The placeholders ("{{name}}") of a built-in prompt, each once.</summary>
    public static IReadOnlyList<string> Placeholders(string name) =>
        Placeholder().Matches(BuiltInText(name)).Select(m => m.Groups["name"].Value).Distinct().ToList();

    /// <summary>
    /// The prompt <paramref name="name"/> with its placeholders filled in. In a built-in prompt every placeholder must
    /// get a value and every value must be used (a mistake in the code otherwise); a user's version may leave some out,
    /// and its placeholders without a value stay as they are written.
    /// </summary>
    public static string Render(string name, params (string Name, object? Value)[] values)
    {
        var custom = Custom(name);
        var text = custom ?? BuiltInText(name);
        var given = values.ToDictionary(v => v.Name, v => Convert.ToString(v.Value, System.Globalization.CultureInfo.InvariantCulture) ?? "",
            StringComparer.Ordinal);
        if (custom is null)
        {
            var used = Placeholder().Matches(text).Select(m => m.Groups["name"].Value).ToHashSet(StringComparer.Ordinal);
            if (used.FirstOrDefault(u => !given.ContainsKey(u)) is { } missing)
            {
                throw new InvalidOperationException($"Prompt «{name}»: manca il valore di {{{{{missing}}}}}.");
            }

            if (given.Keys.FirstOrDefault(g => !used.Contains(g)) is { } unknown)
            {
                throw new InvalidOperationException($"Prompt «{name}»: «{unknown}» non è tra i suoi segnaposto.");
            }
        }

        // One pass: a value that contains "{{…}}" (text typed by the user) is not filled in again.
        return Placeholder().Replace(text, m => given.TryGetValue(m.Groups["name"].Value, out var value) ? value : m.Value);
    }

    private static string BuiltInText(string name) => BuiltIn.GetOrAdd(name, static n =>
    {
        using var stream = (Resources.Value.TryGetValue(n, out var resource) ? Assembly.GetManifestResourceStream(resource) : null)
                           ?? throw new InvalidOperationException($"Non c'è il prompt «{n}».");
        using var reader = new StreamReader(stream);
        return Clean(reader.ReadToEnd());
    });

    /// <summary>The user's version of the prompt, or null when there is none (or it cannot be read).</summary>
    private static string? Custom(string name)
    {
        if (OverrideFolder is not { Length: > 0 } folder)
        {
            return null;
        }

        var path = Path.Combine(folder, name.Replace('/', Path.DirectorySeparatorChar) + ".md");
        try
        {
            return File.Exists(path) ? Clean(File.ReadAllText(path)) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>"\n" line endings, without the BOM and the file's last line break.</summary>
    private static string Clean(string text)
    {
        text = text.TrimStart('﻿').ReplaceLineEndings("\n");
        return text.EndsWith('\n') ? text[..^1] : text;
    }

    [GeneratedRegex(@"\{\{(?<name>[A-Za-z0-9_]+)\}\}")]
    private static partial Regex Placeholder();
}
