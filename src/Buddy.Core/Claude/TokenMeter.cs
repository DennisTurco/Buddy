using System.Text.Json;

namespace Buddy.Core.Claude;

/// <summary>What a turn's tokens were spent on.</summary>
public enum TokenUse
{
    /// <summary>The prompt Claude reads before doing anything: instructions, CLAUDE.md, skills, the conversation, the message.</summary>
    Context,

    /// <summary>Doing the task: code read, commands run, reasoning and the answer written.</summary>
    Task,

    /// <summary>Notes of the project vault read (Read, Grep, Glob or a command on the vault folder).</summary>
    VaultRead,

    /// <summary>Notes of the project vault written or edited.</summary>
    VaultWrite,
}

/// <summary>Tokens and their share of the turn's cost for one <see cref="TokenUse"/>.</summary>
public sealed record TokenShare(long Tokens, decimal Cost)
{
    public static TokenShare Zero { get; } = new(0, 0);

    public TokenShare Plus(TokenShare other) => new(Tokens + other.Tokens, Cost + other.Cost);
}

/// <summary>A turn's tokens split by <see cref="TokenUse"/>; the costs add up to the turn's cost.</summary>
public sealed record TokenSplit(TokenShare Context, TokenShare Task, TokenShare VaultRead, TokenShare VaultWrite)
{
    public static TokenSplit Empty { get; } = new(TokenShare.Zero, TokenShare.Zero, TokenShare.Zero, TokenShare.Zero);

    public TokenShare this[TokenUse use] => use switch
    {
        TokenUse.Context => Context,
        TokenUse.Task => Task,
        TokenUse.VaultRead => VaultRead,
        _ => VaultWrite,
    };

    public long Tokens => Context.Tokens + Task.Tokens + VaultRead.Tokens + VaultWrite.Tokens;

    public decimal Cost => Context.Cost + Task.Cost + VaultRead.Cost + VaultWrite.Cost;

    public TokenSplit Plus(TokenSplit other) =>
        new(Context.Plus(other.Context), Task.Plus(other.Task), VaultRead.Plus(other.VaultRead), VaultWrite.Plus(other.VaultWrite));

    public static string Label(TokenUse use) => use switch
    {
        TokenUse.Context => "Lettura contesto",
        TokenUse.Task => "Esecuzione task",
        TokenUse.VaultRead => "Lettura vault",
        _ => "Aggiornamento vault",
    };
}

/// <summary>
/// Counts the tokens of one Claude turn, API call by API call (the CLI's message_start / message_delta usage),
/// and splits them by what they were spent on. Every call re-reads the whole conversation so far: the first call's
/// prompt is the context; the tokens a call adds over the previous one are the previous call's tool results, split
/// among its tools by the size of each result; what Claude writes goes to the tools it called (by the size of their
/// input) or to the task. Re-read tokens are charged to whatever put them in the conversation, so a long note read
/// early costs again at every later step. Costs are spread over the turn's real cost by API price weights.
/// </summary>
public sealed class TokenMeter(string? vaultPath, string? workingDirectory)
{
    // Relative prices of the token kinds (same ratios for every Claude model).
    private const decimal FreshInput = 1m;
    private const decimal CacheWrite = 1.25m;
    private const decimal CacheRead = 0.1m;
    private const decimal Output = 5m;

    private readonly Lock _gate = new();
    private readonly List<Call> _calls = [];
    private readonly Dictionary<string, Tool> _tools = new(StringComparer.Ordinal);
    private readonly string? _vault = Normalize(vaultPath);

    /// <summary>The vault as a full path, compared with full paths of files (on Windows "/home/u/vault" becomes "C:/home/u/vault").</summary>
    private readonly string? _vaultFull = Normalize(FullPath(vaultPath));
    private readonly string? _workingDirectory = Normalize(workingDirectory);

    public int Calls
    {
        get
        {
            lock (_gate)
            {
                return _calls.Count;
            }
        }
    }

    /// <summary>Raw totals of the turn: fresh input, cache writes, cache reads, output.</summary>
    public (long Input, long CacheWrite, long CacheRead, long Output) Totals
    {
        get
        {
            lock (_gate)
            {
                return (_calls.Sum(c => c.Input), _calls.Sum(c => c.CacheWrite), _calls.Sum(c => c.CacheRead), _calls.Sum(c => c.Output));
            }
        }
    }

    /// <summary>An API call started (message_start); <paramref name="chain"/> is the subagent's tool id, null for the main one.</summary>
    public void CallStarted(string? chain, long input, long cacheWrite, long cacheRead, long output = 0)
    {
        lock (_gate)
        {
            _calls.Add(new Call(chain ?? "") { Input = input, CacheWrite = cacheWrite, CacheRead = cacheRead, Output = output });
        }
    }

    /// <summary>The output tokens of the running call so far (message_delta reports the running total).</summary>
    public void CallOutput(string? chain, long output)
    {
        lock (_gate)
        {
            if (_calls.LastOrDefault(c => c.Chain == (chain ?? "")) is { } call)
            {
                call.Output = Math.Max(call.Output, output);
            }
        }
    }

    /// <summary>Claude called a tool in the running call.</summary>
    public void ToolUsed(string? chain, string? id, string name, JsonElement input)
    {
        lock (_gate)
        {
            var tool = new Tool(Classify(name, input), input.ValueKind == JsonValueKind.Undefined ? 0 : input.GetRawText().Length);
            if (!string.IsNullOrEmpty(id))
            {
                _tools[id] = tool;
            }

            if (_calls.LastOrDefault(c => c.Chain == (chain ?? "")) is { } call)
            {
                call.Tools.Add(tool);
            }
        }
    }

    /// <summary>A tool's result came back, <paramref name="chars"/> long.</summary>
    public void ToolResult(string? id, int chars)
    {
        lock (_gate)
        {
            if (id is not null && _tools.TryGetValue(id, out var tool))
            {
                tool.ResultChars += Math.Max(1, chars);
            }
        }
    }

    /// <summary>The split of the turn, its costs spread over <paramref name="cost"/> (zero costs when unknown).</summary>
    public TokenSplit Finish(decimal? cost)
    {
        var tokens = new Dictionary<TokenUse, decimal>();
        var units = new Dictionary<TokenUse, decimal>();
        void Add(TokenUse use, decimal count, decimal price)
        {
            tokens[use] = tokens.GetValueOrDefault(use) + count;
            units[use] = units.GetValueOrDefault(use) + count * price;
        }

        lock (_gate)
        {
            foreach (var chain in _calls.GroupBy(c => c.Chain))
            {
                // What the conversation is made of so far, by use: re-read tokens are split the same way.
                var made = new Dictionary<TokenUse, decimal>();
                Call? previous = null;
                foreach (var call in chain)
                {
                    var total = call.Input + call.CacheWrite + call.CacheRead;
                    var carried = previous is null ? 0 : Math.Min(total, previous.Input + previous.CacheWrite + previous.CacheRead + previous.Output);
                    var fresh = total - carried;
                    var units0 = call.Input * FreshInput + call.CacheWrite * CacheWrite + call.CacheRead * CacheRead;

                    // Fresh tokens cost the non-cached price (or the cache read price when it was all cached).
                    var freshPrice = call.Input + call.CacheWrite > 0 ? (call.Input * FreshInput + call.CacheWrite * CacheWrite) / (call.Input + call.CacheWrite) : CacheRead;
                    var freshUnits = Math.Min(units0, fresh * freshPrice);
                    var carriedUnits = units0 - freshUnits;

                    var madeTotal = made.Values.Sum();
                    if (carried > 0 && madeTotal > 0)
                    {
                        foreach (var (use, amount) in made.ToList())
                        {
                            var share = amount / madeTotal;
                            Add(use, carried * share, carried == 0 ? 0 : carriedUnits / carried);
                        }
                    }
                    else if (carried > 0)
                    {
                        Add(TokenUse.Task, carried, carriedUnits / carried);
                    }

                    // The first prompt of the main chain is the context; a subagent's prompt is part of the task.
                    var freshSplit = previous is null
                        ? [(chain.Key.Length == 0 ? TokenUse.Context : TokenUse.Task, 1m)]
                        : SplitBy(previous.Tools, t => t.ResultChars);
                    foreach (var (use, share) in freshSplit)
                    {
                        Add(use, fresh * share, fresh == 0 ? 0 : freshUnits / fresh);
                        made[use] = made.GetValueOrDefault(use) + fresh * share;
                    }

                    foreach (var (use, share) in SplitBy(call.Tools, t => t.InputChars))
                    {
                        Add(use, call.Output * share, Output);
                        made[use] = made.GetValueOrDefault(use) + call.Output * share;
                    }

                    previous = call;
                }
            }
        }

        var allUnits = units.Values.Sum();
        TokenShare Share(TokenUse use) => new(
            (long)Math.Round(tokens.GetValueOrDefault(use)),
            cost is { } c && allUnits > 0 ? Math.Round(c * units.GetValueOrDefault(use) / allUnits, 6) : 0);
        return new TokenSplit(Share(TokenUse.Context), Share(TokenUse.Task), Share(TokenUse.VaultRead), Share(TokenUse.VaultWrite));
    }

    /// <summary>Shares by use of the tools' sizes; all to the task when there are no tools (the final answer).</summary>
    private static List<(TokenUse Use, decimal Share)> SplitBy(List<Tool> tools, Func<Tool, int> size)
    {
        var total = tools.Sum(t => (decimal)size(t));
        if (total <= 0)
        {
            // Tools without sizes (no result seen): equal shares; no tools: the task.
            return tools.Count == 0 ? [(TokenUse.Task, 1m)] : tools.GroupBy(t => t.Use).Select(g => (g.Key, (decimal)g.Count() / tools.Count)).ToList();
        }

        return tools.GroupBy(t => t.Use).Select(g => (g.Key, g.Sum(t => (decimal)size(t)) / total)).ToList();
    }

    internal TokenUse Classify(string name, JsonElement input)
    {
        string? Get(string property) =>
            input.ValueKind == JsonValueKind.Object && input.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
                ? value.GetString()
                : null;

        if (_vault is null)
        {
            return TokenUse.Task;
        }

        switch (name)
        {
            case "Write" or "Edit" or "MultiEdit" or "NotebookEdit":
                return InVault(Get("file_path") ?? Get("notebook_path")) ? TokenUse.VaultWrite : TokenUse.Task;
            case "Read" or "Glob" or "Grep" or "LS":
                return InVault(Get("file_path") ?? Get("path")) || (Get("pattern") is { } pattern && InVault(pattern)) ? TokenUse.VaultRead : TokenUse.Task;
            case "Bash" or "PowerShell":
                var command = Get("command") ?? "";
                if (!command.Replace('\\', '/').Contains(_vault, StringComparison.OrdinalIgnoreCase))
                {
                    return TokenUse.Task;
                }

                return WritesFiles(command) ? TokenUse.VaultWrite : TokenUse.VaultRead;
            default:
                return TokenUse.Task;
        }
    }

    private static bool WritesFiles(string command) =>
        command.Contains(" > ", StringComparison.Ordinal) || command.Contains(">>", StringComparison.Ordinal)
        || command.Contains("sed -i", StringComparison.Ordinal) || command.Contains("tee ", StringComparison.Ordinal)
        || command.Contains("mv ", StringComparison.Ordinal) || command.Contains("cp ", StringComparison.Ordinal)
        || command.Contains("Set-Content", StringComparison.OrdinalIgnoreCase) || command.Contains("Out-File", StringComparison.OrdinalIgnoreCase);

    private bool InVault(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || _vault is null)
        {
            return false;
        }

        var full = path.Replace('\\', '/');
        if (!Path.IsPathRooted(full) && _workingDirectory is not null)
        {
            full = _workingDirectory + "/" + full;
        }

        try
        {
            full = Normalize(Path.GetFullPath(full)) ?? full;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
        }

        var vault = _vaultFull ?? _vault;
        return full.Equals(vault, StringComparison.OrdinalIgnoreCase) || full.StartsWith(vault + "/", StringComparison.OrdinalIgnoreCase);
    }

    private static string? FullPath(string? path)
    {
        try
        {
            return string.IsNullOrWhiteSpace(path) ? null : Path.GetFullPath(path);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return path;
        }
    }

    private static string? Normalize(string? path) =>
        string.IsNullOrWhiteSpace(path) ? null : path.Replace('\\', '/').TrimEnd('/');

    private sealed class Call(string chain)
    {
        public string Chain { get; } = chain;

        public long Input { get; init; }

        public long CacheWrite { get; init; }

        public long CacheRead { get; init; }

        public long Output { get; set; }

        public List<Tool> Tools { get; } = [];
    }

    private sealed class Tool(TokenUse use, int inputChars)
    {
        public TokenUse Use { get; } = use;

        public int InputChars { get; } = inputChars;

        public int ResultChars { get; set; }
    }
}
