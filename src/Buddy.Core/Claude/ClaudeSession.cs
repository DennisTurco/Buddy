using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Options;

namespace Buddy.Core.Claude;

/// <summary>
/// One live Claude Code conversation, driven through the CLI in headless streaming mode:
/// user messages go in on stdin and events come out on stdout, both as JSON lines.
/// Permission prompts use the CLI's stdio control protocol (--permission-prompt-tool stdio):
/// the CLI sends a "can_use_tool" control_request and waits for our control_response.
/// </summary>
public sealed class ClaudeSession : IAsyncDisposable
{
    private readonly BuddySettings _settings;
    private readonly Func<PermissionRequest, Task<PermissionDecision>> _askPermission;
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private Process? _process;
    private bool _streamedTextSinceLastMessage;
    private int _requestCounter;
    private TokenMeter? _meter;

    public ClaudeSession(IOptions<BuddySettings> options, Func<PermissionRequest, Task<PermissionDecision>> askPermission)
    {
        _settings = options.Value;
        _askPermission = askPermission;
    }

    public event Action<ClaudeEvent>? EventReceived;

    public string? SessionId { get; private set; }

    /// <summary>The model this process runs with, instead of the configured one (automatic choice per message).</summary>
    public string? ModelOverride { get; init; }

    /// <summary>
    /// What the project remembers from past conversations (decisions, context, open points: <see cref="Vault.Memory.Digest"/>),
    /// appended to the system prompt so a new session does not ask again what was already settled.
    /// </summary>
    public string? ProjectMemory { get; init; }

    public bool IsRunning => _process is { HasExited: false };

    public void Start(string? resumeSessionId = null)
    {
        if (IsRunning)
        {
            return;
        }

        var claude = _settings.Claude;
        var startInfo = new ProcessStartInfo(ClaudeExecutable.Resolve(claude.Executable))
        {
            WorkingDirectory = string.IsNullOrWhiteSpace(claude.WorkingDirectory) ? _settings.ProjectPath : claude.WorkingDirectory,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            UseShellExecute = false,
            CreateNoWindow = true,
        };

        foreach (var arg in BuildArguments(resumeSessionId ?? SessionId))
        {
            startInfo.ArgumentList.Add(arg);
        }

        RemoveInheritedHostVariables(startInfo.Environment);

        _process = Process.Start(startInfo) ?? throw new InvalidOperationException("Impossibile avviare Claude Code.");
        _ = Task.Run(() => ReadStdoutAsync(_process));
        _ = Task.Run(() => ReadStderrAsync(_process));
    }

    public Task SendAsync(string text, IReadOnlyList<Chat.AttachedImage>? images = null)
    {
        _streamedTextSinceLastMessage = false;
        _meter ??= NewMeter();

        // Plain string content for text only; a content-block array when images are attached.
        JsonNode content = text;
        if (images is { Count: > 0 })
        {
            var blocks = new JsonArray { new JsonObject { ["type"] = "text", ["text"] = text } };
            foreach (var image in images)
            {
                blocks.Add(new JsonObject
                {
                    ["type"] = "image",
                    ["source"] = new JsonObject { ["type"] = "base64", ["media_type"] = image.MediaType, ["data"] = image.Base64 },
                });
            }

            content = blocks;
        }

        var message = new JsonObject
        {
            ["type"] = "user",
            ["message"] = new JsonObject { ["role"] = "user", ["content"] = content },
            ["parent_tool_use_id"] = null,
        };
        return WriteLineAsync(message);
    }

    /// <summary>Asks the CLI to stop the current turn (same as pressing Esc in the terminal).</summary>
    public Task InterruptAsync() => WriteLineAsync(new JsonObject
    {
        ["type"] = "control_request",
        ["request_id"] = $"buddy_{Interlocked.Increment(ref _requestCounter)}",
        ["request"] = new JsonObject { ["subtype"] = "interrupt" },
    });

    /// <summary>
    /// When the buddy is itself started from a Claude Code session (e.g. the desktop app or a terminal inside it),
    /// it inherits variables that tell the CLI a host manages its auth and session. The child CLI must behave as a
    /// standalone install and use the user's own login, so those variables are dropped.
    /// </summary>
    internal static void RemoveInheritedHostVariables(IDictionary<string, string?> environment)
    {
        var inherited = environment.Keys
            .Where(k => k.StartsWith("CLAUDE_CODE_", StringComparison.OrdinalIgnoreCase)
                        || k.StartsWith("CLAUDE_AGENT_SDK_", StringComparison.OrdinalIgnoreCase)
                        || k.Equals("CLAUDECODE", StringComparison.OrdinalIgnoreCase)
                        || k.Equals("CLAUDE_PID", StringComparison.OrdinalIgnoreCase))
            .ToList();

        foreach (var key in inherited)
        {
            environment.Remove(key);
        }
    }

    internal IEnumerable<string> BuildArguments(string? resumeSessionId)
    {
        var claude = _settings.Claude;
        yield return "-p";
        yield return "--input-format";
        yield return "stream-json";
        yield return "--output-format";
        yield return "stream-json";
        yield return "--verbose";
        yield return "--include-partial-messages";
        yield return "--permission-prompt-tool";
        yield return "stdio";

        // The shared notes too (the company's Persone, Glossario, Decisioni): Claude reads them like the vault.
        foreach (var dir in claude.AdditionalDirectories.Append(_settings.ProjectPath).Append(_settings.SharedNotesPath)
                     .Where(d => !string.IsNullOrWhiteSpace(d) && Directory.Exists(d)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            yield return "--add-dir";
            yield return dir;
        }

        foreach (var tool in claude.AllowedTools())
        {
            yield return "--allowedTools";
            yield return tool;
        }

        foreach (var tool in Behaviors.DeniedTools(_settings))
        {
            yield return "--disallowedTools";
            yield return tool;
        }

        var mode = Behaviors.PermissionMode(_settings);
        if (!string.IsNullOrWhiteSpace(mode) && mode != "default")
        {
            yield return "--permission-mode";
            yield return mode.Trim();
        }

        // Guided mode, preferred behaviours, your notes, the quick replies and the project's memory: one prompt (the flag
        // is taken once).
        var appended = string.Join("\n\n", new[] { Behaviors.SystemPrompt(_settings), ProjectMemory }.Where(p => !string.IsNullOrWhiteSpace(p)));
        if (appended.Length > 0)
        {
            yield return "--append-system-prompt";
            yield return appended;
        }

        var model = ModelOverride ?? claude.Model;
        if (!string.IsNullOrWhiteSpace(model))
        {
            yield return "--model";
            yield return model;
        }

        if (!string.IsNullOrWhiteSpace(resumeSessionId))
        {
            yield return "--resume";
            yield return resumeSessionId;
        }
    }

    private async Task ReadStdoutAsync(Process process)
    {
        try
        {
            while (await process.StandardOutput.ReadLineAsync() is { } line)
            {
                if (line.Length == 0 || line[0] != '{')
                {
                    continue;
                }

                try
                {
                    await HandleLineAsync(line);
                }
                catch (JsonException)
                {
                    // Not a protocol line (e.g. a warning printed by the launcher): ignore.
                }
            }
        }
        finally
        {
            string text;
            try
            {
                await process.WaitForExitAsync();
                text = $"Claude Code terminato (codice {process.ExitCode}).";
            }
            catch (InvalidOperationException)
            {
                text = "Claude Code terminato.";
            }

            Raise(new ClaudeProcessMessage(text, Exited: true));
        }
    }

    private async Task ReadStderrAsync(Process process)
    {
        while (await process.StandardError.ReadLineAsync() is { } line)
        {
            if (!string.IsNullOrWhiteSpace(line))
            {
                Raise(new ClaudeProcessMessage(line, Exited: false));
            }
        }
    }

    internal async Task HandleLineAsync(string line)
    {
        using var doc = JsonDocument.Parse(line);
        var root = doc.RootElement;
        switch (root.GetString("type"))
        {
            case "system" when root.GetString("subtype") == "init":
                SessionId = root.GetString("session_id");
                Raise(new ClaudeSessionStarted(SessionId ?? "", root.GetString("model") ?? ""));
                break;

            case "stream_event":
                HandleStreamEvent(root.GetProperty("event"), root.GetString("parent_tool_use_id"));
                break;

            case "assistant":
                HandleAssistantMessage(root.GetProperty("message"), root.GetString("parent_tool_use_id"));
                break;

            case "user":
                CountToolResults(root);
                break;

            case "result":
                SessionId = root.GetString("session_id") ?? SessionId;
                var meter = _meter ?? NewMeter();
                _meter = null;
                if (meter.Calls == 0 && root.TryGetProperty("usage", out var total) && total.ValueKind == JsonValueKind.Object)
                {
                    // No per-call usage streamed: the whole turn as one call.
                    meter.CallStarted(null, Tokens(total, "input_tokens"), Tokens(total, "cache_creation_input_tokens"),
                        Tokens(total, "cache_read_input_tokens"), Tokens(total, "output_tokens"));
                }

                Raise(new ClaudeTurnCompleted(
                    root.TryGetProperty("is_error", out var isError) && isError.GetBoolean(),
                    root.GetString("result"),
                    root.TryGetProperty("total_cost_usd", out var cost) && cost.ValueKind == JsonValueKind.Number ? cost.GetDecimal() : null,
                    SessionId) { Tokens = meter.Calls > 0 ? meter : null });
                break;

            case "rate_limit_event" when root.TryGetProperty("rate_limit_info", out var info) && ClaudeRateLimit.Parse(info) is { } limit:
                Raise(new ClaudeRateLimitChanged(limit));
                break;

            case "control_request":
                // Not awaited: the user may take a while to answer, and stdout must keep being read meanwhile.
                _ = HandleControlRequestAsync(root.GetString("request_id")!, root.GetProperty("request").Clone());
                break;
        }

        await Task.CompletedTask;
    }

    private TokenMeter NewMeter() =>
        new(_settings.ProjectPath, string.IsNullOrWhiteSpace(_settings.Claude.WorkingDirectory) ? _settings.ProjectPath : _settings.Claude.WorkingDirectory);

    private static long Tokens(JsonElement usage, string name) =>
        usage.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number ? value.GetInt64() : 0;

    /// <summary>Tool results sent back to Claude: their size splits the next call's new tokens among the tools.</summary>
    private void CountToolResults(JsonElement root)
    {
        if (!root.TryGetProperty("message", out var message) || !message.TryGetProperty("content", out var content) || content.ValueKind != JsonValueKind.Array)
        {
            return;
        }

        foreach (var block in content.EnumerateArray().Where(b => b.GetString("type") == "tool_result"))
        {
            var chars = 0;
            if (block.TryGetProperty("content", out var result))
            {
                chars = result.ValueKind switch
                {
                    JsonValueKind.String => result.GetString()!.Length,
                    JsonValueKind.Array => result.EnumerateArray().Sum(p => p.GetString("text")?.Length ?? (p.GetString("type") == "image" ? 6000 : 0)),
                    _ => 0,
                };
            }

            _meter?.ToolResult(block.GetString("tool_use_id"), chars);
        }
    }

    private void HandleStreamEvent(JsonElement evt, string? parentToolUseId = null)
    {
        switch (evt.GetString("type"))
        {
            case "message_start" when evt.TryGetProperty("message", out var started) && started.TryGetProperty("usage", out var usage):
                (_meter ??= NewMeter()).CallStarted(parentToolUseId, Tokens(usage, "input_tokens"), Tokens(usage, "cache_creation_input_tokens"),
                    Tokens(usage, "cache_read_input_tokens"), Tokens(usage, "output_tokens"));
                return;
            case "message_delta" when evt.TryGetProperty("usage", out var outputUsage) && outputUsage.TryGetProperty("output_tokens", out _):
                _meter?.CallOutput(parentToolUseId, Tokens(outputUsage, "output_tokens"));
                return;
        }

        if (evt.GetString("type") == "content_block_delta"
            && evt.TryGetProperty("delta", out var delta)
            && delta.GetString("type") == "text_delta"
            && delta.GetString("text") is { Length: > 0 } text)
        {
            _streamedTextSinceLastMessage = true;
            Raise(new ClaudeTextDelta(text));
        }
    }

    private void HandleAssistantMessage(JsonElement message, string? parentToolUseId = null)
    {
        if (!message.TryGetProperty("content", out var content) || content.ValueKind != JsonValueKind.Array)
        {
            return;
        }

        foreach (var block in content.EnumerateArray())
        {
            switch (block.GetString("type"))
            {
                // Text normally arrives as deltas; full blocks are only used when nothing was streamed
                // (e.g. synthetic error messages from the CLI).
                case "text" when !_streamedTextSinceLastMessage:
                    Raise(new ClaudeTextDelta(block.GetString("text") ?? ""));
                    break;
                case "tool_use":
                    var name = block.GetString("name") ?? "?";
                    _meter?.ToolUsed(parentToolUseId, block.GetString("id"), name, block.TryGetProperty("input", out var input) ? input : default);
                    Raise(new ClaudeToolUse(name, ToolSummary.Describe(name, block.GetProperty("input"))));
                    break;
            }
        }

        _streamedTextSinceLastMessage = false;
    }

    private async Task HandleControlRequestAsync(string requestId, JsonElement request)
    {
        if (request.GetString("subtype") != "can_use_tool")
        {
            await WriteControlErrorAsync(requestId, $"Richiesta non supportata dal buddy: {request.GetString("subtype")}");
            return;
        }

        var input = request.TryGetProperty("input", out var i) ? i : default;
        PermissionDecision decision;
        try
        {
            decision = await _askPermission(new PermissionRequest(requestId, request.GetString("tool_name") ?? "?", input));
        }
        catch (Exception ex)
        {
            decision = PermissionDecision.Denied($"Errore nel buddy: {ex.Message}");
        }

        JsonObject response = decision.Allow
            ? new JsonObject
            {
                ["behavior"] = "allow",
                ["updatedInput"] = decision.UpdatedInput?.DeepClone() ?? JsonNode.Parse(input.ValueKind == JsonValueKind.Undefined ? "{}" : input.GetRawText()),
            }
            : new JsonObject { ["behavior"] = "deny", ["message"] = decision.Message ?? "Rifiutato." };

        await WriteLineAsync(new JsonObject
        {
            ["type"] = "control_response",
            ["response"] = new JsonObject
            {
                ["subtype"] = "success",
                ["request_id"] = requestId,
                ["response"] = response,
            },
        });
    }

    private Task WriteControlErrorAsync(string requestId, string error) => WriteLineAsync(new JsonObject
    {
        ["type"] = "control_response",
        ["response"] = new JsonObject { ["subtype"] = "error", ["request_id"] = requestId, ["error"] = error },
    });

    private async Task WriteLineAsync(JsonNode node)
    {
        var process = _process ?? throw new InvalidOperationException("Sessione Claude non avviata.");
        await _writeLock.WaitAsync();
        try
        {
            await process.StandardInput.WriteLineAsync(node.ToJsonString());
            await process.StandardInput.FlushAsync();
        }
        finally
        {
            _writeLock.Release();
        }
    }

    private void Raise(ClaudeEvent evt) => EventReceived?.Invoke(evt);

    /// <summary>Ends the CLI process. <see cref="SessionId"/> is kept so a new process can resume the conversation.</summary>
    public async Task StopAsync()
    {
        if (_process is not { } process)
        {
            return;
        }

        _process = null;
        try
        {
            process.StandardInput.Close();
            using var grace = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            await process.WaitForExitAsync(grace.Token);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException)
        {
            // Already exited.
        }
        finally
        {
            process.Dispose();
        }
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync();
        _writeLock.Dispose();
    }
}

internal static class JsonElementExtensions
{
    public static string? GetString(this JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object
        && element.TryGetProperty(property, out var value)
        && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
}
