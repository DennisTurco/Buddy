using System.ComponentModel;
using System.Diagnostics;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Serialization;
using Buddy.Core.Vault;

namespace Buddy.Core;

/// <summary>How a check went: <see cref="Error"/> stops a feature, <see cref="Warning"/> is risky or degraded, <see cref="Info"/> optional.</summary>
public enum HealthLevel
{
    Ok,
    Info,
    Warning,
    Error,
}

/// <summary>One line of /salute: what was checked, how it went and, when not ok, how to fix it.</summary>
public sealed record HealthItem(string Name, HealthLevel Level, string Detail, string Fix = "");

/// <summary>
/// The startup check: Ollama and its model, the Claude CLI, the vault, the repository, the journal, Whisper and the
/// optional tools, and where the private notes are. So a missing piece is said once with how to fix it, instead of
/// showing up as an error at the first question.
/// </summary>
public static class HealthCheck
{
    public static async Task<IReadOnlyList<HealthItem>> RunAsync(BuddySettings settings, string? repoRoot, string whisperModel,
        HttpClient? http = null, CancellationToken cancellationToken = default)
    {
        var items = new List<HealthItem>
        {
            Directory.Exists(settings.ProjectPath)
                ? new("Vault del progetto", HealthLevel.Ok, settings.ProjectPath)
                : new("Vault del progetto", HealthLevel.Error,
                    string.IsNullOrWhiteSpace(settings.ProjectPath) ? "non impostato" : $"non trovato: {settings.ProjectPath}",
                    "Impostazioni → Progetto: scegli la cartella del progetto nel vault Obsidian."),
        };

        items.Add(string.IsNullOrWhiteSpace(repoRoot)
            ? new("Repository", HealthLevel.Warning, "non impostato", "Impostazioni → Claude: la cartella in cui lavora Claude.")
            : !Directory.Exists(repoRoot)
                ? new("Repository", HealthLevel.Error, $"non trovato: {repoRoot}", "Impostazioni → Claude: controlla la cartella.")
                : !Directory.Exists(Path.Combine(repoRoot, ".git")) && !File.Exists(Path.Combine(repoRoot, ".git"))
                    ? new("Repository", HealthLevel.Warning, $"{repoRoot} non è un repository git", "Commit, branch e PR non funzionano senza git.")
                    : new("Repository", HealthLevel.Ok, repoRoot));

        var claude = Claude.ClaudeExecutable.Resolve(settings.Claude.Executable);
        var version = await RunAsync(claude, "--version", cancellationToken);
        if (version is null)
        {
            items.Add(new("Claude Code", HealthLevel.Error, $"«{settings.Claude.Executable}» non risponde",
                "Installa Claude Code e fai /login in un terminale, o indica il percorso in Impostazioni → Claude."));
        }
        else
        {
            // --version answers without a login too: ask the CLI whether someone is logged in.
            var login = await new Claude.ClaudeAuth(Microsoft.Extensions.Options.Options.Create(settings)).CheckAsync(cancellationToken);
            items.Add(login switch
            {
                Claude.ClaudeLoginState.LoggedIn => new("Claude Code", HealthLevel.Ok, $"{version}, loggato"),
                Claude.ClaudeLoginState.LoggedOut => new("Claude Code", HealthLevel.Error, $"{version}, ma non loggato",
                    "Apri un terminale, lancia `claude` e poi `/login`."),
                _ => new("Claude Code", HealthLevel.Info, $"{version}; login non verificabile (versione vecchia senza `claude auth status`?)",
                    "Aggiorna Claude Code."),
            });
        }

        items.Add(await OllamaAsync(settings.Ollama, http, cancellationToken));

        if (settings.Mentor.Enabled)
        {
            items.Add(string.IsNullOrWhiteSpace(settings.Mentor.JournalPath)
                ? new("Cartella del diario", HealthLevel.Warning, "non impostata: il mentore non può ricordare le tue risposte",
                    "Impostazioni → Mentore: una cartella tua (es. Personale/Buddy nel vault).")
                : new("Cartella del diario", HealthLevel.Ok, settings.Mentor.JournalPath));
        }

        if (settings.Voice.Enabled)
        {
            items.Add(File.Exists(whisperModel)
                ? new("Dettatura (Whisper)", HealthLevel.Ok, Path.GetFileName(whisperModel))
                : new("Dettatura (Whisper)", HealthLevel.Info, $"modello non trovato: {whisperModel}",
                    "Scarica ggml-small.bin da huggingface.co/ggerganov/whisper.cpp e mettilo lì, o spegni la voce."));
        }

        items.Add(await RunAsync("pdftotext", "-v", cancellationToken) is not null
            ? new("pdftotext", HealthLevel.Ok, "i PDF allegati arrivano anche al modello locale")
            : new("pdftotext", HealthLevel.Info, "non installato: il modello locale non legge i PDF (Claude sì)",
                OperatingSystem.IsWindows() ? "Installa poppler." : "sudo apt install poppler-utils"));

        items.Add(await RunAsync("gh", "--version", cancellationToken) is not null
            ? new("GitHub CLI", HealthLevel.Ok, "pagina PR disponibile")
            : new("GitHub CLI", HealthLevel.Info, "gh non installato: la pagina PR resta vuota", "Installa gh e fai gh auth login."));

        foreach (var warning in PrivateNotes.Warnings(settings, repoRoot))
        {
            items.Add(new("Note private", HealthLevel.Warning, warning));
        }

        return items;
    }

    /// <summary>The Whisper model in use: the configured file, or &lt;data&gt;/models/ggml-small.bin.</summary>
    public static string DefaultWhisperModel(BuddySettings settings) =>
        !string.IsNullOrWhiteSpace(settings.Voice.ModelPath)
            ? settings.Voice.ModelPath
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Buddy", "models", "ggml-small.bin");

    /// <summary>/salute as markdown: problems first, then what works.</summary>
    public static string ToMarkdown(IReadOnlyList<HealthItem> items)
    {
        var sb = new StringBuilder("**Salute del buddy**\n\n");
        foreach (var item in items.OrderByDescending(i => i.Level))
        {
            var mark = item.Level switch
            {
                HealthLevel.Ok => "✅",
                HealthLevel.Info => "ℹ️",
                HealthLevel.Warning => "⚠️",
                _ => "❌",
            };
            sb.Append($"- {mark} **{item.Name}**: {item.Detail}");
            if (item.Level != HealthLevel.Ok && item.Fix.Length > 0)
            {
                sb.Append($" — {item.Fix}");
            }

            sb.AppendLine();
        }

        return sb.ToString().TrimEnd();
    }

    /// <summary>The problems worth saying at startup (errors and warnings), as one stable key to say them once.</summary>
    public static string ProblemsKey(IReadOnlyList<HealthItem> items) =>
        string.Join("|", items.Where(i => i.Level >= HealthLevel.Warning).Select(i => $"{i.Name}:{i.Detail}"));

    private static async Task<HealthItem> OllamaAsync(OllamaSettings ollama, HttpClient? http, CancellationToken cancellationToken)
    {
        var own = http is null;
        http ??= SharedHttp.Create(TimeSpan.FromSeconds(100));
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(4));
            var tags = await http.GetFromJsonAsync<OllamaTags>(ollama.BaseUrl.TrimEnd('/') + "/api/tags", timeout.Token);
            var models = tags?.Models?.Select(m => m.Name).ToList() ?? [];
            bool Matches(string name) => name.Equals(ollama.Model, StringComparison.OrdinalIgnoreCase)
                                         || (!ollama.Model.Contains(':') && name.Equals(ollama.Model + ":latest", StringComparison.OrdinalIgnoreCase));
            return models.Any(Matches)
                ? new("Ollama", HealthLevel.Ok, $"{ollama.Model} pronto")
                : new("Ollama", HealthLevel.Error, $"il modello {ollama.Model} non è scaricato", $"ollama pull {ollama.Model}");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException or NotSupportedException)
        {
            return new("Ollama", HealthLevel.Error, $"non raggiungibile su {ollama.BaseUrl}",
                "Avvia Ollama (o installalo da ollama.com): il modello locale e il router non funzionano senza.");
        }
        finally
        {
            if (own)
            {
                http.Dispose();
            }
        }
    }

    /// <summary>The first line of <c>file argument</c>'s output, or null when it is missing or fails.</summary>
    private static async Task<string?> RunAsync(string file, string argument, CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo(file)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        start.ArgumentList.Add(argument);
        try
        {
            using var process = Process.Start(start);
            if (process is null)
            {
                return null;
            }

            var output = process.StandardOutput.ReadToEndAsync(cancellationToken);
            var error = process.StandardError.ReadToEndAsync(cancellationToken);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            try
            {
                await process.WaitForExitAsync(timeout.Token);
            }
            catch (OperationCanceledException)
            {
                process.Kill(entireProcessTree: true);
                return null;
            }

            // pdftotext -v writes its version on stderr.
            var text = (await output).Trim() is { Length: > 0 } o ? o : (await error).Trim();
            return process.ExitCode == 0 || text.Length > 0 && file == "pdftotext"
                ? text.Split('\n')[0].Trim() is { Length: > 0 } line ? line : "ok"
                : null;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException)
        {
            return null;
        }
    }

    private sealed record OllamaTags([property: JsonPropertyName("models")] List<OllamaModel>? Models);

    private sealed record OllamaModel([property: JsonPropertyName("name")] string Name);
}
