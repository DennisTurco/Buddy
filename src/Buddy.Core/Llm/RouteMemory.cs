using System.Text.Json;
using Microsoft.Extensions.Options;

namespace Buddy.Core.Llm;

/// <summary>A message and where it should have gone: an example of the router, built in or learned from a correction.</summary>
public sealed record RouteExample(string Text, RouteKind Kind, DateTimeOffset Time = default, bool Learned = false);

/// <summary>
/// The router's memory: example messages with their route, compared by meaning with a new one (the same embedding
/// model as the search, so no second model is loaded). A message very close to examples that all agree is routed at
/// once, in milliseconds instead of the seconds the local model takes; anything less sure is left to the model.
/// When the user corrects a route ("Non era questo", "Prova tu", "No, mandalo a Claude") the message is kept as an
/// example (one line per correction, on this PC): the same kind of message then goes the right way, and the model
/// sees the latest corrections in its prompt. Only the local/Claude choice is learned: an action needs its words
/// pulled out of the message, which rules and model do.
/// </summary>
public sealed class RouteMemory
{
    /// <summary>The closest example must be at least this similar (cosine) for a decision without the model.</summary>
    internal const double Sure = 0.86;

    /// <summary>A learned example this similar is the same message in other words: its route wins on its own.</summary>
    internal const double Same = 0.93;

    /// <summary>The examples taken into the vote.</summary>
    private const int Neighbours = 3;

    /// <summary>Built-in examples of the two routes the model hesitates between most.</summary>
    internal static readonly RouteExample[] BuiltIn =
    [
        new("chi ha assegnato il task del report reclami?", RouteKind.Local),
        new("con chi devo parlare per i permessi del database?", RouteKind.Local),
        new("cosa abbiamo deciso sulla retention dei dati?", RouteKind.Local),
        new("che significa SLA nel glossario?", RouteKind.Local),
        new("qual è la prossima cosa da fare?", RouteKind.Local),
        new("come stai oggi?", RouteKind.Local),
        new("chi si occupa del deploy?", RouteKind.Local),
        new("quando scade il rilascio?", RouteKind.Local),
        new("perché il test di login fallisce con NullReferenceException?", RouteKind.Claude),
        new("aggiungi un campo canale al form dei reclami", RouteKind.Claude),
        new("scrivi un test per il servizio degli ordini", RouteKind.Claude),
        new("rifattorizza questa classe per togliere la duplicazione", RouteKind.Claude),
        new("analizza il codice del modulo pagamenti e dimmi i rischi", RouteKind.Claude),
        new("correggi il bug del filtro per data", RouteKind.Claude),
        new("spiegami come funziona l'autenticazione nel repository", RouteKind.Claude),
        new("fai il debug della build che fallisce", RouteKind.Claude),
    ];

    private readonly Func<string, IReadOnlyList<string>, CancellationToken, Task<IReadOnlyList<float[]>>> _embed;
    private readonly IOptions<BuddySettings> _options;
    private readonly string? _file;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly List<RouteExample> _learned = [];
    private readonly Dictionary<string, float[]> _vectors = new(StringComparer.Ordinal);
    private string? _vectorsModel;

    public RouteMemory(OllamaClient ollama, IOptions<BuddySettings> options, string? file)
        : this(ollama.EmbedAsync, options, file)
    {
    }

    /// <summary>With a stand-in for the embedding model (tests).</summary>
    internal RouteMemory(Func<string, IReadOnlyList<string>, CancellationToken, Task<IReadOnlyList<float[]>>> embed, IOptions<BuddySettings> options, string? file)
    {
        _embed = embed;
        _options = options;
        _file = file;
        _learned.AddRange(Load(file));
    }

    public IReadOnlyList<RouteExample> Learned => _learned;

    private IEnumerable<RouteExample> All => BuiltIn.Concat(_learned);

    /// <summary>
    /// Local or Claude when the message is very close to examples that agree (or to a correction of the same message);
    /// null when unsure, the search by meaning is off or Ollama does not answer.
    /// </summary>
    public async Task<RouteDecision?> ClassifyAsync(string message, CancellationToken cancellationToken = default)
    {
        var normalized = Normalize(message);
        if (_learned.LastOrDefault(e => Normalize(e.Text) == normalized) is { } exact)
        {
            return Decision(exact.Kind, "l'avevi già corretto così");
        }

        var settings = _options.Value.LocalAi;
        if (!settings.SemanticSearch || string.IsNullOrWhiteSpace(settings.EmbeddingModel))
        {
            return null;
        }

        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            await EnsureAsync(settings.EmbeddingModel, timeout.Token);
            var query = (await _embed(settings.EmbeddingModel, [Prefix + message], timeout.Token)).FirstOrDefault();
            if (query is null)
            {
                return null;
            }

            var ranked = All.Where(e => _vectors.ContainsKey(e.Text))
                .Select(e => (Example: e, Score: Context.SemanticIndex.Cosine(query, _vectors[e.Text])))
                .OrderByDescending(x => x.Score)
                .Take(Neighbours)
                .ToList();
            if (ranked.Count == 0)
            {
                return null;
            }

            var best = ranked[0];
            if (best.Example.Learned && best.Score >= Same)
            {
                return Decision(best.Example.Kind, "simile a un messaggio che avevi corretto");
            }

            return best.Score >= Sure && ranked.All(r => r.Example.Kind == best.Example.Kind)
                ? Decision(best.Example.Kind, $"simile a «{Short(best.Example.Text)}»")
                : null;
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or JsonException or OperationCanceledException
                                   && !cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }

    /// <summary>Keeps a correction: <paramref name="message"/> should have gone to <paramref name="kind"/>. False when it could not be saved.</summary>
    public bool Record(string message, RouteKind kind, DateTimeOffset? time = null)
    {
        if (kind == RouteKind.Action || string.IsNullOrWhiteSpace(message))
        {
            return false;
        }

        var example = new RouteExample(message.Trim(), kind, time ?? DateTimeOffset.Now, Learned: true);
        _learned.RemoveAll(e => Normalize(e.Text) == Normalize(example.Text));
        _learned.Add(example);
        if (_file is null)
        {
            return true;
        }

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
            File.AppendAllText(_file, JsonSerializer.Serialize(new Line(example.Time, example.Text, Name(kind))) + "\n");
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>The latest corrections as lines for the model's prompt ("messaggio" -> claude); empty when none.</summary>
    public string Corrections(int max) =>
        string.Join('\n', _learned.TakeLast(max).Select(e => $"\"{Short(e.Text, 140)}\" -> {{\"tipo\":\"{Name(e.Kind)}\",\"azione\":\"\",\"testo\":\"\"}}"));

    private const string Prefix = "classification: ";

    private async Task EnsureAsync(string model, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (_vectorsModel != model)
            {
                _vectors.Clear();
                _vectorsModel = model;
            }

            var missing = All.Select(e => e.Text).Distinct().Where(t => !_vectors.ContainsKey(t)).ToList();
            if (missing.Count == 0)
            {
                return;
            }

            var vectors = await _embed(model, missing.Select(t => Prefix + t).ToList(), cancellationToken);
            for (var i = 0; i < missing.Count && i < vectors.Count; i++)
            {
                _vectors[missing[i]] = vectors[i];
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private static RouteDecision Decision(RouteKind kind, string reason) =>
        new(kind) { Source = RouteSource.Examples, Reason = reason };

    private static string Name(RouteKind kind) => kind == RouteKind.Claude ? "claude" : "locale";

    private static string Normalize(string text) =>
        string.Join(' ', text.ToLowerInvariant().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).TrimEnd('?', '.', '!');

    private static string Short(string text, int max = 50) => text.Length > max ? text[..(max - 1)] + "…" : text;

    private sealed record Line(DateTimeOffset Time, string Text, string Kind);

    private static IEnumerable<RouteExample> Load(string? file)
    {
        if (file is null || !File.Exists(file))
        {
            return [];
        }

        var examples = new List<RouteExample>();
        try
        {
            foreach (var row in File.ReadLines(file))
            {
                try
                {
                    if (JsonSerializer.Deserialize<Line>(row) is { Text.Length: > 0 } line)
                    {
                        examples.RemoveAll(e => Normalize(e.Text) == Normalize(line.Text));
                        examples.Add(new RouteExample(line.Text, line.Kind == "claude" ? RouteKind.Claude : RouteKind.Local, line.Time, Learned: true));
                    }
                }
                catch (JsonException)
                {
                    // a broken line (written while the PC shut down) is skipped
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }

        // The newest 200 are plenty for the vote, and keep the first embedding quick.
        return examples.TakeLast(200);
    }
}
