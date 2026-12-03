using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Buddy.Evals;

/// <summary>
/// The checks a case can ask for in "expect". Texts are compared ignoring case and markdown emphasis.
/// <list type="bullet">
/// <item>Any answer: "contains" (all of them), "notContains", "anyOf" (a list of groups: one word of each group),
/// "maxChars", "section" ({"from": "Primo messaggio", "contains", "notContains", "maxChars"}: the same, on the text
/// after the first "from").</item>
/// <item>JSON of the people's cards (call-people, episode-analysis), read with the app's own parser: "parses",
/// "noChanges", "maxChanges", "changes" ([{"person", "field" (one or a list), "important", "valueAnyOf"}]),
/// "newPeople", "noNewPeople", "valuesNotContain" (values and reasons of the changes, new people's descriptions),
/// "lesson" and "aboutMe" ("empty" or "present").</item>
/// <item>call-clean, read with CallTranscripts.Parse: "parses", "participants", and "summary", "decisions",
/// "actions", "remember", "open" (a list of words that must all be there, or "empty").</item>
/// <item>people-relevant: "relevant" (the names that must be found), "exactly" (and nobody else).</item>
/// </list>
/// </summary>
public static class Checks
{
    public static IEnumerable<string> Validate(JsonElement expect, Kind kind)
    {
        foreach (var check in expect.EnumerateObject())
        {
            if (!kind.Checks.Contains(check.Name))
            {
                yield return $"controllo sconosciuto «{check.Name}» per {kind.Name} (validi: {string.Join(", ", kind.Checks)})";
                continue;
            }

            var ok = check.Name switch
            {
                "maxChars" or "maxChanges" => check.Value.ValueKind == JsonValueKind.Number,
                "parses" or "noChanges" or "noNewPeople" or "exactly" => check.Value.ValueKind is JsonValueKind.True or JsonValueKind.False,
                "lesson" or "aboutMe" => check.Value.GetString() is "empty" or "present",
                "section" => check.Value.ValueKind == JsonValueKind.Object && EvalCase.Text(check.Value, "from").Length > 0,
                "changes" => check.Value.ValueKind == JsonValueKind.Array
                             && check.Value.EnumerateArray().All(c => c.ValueKind == JsonValueKind.Object && EvalCase.Text(c, "person").Length > 0),
                "anyOf" => check.Value.ValueKind == JsonValueKind.Array && check.Value.EnumerateArray().All(g => g.ValueKind == JsonValueKind.Array),
                "summary" or "decisions" or "actions" or "remember" or "open" =>
                    check.Value.ValueKind == JsonValueKind.Array || check.Value.GetString() == "empty",
                _ => check.Value.ValueKind == JsonValueKind.Array,
            };
            if (!ok)
            {
                yield return $"«{check.Name}» ha un valore del tipo sbagliato";
            }
        }
    }

    /// <summary>The checks that failed, each a short line; empty when the answer passes.</summary>
    public static List<string> Run(JsonElement expect, Answer answer)
    {
        var failed = new List<string>();
        foreach (var check in expect.EnumerateObject())
        {
            var value = check.Value;
            switch (check.Name)
            {
                case "contains":
                    failed.AddRange(Missing(answer.Text, EvalCase.List(expect, "contains")).Select(w => $"manca «{w}»"));
                    break;
                case "notContains":
                    failed.AddRange(Present(answer.Text, EvalCase.List(expect, "notContains")).Select(w => $"contiene «{w}»"));
                    break;
                case "anyOf":
                    foreach (var group in value.EnumerateArray().Select(g => g.EnumerateArray().Select(EvalCase.Text).ToList()))
                    {
                        if (!group.Any(w => Has(answer.Text, w)))
                        {
                            failed.Add($"nessuna tra {string.Join(" / ", group.Select(w => $"«{w}»"))}");
                        }
                    }

                    break;
                case "maxChars" when answer.Text.Length > value.GetInt32():
                    failed.Add($"troppo lunga: {answer.Text.Length} caratteri (max {value.GetInt32()})");
                    break;
                case "section":
                    failed.AddRange(Section(value, answer.Text));
                    break;
                case "parses" when answer.Parsed != value.GetBoolean():
                    failed.Add(value.GetBoolean() ? "l'app non riesce a leggere la risposta" : "la risposta doveva essere illeggibile");
                    break;
                default:
                    failed.AddRange(answer.Findings is not null ? FindingsCheck(check.Name, value, answer)
                        : answer.Call is not null ? CallCheck(check.Name, value, answer)
                        : answer.Relevant is not null ? RelevantCheck(check.Name, value, expect, answer)
                        : answer.Parsed == false && check.Name is not ("maxChars" or "parses") ? [$"{check.Name}: risposta non letta"] : []);
                    break;
            }
        }

        return failed;
    }

    private static IEnumerable<string> FindingsCheck(string name, JsonElement value, Answer answer)
    {
        var findings = answer.Findings!;
        switch (name)
        {
            case "noChanges" when value.GetBoolean() && findings.Changes.Count > 0:
                yield return $"doveva non cambiare niente, propone {findings.Changes.Count} modifiche: "
                             + string.Join("; ", findings.Changes.Select(c => $"{c.Person}·{c.Field}·{c.Value}"));
                break;
            case "maxChanges" when findings.Changes.Count > value.GetInt32():
                yield return $"{findings.Changes.Count} modifiche (max {value.GetInt32()})";
                break;
            case "changes":
                foreach (var wanted in value.EnumerateArray())
                {
                    var person = EvalCase.Text(wanted, "person");
                    var fields = EvalCase.List(wanted, "field");
                    var words = EvalCase.List(wanted, "valueAnyOf");
                    var match = findings.Changes.Where(c => c.Person.Equals(person, StringComparison.CurrentCultureIgnoreCase)
                                                            && (fields.Count == 0 || fields.Contains(c.Field, StringComparer.OrdinalIgnoreCase))
                                                            && (words.Count == 0 || words.Any(w => Has(c.Value, w))))
                        .ToList();
                    if (match.Count == 0)
                    {
                        yield return $"manca una modifica per {person}{(fields.Count > 0 ? $" ({string.Join("/", fields)})" : "")}"
                                     + (words.Count > 0 ? $" con {string.Join(" / ", words)}" : "");
                    }
                    else if (wanted.TryGetProperty("important", out var important) && match.All(c => c.Important != important.GetBoolean()))
                    {
                        yield return $"la modifica per {person} doveva essere importante={important.GetBoolean()}";
                    }
                }

                break;
            case "newPeople":
                foreach (var person in EvalCase.Items(value))
                {
                    if (!findings.NewPeople.Any(p => Has(p.Name, person)))
                    {
                        yield return $"manca la nuova persona «{person}»";
                    }
                }

                break;
            case "noNewPeople" when value.GetBoolean() && findings.NewPeople.Count > 0:
                yield return $"aggiunge persone che non doveva: {string.Join(", ", findings.NewPeople.Select(p => p.Name))}";
                break;
            case "valuesNotContain":
                var texts = findings.Changes.SelectMany(c => new[] { c.Value, c.Reason })
                    .Concat(findings.NewPeople.SelectMany(p => new[] { p.Role, p.Description }));
                foreach (var word in value.EnumerateArray().Select(EvalCase.Text))
                {
                    if (texts.FirstOrDefault(t => Has(t, word)) is { } bad)
                    {
                        yield return $"una modifica contiene «{word}»: {bad}";
                    }
                }

                break;
            case "lesson" or "aboutMe":
                var text = name == "lesson" ? findings.Lesson : findings.AboutMe;
                if ((value.GetString() == "empty") != (text.Trim().Length == 0))
                {
                    yield return $"{name}: atteso {value.GetString()}, è «{text}»";
                }

                break;
        }
    }

    private static IEnumerable<string> CallCheck(string name, JsonElement value, Answer answer)
    {
        var call = answer.Call!;
        if (name == "participants")
        {
            foreach (var person in value.EnumerateArray().Select(EvalCase.Text).Where(p => !call.People.Any(q => Has(q, p))))
            {
                yield return $"tra i partecipanti manca «{person}» (ha: {string.Join(", ", call.People)})";
            }

            yield break;
        }

        var section = name switch
        {
            "summary" => call.Summary,
            "decisions" => call.Decisions,
            "actions" => call.Actions,
            "remember" => call.Remember,
            "open" => call.Open,
            _ => null,
        };
        if (section is null)
        {
            yield break;
        }

        if (value.ValueKind == JsonValueKind.String)
        {
            if (section.Trim().Length > 0)
            {
                yield return $"{name}: doveva essere vuota, è «{Short(section)}»";
            }

            yield break;
        }

        foreach (var word in value.EnumerateArray().Select(EvalCase.Text).Where(w => !Has(section, w)))
        {
            yield return $"{name}: manca «{word}»";
        }
    }

    private static IEnumerable<string> RelevantCheck(string name, JsonElement value, JsonElement expect, Answer answer)
    {
        var found = answer.Relevant!;
        var wanted = EvalCase.List(expect, "relevant");
        if (name == "relevant")
        {
            foreach (var person in wanted.Where(w => !found.Contains(w, StringComparer.CurrentCultureIgnoreCase)))
            {
                yield return $"non trova «{person}» (trova: {(found.Count > 0 ? string.Join(", ", found) : "nessuno")})";
            }
        }
        else if (name == "exactly" && value.GetBoolean() && found.Except(wanted, StringComparer.CurrentCultureIgnoreCase).ToList() is { Count: > 0 } extra)
        {
            yield return $"trova anche {string.Join(", ", extra)}";
        }
    }

    private static IEnumerable<string> Section(JsonElement value, string text)
    {
        var from = EvalCase.Text(value, "from");
        var plain = Plain(text);
        var at = plain.IndexOf(Plain(from), StringComparison.CurrentCultureIgnoreCase);
        if (at < 0)
        {
            yield return $"non c'è la parte «{from}»";
            yield break;
        }

        var part = plain[(at + Plain(from).Length)..];
        foreach (var word in Missing(part, EvalCase.List(value, "contains")))
        {
            yield return $"«{from}»: manca «{word}»";
        }

        foreach (var word in Present(part, EvalCase.List(value, "notContains")))
        {
            yield return $"«{from}»: contiene «{word}»";
        }

        if (value.TryGetProperty("maxChars", out var max) && part.Trim().Length > max.GetInt32())
        {
            yield return $"«{from}»: {part.Trim().Length} caratteri (max {max.GetInt32()})";
        }
    }

    private static IEnumerable<string> Missing(string text, IEnumerable<string> words) => words.Where(w => !Has(text, w));

    private static IEnumerable<string> Present(string text, IEnumerable<string> words) => words.Where(w => Has(text, w));

    /// <summary>The word in the text, ignoring case, accents written or not, and markdown emphasis.</summary>
    private static bool Has(string text, string word) =>
        Plain(text).Contains(Plain(word), StringComparison.CurrentCultureIgnoreCase)
        || CultureInfo.InvariantCulture.CompareInfo.IndexOf(Plain(text), Plain(word), CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) >= 0;

    private static string Plain(string text) => Regex.Replace(text.ReplaceLineEndings("\n"), @"\*\*|__|`", "");

    private static string Short(string text) => text.Length > 80 ? text[..80] + "…" : text;
}
