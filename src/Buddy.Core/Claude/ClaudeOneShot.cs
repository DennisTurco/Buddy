using System.Diagnostics;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Buddy.Core.Claude;

/// <summary>
/// A single non-interactive Claude Code call (claude -p), separate from the chat session: used by the mentor
/// to write the journal and to prepare pills, questions and the weekly retrospective.
/// Edits are allowed only inside <paramref name="workingDirectory"/> (the CLI denies anything outside it when
/// no one can answer a permission prompt).
/// </summary>
public sealed class ClaudeOneShot(IOptions<BuddySettings> options, ILogger<ClaudeOneShot>? logger = null, ClaudeUsage? usage = null)
{
    private readonly ILogger _log = logger ?? NullLogger<ClaudeOneShot>.Instance;

    public async Task<OneShotResult> RunAsync(
        string prompt,
        string workingDirectory,
        string? model,
        IEnumerable<string>? readOnlyDirectories = null,
        CancellationToken cancellationToken = default,
        TimeSpan? timeout = null,
        string feature = "mentore")
    {
        var settings = options.Value;
        if (!Directory.Exists(workingDirectory))
        {
            return new OneShotResult(false, $"Cartella non trovata: {workingDirectory}");
        }

        var startInfo = new ProcessStartInfo(ClaudeExecutable.Resolve(settings.Claude.Executable))
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8,
            UseShellExecute = false,
            CreateNoWindow = true,
        };

        // Read anywhere it was given access to; write only under the working directory; anything else that would
        // need a permission prompt is denied automatically (--permission-prompts none).
        // The write rule uses an absolute path: "./**" is resolved against the shell's current directory, so after
        // a "cd" into one of the --add-dir folders every write to the journal was denied. Edit rules also cover Write.
        // Bash is removed outright: it can never be approved here, and when Claude tried it first (e.g. "cat >>" on the
        // journal) the denial told it not to retry, so it gave up instead of falling back to Edit/Write.
        foreach (var arg in new[]
                 {
                     "-p", "--output-format", "json", "--permission-prompts", "none",
                     "--allowedTools", "Read", "--allowedTools", "Glob", "--allowedTools", "Grep",
                     "--allowedTools", $"Edit({AbsoluteRulePath(workingDirectory)}/**)",
                     "--disallowedTools", "Bash",
                 })
        {
            startInfo.ArgumentList.Add(arg);
        }

        foreach (var dir in readOnlyDirectories?.Where(Directory.Exists) ?? [])
        {
            startInfo.ArgumentList.Add("--add-dir");
            startInfo.ArgumentList.Add(dir);
        }

        if (!string.IsNullOrWhiteSpace(model))
        {
            startInfo.ArgumentList.Add("--model");
            startInfo.ArgumentList.Add(model);
        }

        ClaudeSession.RemoveInheritedHostVariables(startInfo.Environment);

        try
        {
            using var process = Process.Start(startInfo) ?? throw new InvalidOperationException("Claude Code non si avvia.");

            // The prompt goes through stdin: no quoting problems and no command-line length limit.
            await process.StandardInput.WriteAsync(prompt);
            process.StandardInput.Close();

            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            limit.CancelAfter(timeout ?? TimeSpan.FromMinutes(5)); // long jobs (a call's transcript) pass more
            var output = process.StandardOutput.ReadToEndAsync(limit.Token);
            var error = process.StandardError.ReadToEndAsync(limit.Token);
            await process.WaitForExitAsync(limit.Token);

            var (text, cost, isError) = ParseOutput((await output).Trim());
            if (cost is { } spent)
            {
                usage?.AddBackground(spent, feature);
            }

            if (process.ExitCode == 0 && !isError && !ClaudeAuth.IsAuthError(text))
            {
                _log.LogInformation("claude -p ok in {Folder} ({Chars} caratteri)", workingDirectory, text.Length);
                return new OneShotResult(true, text);
            }

            var stderr = (await error).Trim();
            _log.LogWarning("claude -p fallito (exit {Code}) in {Folder}: {Error}", process.ExitCode, workingDirectory, stderr.Length > 0 ? stderr : text);
            return new OneShotResult(false, ClaudeAuth.IsAuthError(text) ? ClaudeAuth.LoginHint : stderr.Length > 0 ? stderr : text);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or OperationCanceledException or InvalidOperationException or IOException)
        {
            _log.LogError(ex, "claude -p non eseguito in {Folder}", workingDirectory);
            return new OneShotResult(false, ClaudeExecutable.Describe(ex, settings.Claude.Executable));
        }
    }

    /// <summary>
    /// The answer and its cost from the CLI's JSON result ({"result": …, "total_cost_usd": …}). Output that is not that
    /// JSON (an older CLI, an error printed as text) is taken as the answer itself, with no cost.
    /// </summary>
    internal static (string Text, decimal? Cost, bool IsError) ParseOutput(string output)
    {
        if (!output.StartsWith('{'))
        {
            return (output, null, false);
        }

        try
        {
            using var json = System.Text.Json.JsonDocument.Parse(output);
            var root = json.RootElement;
            if (root.ValueKind != System.Text.Json.JsonValueKind.Object || !root.TryGetProperty("result", out var result))
            {
                return (output, null, false);
            }

            decimal? cost = root.TryGetProperty("total_cost_usd", out var total) && total.TryGetDecimal(out var value) ? value : null;
            var isError = root.TryGetProperty("is_error", out var error) && error.ValueKind == System.Text.Json.JsonValueKind.True;
            return ((result.ValueKind == System.Text.Json.JsonValueKind.String ? result.GetString() ?? "" : result.ToString()).Trim(), cost, isError);
        }
        catch (System.Text.Json.JsonException)
        {
            return (output, null, false);
        }
    }

    /// <summary>
    /// A folder in Claude Code's permission-rule syntax for absolute paths: "//" + the path in POSIX form
    /// ("/home/me/x" → "//home/me/x", "C:\Users\me" → "//c/Users/me").
    /// </summary>
    internal static string AbsoluteRulePath(string directory)
    {
        var path = Path.GetFullPath(directory).TrimEnd('/', '\\').Replace('\\', '/');
        if (path.Length >= 2 && path[1] == ':')
        {
            path = "/" + char.ToLowerInvariant(path[0]) + path[2..];
        }

        return "/" + path;
    }
}

public sealed record OneShotResult(bool Success, string Text);
