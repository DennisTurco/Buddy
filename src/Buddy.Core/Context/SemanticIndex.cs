using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Buddy.Core.Llm;
using Buddy.Core.Vault;
using Microsoft.Extensions.Options;

namespace Buddy.Core.Context;

/// <summary>
/// A piece of a note (or of a saved conversation) found for a question, with its relevance (higher is better). Its
/// <see cref="Kind"/> says where it comes from, <see cref="Link"/> opens it and <see cref="Key"/> names the source for
/// the 👍 / 👎 votes.
/// </summary>
public sealed record SemanticHit(string RelativePath, string Heading, string Text, double Score)
{
    public SearchSourceKind Kind { get; init; } = SearchSourceKind.Vault;

    /// <summary>What opens it: an Obsidian link, or "buddy:riapri/ID" for a conversation; null when unknown.</summary>
    public string? Link { get; init; }

    /// <summary>The source's name as shown ("Decisioni", "comune · …", "conversazione del 3 dic · …").</summary>
    public string? SourceTitle { get; init; }

    public string Title => SourceTitle ?? Path.GetFileNameWithoutExtension(RelativePath);

    public string Key => SearchSources.Key(Kind, RelativePath);
}

/// <summary>
/// The search behind /cerca and the local model's context: by words (<see cref="KeywordRanker"/>: ids, names, exact
/// terms) and by meaning (an Ollama embedding model: the same thing in other words), the two rankings fused (Reciprocal
/// Rank Fusion), then nudged by how recent the note is, by the task in progress and by the 👍 / 👎 given to it.
/// It reads the vault, the shared notes, the journal and the saved conversations, each cut at its headings (long
/// sections in ~1000-character pieces). Vectors are cached on disk by the piece's text, so after the first time only
/// the pieces that changed are computed again. Without Ollama or the model the search by words still answers.
/// Nothing leaves the PC.
/// </summary>
public sealed class SemanticIndex
{
    private const int MaxChunkChars = 1000;
    private const int MinChunkChars = 40;
    private const int Batch = 32;

    /// <summary>The constant of Reciprocal Rank Fusion: a piece's share is 1 / (60 + its rank) in each list.</summary>
    internal const int FusionK = 60;

    /// <summary>A piece found only by meaning must be at least this close (cosine); one also found by words needs nothing more.</summary>
    internal const double MeaningFloor = 0.4;

    /// <summary>The pieces of each ranking taken into the fusion.</summary>
    private const int Candidates = 50;

    private readonly VaultIndex _vault;
    private readonly IOptions<BuddySettings> _options;
    private readonly Func<string, IReadOnlyList<string>, CancellationToken, Task<IReadOnlyList<float[]>>> _embed;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private Dictionary<string, float[]>? _vectors;
    private string? _vectorsModel;

    public SemanticIndex(VaultIndex vault, OllamaClient ollama, IOptions<BuddySettings> options)
        : this(vault, options, ollama.EmbedAsync)
    {
    }

    /// <summary>With a stand-in for the embedding model (tests).</summary>
    internal SemanticIndex(VaultIndex vault, IOptions<BuddySettings> options,
        Func<string, IReadOnlyList<string>, CancellationToken, Task<IReadOnlyList<float[]>>> embed)
    {
        _vault = vault;
        _options = options;
        _embed = embed;
    }

    /// <summary>Where the vectors are kept between runs; null keeps them in memory only.</summary>
    public string? CacheFile { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Buddy", "embeddings.json");

    /// <summary>The saved conversations' folder (&lt;data&gt;/conversations), set by the app; null: conversations are not searched.</summary>
    public string? ConversationsFolder { get; set; }

    /// <summary>The 👍 / 👎 on the sources, set by the app; null: no votes.</summary>
    public SourceFeedback? Feedback { get; set; }

    /// <summary>The time the recency and the votes are measured from (tests set it).</summary>
    internal Func<DateTimeOffset> Now { get; set; } = () => DateTimeOffset.Now;

    /// <summary>True once the vectors of every piece are there: searching then costs one embedding.</summary>
    public bool IsReady { get; private set; }

    private LocalAiSettings Settings => _options.Value.LocalAi;

    /// <summary>Computes what is missing, so the first search is quick (called in the background at startup).</summary>
    public async Task WarmUpAsync(CancellationToken cancellationToken = default)
    {
        if (!Settings.SemanticSearch)
        {
            return;
        }

        try
        {
            await EnsureAsync(Chunks(), cancellationToken);
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or JsonException or IOException or OperationCanceledException)
        {
            // Ollama off or the embedding model not pulled: the search by words still works.
        }
    }

    /// <summary>
    /// The pieces that best answer <paramref name="query"/>, best first. With <paramref name="onlyIfReady"/> no vector
    /// is computed for the notes (an answer must not wait for the first indexing): until the index is ready only the
    /// search by words answers. <paramref name="taskId"/>, the task in progress, brings up the pieces about it.
    /// </summary>
    public async Task<IReadOnlyList<SemanticHit>> SearchAsync(string query, int max = 5, bool onlyIfReady = false,
        CancellationToken cancellationToken = default, string? taskId = null)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return [];
        }

        var chunks = Chunks();
        if (chunks.Count == 0)
        {
            return [];
        }

        var words = KeywordRanker.Rank(chunks.Select(c => ($"{c.Title} {c.Heading}", c.Text)).ToList(), query).Take(Candidates).ToList();
        var meaning = Settings.SemanticSearch && (!onlyIfReady || IsReady)
            ? await MeaningAsync(chunks, query, cancellationToken)
            : [];
        return Fuse(chunks, words, meaning, max, taskId);
    }

    /// <summary>The pieces closest in meaning, best first; none when Ollama or the model is not there.</summary>
    private async Task<List<(int Index, double Score)>> MeaningAsync(List<Chunk> chunks, string query, CancellationToken cancellationToken)
    {
        try
        {
            await EnsureAsync(chunks, cancellationToken);
            var queryVector = (await _embed(Settings.EmbeddingModel, ["search_query: " + query], cancellationToken)).FirstOrDefault();
            if (queryVector is null || _vectors is null)
            {
                return [];
            }

            return chunks
                .Select((c, i) => (Index: i, Score: _vectors.TryGetValue(c.Hash, out var v) ? Cosine(queryVector, v) : 0))
                .Where(x => x.Score > 0)
                .OrderByDescending(x => x.Score)
                .Take(Candidates)
                .ToList();
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or JsonException or IOException
                                       || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            return []; // Ollama off or the embedding model not pulled: the words alone answer
        }
    }

    /// <summary>
    /// The two rankings as one (Reciprocal Rank Fusion), a piece found only by meaning kept when close enough
    /// (<see cref="MeaningFloor"/>), then each score nudged: up to +20% for a note written in the last weeks, +30% when
    /// it is about the task in progress, ±30% for the votes.
    /// </summary>
    private List<SemanticHit> Fuse(List<Chunk> chunks, List<(int Index, double Score)> words, List<(int Index, double Score)> meaning,
        int max, string? taskId)
    {
        var byWords = words.Select((w, rank) => (w.Index, rank)).ToDictionary(x => x.Index, x => x.rank + 1);
        var byMeaning = meaning.Select((m, rank) => (m.Index, m.Score, rank)).ToDictionary(x => x.Index, x => (Rank: x.rank + 1, x.Score));

        var now = Now();
        var votes = Feedback?.Factors(now) ?? new Dictionary<string, double>();
        var fused = new Dictionary<int, double>();
        foreach (var (index, rank) in byWords)
        {
            fused[index] = 1.0 / (FusionK + rank);
        }

        foreach (var (index, (rank, cosine)) in byMeaning)
        {
            if (byWords.ContainsKey(index) || cosine >= MeaningFloor)
            {
                fused[index] = fused.GetValueOrDefault(index) + 1.0 / (FusionK + rank);
            }
        }

        var ranked = fused
            .Select(f => (Chunk: chunks[f.Key], Score: f.Value * Boost(chunks[f.Key], now, taskId, votes)))
            .OrderByDescending(x => x.Score)
            .DistinctBy(x => x.Chunk.Hash)
            .ToList();
        return Diverse(ranked, max)
            .Select(x => new SemanticHit(x.Chunk.Path, x.Chunk.Heading, x.Chunk.Text, x.Score)
            {
                Kind = x.Chunk.Kind,
                Link = x.Chunk.Link,
                SourceTitle = x.Chunk.Title,
            })
            .ToList();
    }

    /// <summary>Most pieces of one note among the results: the others leave room for other notes.</summary>
    internal const int MaxPerNote = 2;

    /// <summary>Pieces at least this close (cosine) say the same thing: only the best of them is kept.</summary>
    internal const double NearDuplicate = 0.95;

    /// <summary>
    /// The best <paramref name="max"/> pieces, but varied (a simple form of Maximal Marginal Relevance): at most
    /// <see cref="MaxPerNote"/> from one note, and no piece that repeats one already taken (the same text copied in two
    /// notes, a conversation that quotes a note). Skipped pieces come back only when nothing else is left.
    /// </summary>
    private List<(Chunk Chunk, double Score)> Diverse(List<(Chunk Chunk, double Score)> ranked, int max)
    {
        var taken = new List<(Chunk Chunk, double Score)>();
        var skipped = new List<(Chunk Chunk, double Score)>();
        foreach (var candidate in ranked)
        {
            if (taken.Count >= max)
            {
                break;
            }

            var sameNote = taken.Count(t => t.Chunk.Kind == candidate.Chunk.Kind && t.Chunk.Path == candidate.Chunk.Path);
            var repeats = _vectors is { } vectors && vectors.TryGetValue(candidate.Chunk.Hash, out var v)
                && taken.Any(t => vectors.TryGetValue(t.Chunk.Hash, out var w) && Cosine(v, w) >= NearDuplicate);
            if (sameNote >= MaxPerNote || repeats)
            {
                skipped.Add(candidate);
                continue;
            }

            taken.Add(candidate);
        }

        return [.. taken, .. skipped.Take(max - taken.Count)];
    }

    /// <summary>How much a piece's score is nudged: recency, the task in progress, the votes on its note.</summary>
    internal static double Boost(SearchSourceKind kind, string path, string text, DateTimeOffset lastWrite, DateTimeOffset now, string? taskId,
        IReadOnlyDictionary<string, double> votes)
    {
        var age = Math.Max(0, (now - lastWrite).TotalDays);
        var boost = 1 + (0.2 * Math.Exp(-age / 30));
        if (!string.IsNullOrWhiteSpace(taskId)
            && (text.Contains(taskId, StringComparison.OrdinalIgnoreCase) || path.Contains(taskId, StringComparison.OrdinalIgnoreCase)))
        {
            boost *= 1.3;
        }

        return boost * votes.GetValueOrDefault(SearchSources.Key(kind, path), 1.0);
    }

    private static double Boost(Chunk chunk, DateTimeOffset now, string? taskId, IReadOnlyDictionary<string, double> votes) =>
        Boost(chunk.Kind, chunk.Path, chunk.Text, chunk.LastWrite, now, taskId, votes);

    private sealed record Chunk(SearchSourceKind Kind, string Path, string Title, string Heading, string Text, string Hash,
        DateTimeOffset LastWrite, string? Link);

    /// <summary>Everything searched: the vault, the shared notes, the journal (when not inside the vault) and the conversations.</summary>
    private List<SearchDocument> Documents()
    {
        var settings = _options.Value;
        var documents = new List<SearchDocument>();
        if (_vault.IsAvailable)
        {
            foreach (var note in _vault.Notes)
            {
                var full = Path.Combine(settings.ProjectPath, note.RelativePath);
                DateTimeOffset written;
                try
                {
                    written = new DateTimeOffset(File.GetLastWriteTimeUtc(full), TimeSpan.Zero);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
                {
                    written = DateTimeOffset.MinValue;
                }

                documents.Add(new SearchDocument(SearchSourceKind.Vault, note.RelativePath, note.Title, note.Content, written, Links.Obsidian(full)));
            }
        }

        documents.AddRange(SearchSources.Notes(SearchSourceKind.Shared, settings.SharedNotesPath, settings.ProjectPath));
        documents.AddRange(SearchSources.Notes(SearchSourceKind.Journal, settings.Mentor.JournalPath, settings.ProjectPath));
        documents.AddRange(SearchSources.Conversations(ConversationsFolder));
        return documents;
    }

    /// <summary>The texts cut at their headings, long sections in pieces at paragraph ends.</summary>
    private List<Chunk> Chunks()
    {
        var chunks = new List<Chunk>();
        foreach (var document in Documents())
        {
            var heading = document.Title;
            var section = new StringBuilder();
            var body = document.Kind == SearchSourceKind.Conversation ? document.Content : ProjectBoard.Body(document.Content);
            foreach (var line in body.ReplaceLineEndings("\n").Split('\n'))
            {
                if (line.StartsWith('#') && document.Kind != SearchSourceKind.Conversation)
                {
                    Flush(document, heading, section, chunks);
                    heading = line.TrimStart('#', ' ').Trim();
                    continue;
                }

                if (section.Length > MaxChunkChars && line.Trim().Length == 0)
                {
                    Flush(document, heading, section, chunks);
                }

                section.AppendLine(line);
            }

            Flush(document, heading, section, chunks);
        }

        return chunks;
    }

    private static void Flush(SearchDocument document, string heading, StringBuilder section, List<Chunk> chunks)
    {
        var text = section.ToString().Trim();
        section.Clear();
        for (var start = 0; start < text.Length; start += MaxChunkChars * 2)
        {
            var piece = text.Substring(start, Math.Min(MaxChunkChars * 2, text.Length - start));
            if (piece.Length >= MinChunkChars)
            {
                // The vault's pieces keep the key they always had, so the vectors already cached stay valid.
                var origin = document.Kind == SearchSourceKind.Vault ? document.Path : document.Key;
                var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{origin}\n{heading}\n{piece}")))[..24];
                chunks.Add(new Chunk(document.Kind, document.Path, SearchSources.Label(document.Kind, document.Title), heading, piece, hash,
                    document.LastWrite, document.Link));
            }
        }
    }

    /// <summary>The vectors of every piece, computing only the missing ones (and saving them).</summary>
    private async Task EnsureAsync(List<Chunk> chunks, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var model = Settings.EmbeddingModel;
            if (_vectors is null || _vectorsModel != model)
            {
                _vectors = Load(model);
                _vectorsModel = model;
            }

            var missing = chunks.Where(c => !_vectors.ContainsKey(c.Hash)).DistinctBy(c => c.Hash).ToList();
            for (var i = 0; i < missing.Count; i += Batch)
            {
                var batch = missing.Skip(i).Take(Batch).ToList();
                var vectors = await _embed(model, batch.Select(c => $"search_document: {DocumentTitle(c)} › {c.Heading}\n{c.Text}").ToList(), cancellationToken);
                if (vectors.Count != batch.Count)
                {
                    return;
                }

                for (var j = 0; j < batch.Count; j++)
                {
                    _vectors[batch[j].Hash] = vectors[j];
                }
            }

            // Pieces no longer in the notes are dropped, so the cache does not grow forever.
            var alive = chunks.Select(c => c.Hash).ToHashSet();
            var dropped = _vectors.Keys.Where(k => !alive.Contains(k)).ToList();
            dropped.ForEach(k => _vectors.Remove(k));
            if (missing.Count > 0 || dropped.Count > 0)
            {
                Save(model);
            }

            IsReady = true;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>The note's name as the embedding reads it (the vault's as it always was, the others with their label).</summary>
    private static string DocumentTitle(Chunk chunk) =>
        chunk.Kind == SearchSourceKind.Vault ? Path.GetFileNameWithoutExtension(chunk.Path) : chunk.Title;

    private sealed record CacheFileData(string Model, Dictionary<string, string> Vectors);

    private Dictionary<string, float[]> Load(string model)
    {
        try
        {
            if (CacheFile is not null && File.Exists(CacheFile)
                && JsonSerializer.Deserialize<CacheFileData>(File.ReadAllText(CacheFile)) is { } data && data.Model == model)
            {
                return data.Vectors.ToDictionary(kv => kv.Key, kv => FromBase64(kv.Value));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or FormatException)
        {
            // A broken cache is computed again.
        }

        return [];
    }

    private void Save(string model)
    {
        if (CacheFile is null || _vectors is null)
        {
            return;
        }

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(CacheFile)!);
            var data = new CacheFileData(model, _vectors.ToDictionary(kv => kv.Key, kv => ToBase64(kv.Value)));
            File.WriteAllText(CacheFile + ".tmp", JsonSerializer.Serialize(data));
            File.Move(CacheFile + ".tmp", CacheFile, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The cache is a convenience: next time the vectors are computed again.
        }
    }

    private static string ToBase64(float[] vector)
    {
        var bytes = new byte[vector.Length * sizeof(float)];
        Buffer.BlockCopy(vector, 0, bytes, 0, bytes.Length);
        return Convert.ToBase64String(bytes);
    }

    private static float[] FromBase64(string text)
    {
        var bytes = Convert.FromBase64String(text);
        var vector = new float[bytes.Length / sizeof(float)];
        Buffer.BlockCopy(bytes, 0, vector, 0, bytes.Length);
        return vector;
    }

    internal static double Cosine(float[] a, float[] b)
    {
        if (a.Length != b.Length || a.Length == 0)
        {
            return 0;
        }

        double dot = 0, na = 0, nb = 0;
        for (var i = 0; i < a.Length; i++)
        {
            dot += a[i] * b[i];
            na += a[i] * a[i];
            nb += b[i] * b[i];
        }

        return na == 0 || nb == 0 ? 0 : dot / Math.Sqrt(na * nb);
    }
}
