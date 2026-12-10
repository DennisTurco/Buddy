using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Buddy.Core;
using Buddy.Core.Claude;
using Buddy.Core.Llm;
using Buddy.Core.Prompts;
using Buddy.Evals;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;

// Prompt test cases: dotnet run --project tests/Buddy.Evals -- [--dry-run] [--filter people/call] [--model haiku|sonnet|<ollama model>]
// [--user-prompts] [--local-only]. Exit code 1 when a case file is invalid or a case fails.
Console.OutputEncoding = Encoding.UTF8;
var dryRun = args.Contains("--dry-run");
var userPrompts = args.Contains("--user-prompts");
var localOnly = args.Contains("--local-only");
string? Option(string name) => args.SkipWhile(a => a != name).Skip(1).FirstOrDefault();
var filter = Option("--filter");
var modelOption = Option("--model");
if (args.Contains("--help") || args.Contains("-h"))
{
    Console.WriteLine("""
        Buddy.Evals: casi di prova dei prompt.
          --dry-run        controlla i casi e scrive i prompt, senza chiamare modelli (anche in CI)
          --filter TESTO   solo i casi il cui nome contiene TESTO (es. people/ o call-clean)
          --model NOME     haiku, sonnet, opus o un modello Claude: tutto a Claude; altro: il modello Ollama
          --user-prompts   usa anche i prompt personalizzati in <data>/prompts (di solito solo quelli dell'app)
          --local-only     solo i casi del modello locale (gratis): quelli per Claude si saltano
        """);
    return 0;
}

// The prompts as shipped, unless asked otherwise: a personal copy must not make a case pass or fail.
if (!userPrompts)
{
    PromptLibrary.OverrideFolder = null;
}

var project = FindUp(AppContext.BaseDirectory, "Buddy.Evals.csproj") ?? Directory.GetCurrentDirectory();
var casesFolder = Path.Combine(project, "Cases");
if (!Directory.Exists(casesFolder))
{
    casesFolder = Path.Combine(AppContext.BaseDirectory, "Cases");
}

var settings = LoadSettings(project);
var cases = Directory.EnumerateFiles(casesFolder, "*.json", SearchOption.AllDirectories)
    .Select(f => EvalCase.Load(f, casesFolder))
    .Where(c => filter is null || c.Name.Contains(filter, StringComparison.OrdinalIgnoreCase))
    .OrderBy(c => c.Name, StringComparer.Ordinal)
    .ToList();
if (cases.Count == 0)
{
    Console.Error.WriteLine($"Nessun caso in {casesFolder}{(filter is null ? "" : $" per «{filter}»")}.");
    return 1;
}

var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + (dryRun ? "-dry" : "");
var results = Path.Combine(project, "results", stamp);
Directory.CreateDirectory(results);

using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
var ollama = new OllamaClient(http, Options.Create(settings));
var claude = new ClaudeOneShot(Options.Create(settings));
var claudeFolder = Directory.CreateTempSubdirectory("buddy-evals-claude-").FullName; // claude -p may write only here: nothing to write

var rows = new List<Row>();
foreach (var evalCase in cases)
{
    var kind = Kinds.Find(evalCase.Kind);
    if (evalCase.Problems.Count > 0 || kind is null)
    {
        rows.Add(new Row(evalCase.Name, "—", "NON VALIDO", evalCase.Problems, TimeSpan.Zero));
        continue;
    }

    Rendered? prompt;
    try
    {
        prompt = kind.Render(evalCase, settings);
    }
    catch (Exception ex) when (ex is InvalidOperationException or KeyNotFoundException or JsonException or FormatException)
    {
        rows.Add(new Row(evalCase.Name, "—", "NON VALIDO", [$"il prompt non si costruisce: {ex.Message}"], TimeSpan.Zero));
        continue;
    }

    var file = Path.Combine(results, evalCase.Name.Replace('/', '_'));
    if (prompt is not null)
    {
        await File.WriteAllTextAsync(file + ".prompt.md", prompt.Combined);
    }

    // No model: checked right away, also in a dry run.
    if (!kind.UsesModel)
    {
        var answer = kind.Read(evalCase, "");
        var failed = Checks.Run(evalCase.Expect, answer);
        await File.WriteAllTextAsync(file + ".output.md", string.Join("\n", answer.Relevant ?? []));
        rows.Add(new Row(evalCase.Name, "nessun modello", failed.Count == 0 ? "OK" : "FALLITO", failed, TimeSpan.Zero));
        continue;
    }

    var (backend, model) = Model(kind, modelOption, settings);
    if (localOnly && backend == "claude")
    {
        rows.Add(new Row(evalCase.Name, $"{backend} {model}", "saltato", [], TimeSpan.Zero));
        continue;
    }

    if (dryRun)
    {
        rows.Add(new Row(evalCase.Name, $"{backend} {model}", "pronto", [], TimeSpan.Zero));
        continue;
    }

    Console.Write($"… {evalCase.Name} ({backend} {model}) ");
    var watch = Stopwatch.StartNew();
    string text;
    try
    {
        if (backend == "claude")
        {
            var result = await claude.RunAsync(prompt!.Combined, claudeFolder, model, timeout: TimeSpan.FromMinutes(5));
            if (!result.Success)
            {
                throw new InvalidOperationException(result.Text);
            }

            text = result.Text;
        }
        else
        {
            var messages = new List<LlmMessage>();
            if (prompt!.System is { } system)
            {
                messages.Add(LlmMessage.System(system));
            }

            messages.Add(LlmMessage.User(prompt.User));
            text = await ollama.CompleteAsync(messages, model: model);
        }
    }
    catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException or TaskCanceledException)
    {
        watch.Stop();
        Console.WriteLine("errore");
        rows.Add(new Row(evalCase.Name, $"{backend} {model}", "ERRORE", [ex.Message.ReplaceLineEndings(" ")], watch.Elapsed));
        continue;
    }

    watch.Stop();
    await File.WriteAllTextAsync(file + ".output.md", text);
    var failures = Checks.Run(evalCase.Expect, kind.Read(evalCase, text));
    Console.WriteLine(failures.Count == 0 ? "ok" : "fallito");
    rows.Add(new Row(evalCase.Name, $"{backend} {model}", failures.Count == 0 ? "OK" : "FALLITO", failures, watch.Elapsed));
}

try
{
    Directory.Delete(claudeFolder, recursive: true);
}
catch (IOException)
{
}

// The table: on screen and in the results folder, so two runs can be compared (also their outputs, file by file).
var table = new StringBuilder()
    .AppendLine($"# Prompt · {stamp}")
    .AppendLine()
    .AppendLine("| Caso | Modello | Esito | Tempo | Costo | Controlli falliti |")
    .AppendLine("|---|---|---|---|---|---|");
foreach (var row in rows)
{
    table.AppendLine(CultureInfo.InvariantCulture,
        $"| {row.Name} | {row.Model} | {row.Outcome} | {(row.Time > TimeSpan.Zero ? $"{row.Time.TotalSeconds:0.0}s" : "")} | — | {string.Join("<br>", row.Failed).Replace("|", "\\|")} |");
}

var invalid = rows.Count(r => r.Outcome == "NON VALIDO");
var failedRows = rows.Count(r => r.Outcome is "FALLITO" or "ERRORE");
var passed = rows.Count(r => r.Outcome == "OK");
table.AppendLine().AppendLine($"{rows.Count} casi · {passed} ok · {failedRows} falliti · {invalid} non validi"
                               + (dryRun ? $" · {rows.Count(r => r.Outcome == "pronto")} pronti (dry run: nessun modello chiamato)" : "")
                               + (localOnly ? $" · {rows.Count(r => r.Outcome == "saltato")} saltati (Claude)" : ""));
var changes = dryRun ? [] : ChangesSince(Path.Combine(project, "results"), stamp, rows);
if (changes.Count > 0)
{
    table.AppendLine().AppendLine("Rispetto al giro prima:").AppendLine(string.Join(Environment.NewLine, changes.Select(c => "- " + c)));
}

await File.WriteAllTextAsync(Path.Combine(results, "risultati.md"), table.ToString());

Console.WriteLine();
foreach (var row in rows)
{
    Console.WriteLine($"{row.Outcome,-10} {row.Name,-42} {row.Model,-22} {(row.Time > TimeSpan.Zero ? row.Time.TotalSeconds.ToString("0.0s", CultureInfo.InvariantCulture) : ""),6}");
    foreach (var failure in row.Failed)
    {
        Console.WriteLine($"           - {failure}");
    }
}

Console.WriteLine();
Console.WriteLine(table.ToString().Split('\n').Last(l => l.StartsWith($"{rows.Count} casi", StringComparison.Ordinal)));
foreach (var change in changes)
{
    Console.WriteLine("  " + change);
}

Console.WriteLine($"Prompt e risposte in {results}");
return invalid > 0 || failedRows > 0 ? 1 : 0;

// What changed since the last real run (not dry): a case that passed and now fails is a prompt that got worse.
static List<string> ChangesSince(string resultsRoot, string current, IReadOnlyList<Row> rows)
{
    var previous = Directory.Exists(resultsRoot)
        ? Directory.EnumerateDirectories(resultsRoot).Select(Path.GetFileName).OfType<string>()
            .Where(n => n != current && !n.EndsWith("-dry", StringComparison.Ordinal)).Order(StringComparer.Ordinal).LastOrDefault()
        : null;
    var file = previous is null ? null : Path.Combine(resultsRoot, previous, "risultati.md");
    if (file is null || !File.Exists(file))
    {
        return [];
    }

    var before = File.ReadLines(file)
        .Select(l => l.Split('|'))
        .Where(p => p.Length > 4 && p[1].Trim() is { Length: > 0 } n && n != "Caso" && !n.StartsWith("---", StringComparison.Ordinal))
        .ToDictionary(p => p[1].Trim(), p => p[3].Trim());
    return rows.Where(r => r.Outcome is "OK" or "FALLITO" or "ERRORE" && before.TryGetValue(r.Name, out var was) && was != r.Outcome && was is "OK" or "FALLITO" or "ERRORE")
        .Select(r => $"{r.Name}: {before[r.Name]} → {r.Outcome}{(r.Outcome == "OK" ? "" : "  ⚠")}")
        .ToList();
}

// Which model answers: the kind's own by default ("haiku" → Claude, "local" → the configured Ollama model), or --model
// for every case (a Claude alias or "claude-…" → Claude; anything else → that Ollama model).
static (string Backend, string Model) Model(Kind kind, string? option, BuddySettings settings)
{
    var wanted = option ?? kind.DefaultModel!;
    if (wanted == "local")
    {
        return ("ollama", settings.Ollama.Model);
    }

    return wanted is "haiku" or "sonnet" or "opus" || wanted.StartsWith("claude", StringComparison.OrdinalIgnoreCase)
        ? ("claude", wanted)
        : ("ollama", wanted);
}

// The app's own settings: the defaults next to the App, then the user's (<data>/appsettings.json), as the app reads them.
static BuddySettings LoadSettings(string project)
{
    var repo = FindUp(project, "Buddy.sln");
    var builder = new ConfigurationBuilder();
    if (repo is not null)
    {
        builder.AddJsonFile(Path.Combine(repo, "src", "Buddy.App", "appsettings.json"), optional: true);
    }

    builder.AddJsonFile(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Buddy", "appsettings.json"), optional: true);
    var settings = new BuddySettings();
    builder.Build().GetSection(BuddySettings.SectionName).Bind(settings);
    return settings;
}

static string? FindUp(string start, string file)
{
    for (var dir = new DirectoryInfo(start); dir is not null; dir = dir.Parent)
    {
        if (File.Exists(Path.Combine(dir.FullName, file)))
        {
            return dir.FullName;
        }
    }

    return null;
}

internal sealed record Row(string Name, string Model, string Outcome, IReadOnlyList<string> Failed, TimeSpan Time);
