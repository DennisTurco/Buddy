using System.Text.Json;

namespace Buddy.Core.Context;

/// <summary>One 👍 / 👎 on the sources of an answer: when, the question, the sources (their keys) and the vote (+1 / -1).</summary>
public sealed record SourceVote(DateTimeOffset Time, string Question, IReadOnlyList<string> Sources, int Vote);

/// <summary>
/// The 👍 / 👎 given to the sources under the answers, kept on this PC only (&lt;data&gt;/feedback.jsonl, one vote per
/// line). The search weighs them: a note that helped comes up a little more, one that did not a little less. The effect
/// is small and capped, and fades with time (a vote counts half after <see cref="HalfLifeDays"/> days), so a few votes
/// never bury a note.
/// </summary>
public sealed class SourceFeedback(string? file)
{
    public const double HalfLifeDays = 60;

    /// <summary>The most a note's votes move its rank: ±30%.</summary>
    public const double MaxEffect = 0.3;

    /// <summary>How much one fresh vote moves it: 10%.</summary>
    public const double PerVote = 0.1;

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false };

    private readonly Lock _gate = new();
    private (DateTime Stamp, List<SourceVote> Votes)? _cache;

    public string? File { get; } = file;

    /// <summary>Writes a vote; false when there is nowhere to write it (no file, or it cannot be written).</summary>
    public bool Record(string question, IEnumerable<string> sources, int vote, DateTimeOffset? time = null)
    {
        var keys = sources.Where(s => s.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (File is null || keys.Count == 0 || vote == 0)
        {
            return false;
        }

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(File)!);
            var line = JsonSerializer.Serialize(new SourceVote(time ?? DateTimeOffset.Now, question.Trim(), keys, Math.Sign(vote)), Json);
            System.IO.File.AppendAllText(File, line + "\n");
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Every vote written, oldest first; a broken line is skipped.</summary>
    public IReadOnlyList<SourceVote> Votes()
    {
        if (File is null || !System.IO.File.Exists(File))
        {
            return [];
        }

        lock (_gate)
        {
            try
            {
                var stamp = System.IO.File.GetLastWriteTimeUtc(File);
                if (_cache is { } cache && cache.Stamp == stamp)
                {
                    return cache.Votes;
                }

                var votes = new List<SourceVote>();
                foreach (var line in System.IO.File.ReadLines(File).Where(l => l.Trim().Length > 0))
                {
                    try
                    {
                        if (JsonSerializer.Deserialize<SourceVote>(line, Json) is { Sources: not null } vote)
                        {
                            votes.Add(vote);
                        }
                    }
                    catch (JsonException)
                    {
                        // A line cut by a crash: the others still count.
                    }
                }

                _cache = (stamp, votes);
                return votes;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return [];
            }
        }
    }

    /// <summary>
    /// How much each source's votes move it, as a factor around 1 (e.g. 1.2 after two recent 👍), within
    /// 1 ± <see cref="MaxEffect"/>. Sources without votes are not in the map.
    /// </summary>
    public IReadOnlyDictionary<string, double> Factors(DateTimeOffset now) => Factors(Votes(), now);

    internal static Dictionary<string, double> Factors(IEnumerable<SourceVote> votes, DateTimeOffset now)
    {
        var sums = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        foreach (var vote in votes)
        {
            var age = Math.Max(0, (now - vote.Time).TotalDays);
            var weight = vote.Vote * Math.Pow(0.5, age / HalfLifeDays);
            foreach (var source in vote.Sources)
            {
                sums[source] = sums.GetValueOrDefault(source) + weight;
            }
        }

        return sums.ToDictionary(s => s.Key, s => 1 + Math.Clamp(s.Value * PerVote, -MaxEffect, MaxEffect), StringComparer.OrdinalIgnoreCase);
    }
}
