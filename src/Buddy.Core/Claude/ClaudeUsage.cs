using System.Globalization;
using System.Text.Json;

namespace Buddy.Core.Claude;

/// <summary>
/// How much Claude has been used: the cost of today's turns (what the CLI reports; with a Pro/Max plan it is the
/// equivalent API price, not money spent) and the plan limits the CLI reports in its "rate_limit_event" messages
/// (5-hour and weekly windows: status, share used when given, reset time). Today's total survives a restart.
/// </summary>
public sealed class ClaudeUsage(TimeProvider clock)
{
    private static readonly CultureInfo Italian = CultureInfo.GetCultureInfo("it-IT");
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private readonly Lock _gate = new();
    private readonly Dictionary<string, ClaudeRateLimit> _limits = new(StringComparer.OrdinalIgnoreCase);
    private string? _path;

    public ClaudeUsage() : this(TimeProvider.System)
    {
    }

    /// <summary>Raised after a Claude turn was counted, before <see cref="Changed"/>.</summary>
    public event Action? TurnAdded;

    /// <summary>Raised after every change, on the thread that made it.</summary>
    public event Action? Changed;

    public DateOnly Day { get; private set; }

    /// <summary>When the plan limits were last read from the usage endpoint (kept across restarts).</summary>
    public DateTimeOffset? LimitsReadAt { get; private set; }

    /// <summary>Why the plan limits could not be read just now (no login, too many requests…), or null.</summary>
    public string? LimitsProblem { get; private set; }

    /// <summary>The limits were read from the endpoint now: kept, with the time, for the next start.</summary>
    public void LimitsRead(DateTimeOffset at)
    {
        LimitsReadAt = at;
        LimitsProblem = null;
        Save();
        Changed?.Invoke();
    }

    public void SetLimitsProblem(string? problem)
    {
        if (problem == LimitsProblem)
        {
            return;
        }

        LimitsProblem = problem;
        Changed?.Invoke();
    }

    public decimal TodayCost { get; private set; }

    public int TodayTurns { get; private set; }

    public IReadOnlyList<ClaudeRateLimit> Limits
    {
        get
        {
            lock (_gate)
            {
                return _limits.Values.OrderBy(l => l.Type).ToList();
            }
        }
    }

    /// <summary>Where today's total is kept (a small JSON file); loads it if it is today's.</summary>
    public void PersistTo(string path)
    {
        _path = path;
        try
        {
            var saved = File.Exists(path) ? JsonSerializer.Deserialize<Saved>(File.ReadAllText(path)) : null;

            // The averages per model are kept across days; the totals only for today.
            foreach (var (model, stat) in saved?.Models ?? [])
            {
                _models[model] = stat;
            }

            foreach (var (day, stat) in saved?.Days ?? [])
            {
                _days[day] = stat;
            }

            // The last limits read survive a restart, but not a window that has already reset.
            var now = clock.GetUtcNow();
            foreach (var limit in saved?.Limits ?? [])
            {
                if (limit.ResetsAt is not { } reset || reset > now)
                {
                    _limits[limit.Type] = new ClaudeRateLimit(limit.Type, limit.Status, limit.Utilization, limit.ResetsAt) { Model = limit.Model };
                }
            }

            LimitsReadAt = _limits.Count > 0 ? saved?.LimitsReadAt : null;
            _requests.AddRange(saved?.Requests ?? []);
            foreach (var (month, stats) in saved?.Features ?? [])
            {
                _features[month] = new Dictionary<string, ModelStat>(stats, StringComparer.OrdinalIgnoreCase);
            }

            if (saved is not null && saved.Day == Today)
            {
                Day = saved.Day;
                TodayCost = saved.Cost;
                TodayTurns = saved.Turns;
                _days.TryAdd(Day, new ModelStat(TodayTurns, TodayCost)); // a file from before the history was kept
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            // A damaged file only loses today's total.
        }
    }

    public void AddTurn(decimal cost, string? model = null, RequestRecord? request = null)
    {
        lock (_gate)
        {
            if (request is not null)
            {
                _requests.Add(request);
                if (_requests.Count > KeptRequests)
                {
                    _requests.RemoveRange(0, _requests.Count - KeptRequests);
                }
            }

            var key = ModelKey(model);
            var stat = _models.GetValueOrDefault(key) ?? new ModelStat(0, 0);
            _models[key] = new ModelStat(stat.Turns + 1, stat.Cost + Math.Max(0, cost));
            var today = _days.GetValueOrDefault(Today) ?? new ModelStat(0, 0);
            _days[Today] = new ModelStat(today.Turns + 1, today.Cost + Math.Max(0, cost));

            if (Day != Today)
            {
                Day = Today;
                TodayCost = 0;
                TodayTurns = 0;
            }

            TodayCost += Math.Max(0, cost);
            TodayTurns++;
            AddToFeature(FeatureOf(request?.Request), cost);
        }

        Save();
        TurnAdded?.Invoke();
        Changed?.Invoke();
    }

    /// <summary>
    /// A one-off call (claude -p: the mentor, a call's transcript, the ideas…): counted in today's spending and under
    /// <paramref name="feature"/>, not as a chat turn (the per-turn averages stay the chat's own).
    /// </summary>
    public void AddBackground(decimal cost, string feature)
    {
        lock (_gate)
        {
            var today = _days.GetValueOrDefault(Today) ?? new ModelStat(0, 0);
            _days[Today] = today with { Cost = today.Cost + Math.Max(0, cost) };
            if (Day != Today)
            {
                Day = Today;
                TodayCost = 0;
                TodayTurns = 0;
            }

            TodayCost += Math.Max(0, cost);
            AddToFeature(feature, cost);
        }

        Save();
        Changed?.Invoke();
    }

    /// <summary>How many months of spending per feature are kept.</summary>
    public const int KeptMonths = 6;

    /// <summary>Month («2026-12») → feature («/lavora», «chat», «mentore»…) → turns and cost.</summary>
    private readonly Dictionary<string, Dictionary<string, ModelStat>> _features = [];

    /// <summary>Spending per feature in the month of <paramref name="day"/>, most expensive first.</summary>
    public IReadOnlyList<(string Feature, ModelStat Stat)> FeaturesIn(DateOnly day)
    {
        lock (_gate)
        {
            return _features.TryGetValue(day.ToString("yyyy-MM", CultureInfo.InvariantCulture), out var month)
                ? month.Select(f => (f.Key, f.Value)).OrderByDescending(f => f.Value.Cost).ToList()
                : [];
        }
    }

    /// <summary>The feature a chat request belongs to: its command («/lavora NUSR-1» → «/lavora»), else «chat».</summary>
    public static string FeatureOf(string? request)
    {
        var text = request?.TrimStart() ?? "";
        return text.StartsWith('/') && text.Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries) is [var command, ..] && command.Length > 1
            ? command.ToLowerInvariant()
            : "chat";
    }

    private void AddToFeature(string feature, decimal cost)
    {
        var month = Today.ToString("yyyy-MM", CultureInfo.InvariantCulture);
        if (!_features.TryGetValue(month, out var stats))
        {
            _features[month] = stats = new Dictionary<string, ModelStat>(StringComparer.OrdinalIgnoreCase);
        }

        var stat = stats.GetValueOrDefault(feature) ?? new ModelStat(0, 0);
        stats[feature] = new ModelStat(stat.Turns + 1, stat.Cost + Math.Max(0, cost));
    }

    public void Update(ClaudeRateLimit limit)
    {
        lock (_gate)
        {
            // The CLI's rate_limit_event often has no share used: keep the one read from the usage endpoint.
            if (limit.Utilization is null && _limits.TryGetValue(limit.Type, out var known) && known.Utilization is not null
                && (limit.ResetsAt is null || known.ResetsAt is null || Math.Abs((limit.ResetsAt.Value - known.ResetsAt.Value).TotalMinutes) < 5))
            {
                limit = limit with { Utilization = known.Utilization, ResetsAt = limit.ResetsAt ?? known.ResetsAt, Model = known.Model };
            }

            _limits[limit.Type] = limit;
        }

        Changed?.Invoke();
    }

    /// <summary>One line for a status bar, e.g. "Oggi 0,39 $ · 5 ore 42%".</summary>
    public string ShortText()
    {
        var text = $"Oggi {(Day == Today ? TodayCost : 0).ToString("0.00", Italian)} $";
        if (Limits.FirstOrDefault(l => l.Type == "five_hour") is { } five)
        {
            text += $" · 5 ore {five.ShortStatus}";
        }

        return text;
    }

    /// <summary>The full picture as markdown, for the chat (/uso) and tooltips.</summary>
    public string Describe()
    {
        var today = Day == Today;
        var lines = new List<string>
        {
            $"**Oggi**: {(today ? TodayCost : 0).ToString("0.00", Italian)} $ in {(today ? TodayTurns : 0)} turni con Claude "
            + "(con un piano Pro/Max è il prezzo equivalente delle API, non una spesa).",
        };

        var now = clock.GetLocalNow();
        var split = SplitSince(new DateTimeOffset(now.Date, now.Offset));
        if (today && split.Tokens > 0)
        {
            lines.Add("Dove sono andati oggi: " + string.Join(" · ", Enum.GetValues<TokenUse>()
                .Select(u => $"{TokenSplit.Label(u).ToLowerInvariant()} {split[u].Cost.ToString("0.00", Italian)} $ ({TokenText(split[u].Tokens)} token)")) + ".");
        }

        var limits = Limits;
        if (limits.Count == 0)
        {
            lines.Add("Limiti del piano: ancora nessuna informazione da Claude Code (arriva con le risposte).");
        }

        foreach (var limit in limits)
        {
            lines.Add($"**{limit.Label}**: {limit.LongStatus}");
        }

        if (LimitsProblem is { } problem)
        {
            lines.Add($"⚠ {problem}" + (limits.Count > 0 && LimitsReadAt is { } read ? $" (dati delle {read.ToLocalTime():H:mm})" : ""));
        }

        if (FeaturesIn(Today) is { Count: > 0 } features)
        {
            var shown = features.Take(8).Select(f => $"{f.Feature} {f.Stat.Cost.ToString("0.00", Italian)} $ ({f.Stat.Turns})");
            lines.Add($"**Questo mese per funzione**: {string.Join(" · ", shown)}"
                      + (features.Count > 8 ? $" e altre {features.Count - 8}" : "")
                      + ". Mentore, trascrizioni e idee sono chiamate a parte (claude -p).");
        }

        return string.Join("\n", lines);
    }

    /// <summary>"12,3k", "1,2M" or "850".</summary>
    public static string TokenText(long tokens) => tokens switch
    {
        >= 1_000_000 => (tokens / 1_000_000m).ToString("0.0", Italian) + "M",
        >= 1_000 => (tokens / 1_000m).ToString("0.#", Italian) + "k",
        _ => tokens.ToString(Italian),
    };

    private DateOnly Today => DateOnly.FromDateTime(clock.GetLocalNow().DateTime);

    private void Save()
    {
        if (_path is null)
        {
            return;
        }

        try
        {
            List<SavedLimit> limits;
            List<RequestRecord> requests;
            Dictionary<string, Dictionary<string, ModelStat>> features;
            lock (_gate)
            {
                limits = _limits.Values.Select(l => new SavedLimit(l.Type, l.Status, l.Utilization, l.ResetsAt, l.Model)).ToList();
                requests = [.. _requests];
                features = _features.OrderByDescending(m => m.Key).Take(KeptMonths)
                    .ToDictionary(m => m.Key, m => new Dictionary<string, ModelStat>(m.Value, StringComparer.OrdinalIgnoreCase));
            }

            Vault.VaultWriter.WriteAtomic(_path, JsonSerializer.Serialize(new Saved(Day, TodayCost, TodayTurns, new Dictionary<string, ModelStat>(_models),
                new Dictionary<DateOnly, ModelStat>(_days.Where(d => d.Key.DayNumber >= Today.DayNumber - KeptDays)), limits, LimitsReadAt, requests, features), Json));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private sealed record Saved(DateOnly Day, decimal Cost, int Turns, Dictionary<string, ModelStat>? Models = null,
        Dictionary<DateOnly, ModelStat>? Days = null, List<SavedLimit>? Limits = null, DateTimeOffset? LimitsReadAt = null,
        List<RequestRecord>? Requests = null, Dictionary<string, Dictionary<string, ModelStat>>? Features = null);

    private sealed record SavedLimit(string Type, string Status, double? Utilization, DateTimeOffset? ResetsAt, string? Model);

    /// <summary>How many requests are kept, one by one, for the Costi page.</summary>
    public const int KeptRequests = 500;

    private readonly List<RequestRecord> _requests = [];

    /// <summary>The last <see cref="KeptRequests"/> requests to Claude, oldest first.</summary>
    public IReadOnlyList<RequestRecord> Requests
    {
        get
        {
            lock (_gate)
            {
                return [.. _requests];
            }
        }
    }

    /// <summary>The split of the requests made from <paramref name="since"/> on.</summary>
    public TokenSplit SplitSince(DateTimeOffset since)
    {
        lock (_gate)
        {
            return _requests.Where(r => r.At >= since).Aggregate(TokenSplit.Empty, (sum, r) => sum.Plus(r.Split));
        }
    }

    /// <summary>How many days of spending are kept for the Costi and Settimana pages.</summary>
    public const int KeptDays = 120;

    private readonly Dictionary<DateOnly, ModelStat> _days = [];

    /// <summary>Spending per day (cost, turns), the last <see cref="KeptDays"/> days.</summary>
    public IReadOnlyDictionary<DateOnly, ModelStat> Days
    {
        get
        {
            lock (_gate)
            {
                return new Dictionary<DateOnly, ModelStat>(_days);
            }
        }
    }

    /// <summary>Turns and cost per model ("opus", "predefinito"…), since the buddy started counting.</summary>
    public IReadOnlyDictionary<string, ModelStat> Models
    {
        get
        {
            lock (_gate)
            {
                return new Dictionary<string, ModelStat>(_models, StringComparer.OrdinalIgnoreCase);
            }
        }
    }

    public sealed record ModelStat(int Turns, decimal Cost);

    private readonly Dictionary<string, ModelStat> _models = new(StringComparer.OrdinalIgnoreCase);

    private static string ModelKey(string? model) => string.IsNullOrWhiteSpace(model) ? "predefinito" : model.Trim().ToLowerInvariant();

    /// <summary>Average cost of one turn with <paramref name="model"/>, from your own turns; null until there are 3.</summary>
    public decimal? AverageTurnCost(string? model)
    {
        lock (_gate)
        {
            return _models.GetValueOrDefault(ModelKey(model)) is { Turns: >= 3 } stat ? stat.Cost / stat.Turns : null;
        }
    }

    /// <summary>"~0,15 $ a turno" for the model, or "" when there is no estimate yet.</summary>
    public string AverageText(string? model) =>
        AverageTurnCost(model) is { } average ? $"~{average.ToString("0.00", Italian)} $ a turno" : "";
}

/// <summary>
/// One request to Claude, as it was tracked: when, what you asked (shortened), the model, the turn's cost and time,
/// the API calls it took, the raw token counts and their split by <see cref="TokenUse"/>.
/// </summary>
public sealed record RequestRecord(
    DateTimeOffset At,
    string Request,
    string Model,
    decimal Cost,
    double Seconds,
    int Calls,
    long InputTokens,
    long CacheWriteTokens,
    long CacheReadTokens,
    long OutputTokens,
    TokenSplit Split)
{
    /// <summary>The request text kept: one line, at most 160 characters.</summary>
    public static string Shorten(string request)
    {
        var line = string.Join(' ', request.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return line.Length > 160 ? line[..160] + "…" : line;
    }

    public long TotalTokens => InputTokens + CacheWriteTokens + CacheReadTokens + OutputTokens;

    /// <summary>"contesto 40% · task 35% · vault ↓15% ↑10%", the cost shares; "" when nothing was split.</summary>
    public string ShortSplit()
    {
        var total = Split.Cost > 0 ? Split.Cost : Split.Tokens;
        if (total <= 0)
        {
            return "";
        }

        string Pct(TokenShare share) => $"{Math.Round((Split.Cost > 0 ? share.Cost : share.Tokens) / total * 100):0}%";
        var text = $"contesto {Pct(Split.Context)} · task {Pct(Split.Task)}";
        if (Split.VaultRead.Tokens + Split.VaultWrite.Tokens > 0)
        {
            text += $" · vault ↓{Pct(Split.VaultRead)} ↑{Pct(Split.VaultWrite)}";
        }

        return text;
    }
}

/// <summary>
/// One plan limit from Claude Code: <paramref name="Type"/> "five_hour", "seven_day", "seven_day_opus"…,
/// <paramref name="Status"/> "allowed", "allowed_warning" or "rejected", <paramref name="Utilization"/> 0–1 when given.
/// </summary>
public sealed record ClaudeRateLimit(string Type, string Status, double? Utilization, DateTimeOffset? ResetsAt)
{
    private static readonly CultureInfo Italian = CultureInfo.GetCultureInfo("it-IT");

    /// <summary>The model a weekly limit applies to ("Opus", "Fable"…), when the usage endpoint names it.</summary>
    public string? Model { get; init; }

    /// <summary>Same words as Claude Code's usage panel ("5-hour limit", "Weekly · all models").</summary>
    public string Label => Type switch
    {
        "five_hour" => "Limite 5 ore",
        "seven_day" => "Settimana · tutti i modelli",
        _ when Model is { } model => $"Settimana · {model}",
        "seven_day_opus" => "Settimana · Opus",
        "seven_day_sonnet" => "Settimana · Sonnet",
        _ when Type.StartsWith("seven_day_", StringComparison.Ordinal) => "Settimana · " + Capitalize(Type["seven_day_".Length..]),
        _ => Type.Replace('_', ' '),
    };

    /// <summary>"Si azzera alle 17:00" (today) or "Si azzera mar 2:00", like Claude Code's "Resets at 5:00 PM".</summary>
    public string ResetText => ResetsAt is { } reset
        ? reset.ToLocalTime().Date == DateTime.Today
            ? $"Si azzera alle {reset.ToLocalTime():H:mm}"
            : $"Si azzera {reset.ToLocalTime().ToString("ddd H:mm", Italian)}"
        : "";

    /// <summary>"42%" when the share is known, otherwise the short state.</summary>
    public string PercentText => Utilization is { } u ? $"{Math.Round(u * 100):0}%" : ShortStatus;

    private static string Capitalize(string text) => text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];

    public bool IsWarning => Status.Contains("warning", StringComparison.OrdinalIgnoreCase);

    public bool IsBlocked => Status.Equals("rejected", StringComparison.OrdinalIgnoreCase);

    public string ShortStatus => IsBlocked ? "esaurita" : Utilization is { } u ? $"{u * 100:0}%" : IsWarning ? "quasi al limite" : "ok";

    public string LongStatus
    {
        get
        {
            var state = IsBlocked ? "limite raggiunto" : Utilization is { } u ? $"usato {u * 100:0}%" : IsWarning ? "vicino al limite" : "nei limiti";
            return ResetsAt is { } reset ? $"{state} · si azzera {Reset(reset)}" : state;
        }
    }

    private static string Reset(DateTimeOffset when)
    {
        var local = when.ToLocalTime();
        return local.Date == DateTime.Today
            ? $"alle {local:HH:mm}"
            : local.ToString("ddd d MMM 'alle' HH:mm", Italian);
    }

    /// <summary>Reads the CLI's "rate_limit_info" object; null when it carries no usable type.</summary>
    public static ClaudeRateLimit? Parse(JsonElement info)
    {
        string? Text(params string[] names) =>
            names.Select(n => info.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null).FirstOrDefault(v => v is not null);

        double? Number(params string[] names) =>
            names.Select(n => info.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : (double?)null).FirstOrDefault(v => v is not null);

        var type = Text("rateLimitType", "rate_limit_type", "type");
        if (string.IsNullOrWhiteSpace(type))
        {
            return null;
        }

        var utilization = Number("utilization", "used_percentage", "usedPercentage");
        if (utilization > 1)
        {
            utilization /= 100; // some versions report a percentage
        }

        var reset = Number("resetsAt", "resets_at");
        return new ClaudeRateLimit(
            type,
            Text("status") ?? "allowed",
            utilization,
            reset is { } seconds ? DateTimeOffset.FromUnixTimeSeconds((long)(seconds > 1e11 ? seconds / 1000 : seconds)) : null);
    }
}
