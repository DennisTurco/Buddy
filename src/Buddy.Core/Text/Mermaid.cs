using System.Text.RegularExpressions;

namespace Buddy.Core.Text;

/// <summary>The shape of a flowchart node, from its brackets: A[..] box, A(..) rounded, A{..} decision and so on.</summary>
public enum MermaidShape
{
    Box,
    Rounded,
    Stadium,
    Circle,
    Diamond,
    Hexagon,
    Database,
    Subroutine,
}

public enum MermaidLine
{
    Solid,
    Dotted,
    Thick,
}

public sealed record MermaidNode(string Id, string Label, MermaidShape Shape);

public sealed record MermaidEdge(string From, string To, string? Label, bool Arrow, bool BothWays, MermaidLine Line);

/// <summary>A flowchart ("graph TD", "flowchart LR"): nodes in order of appearance and the links between them.</summary>
public sealed record MermaidFlowchart(string Direction, IReadOnlyList<MermaidNode> Nodes, IReadOnlyList<MermaidEdge> Edges);

public sealed record MermaidParticipant(string Id, string Label, bool Actor);

public enum MermaidStepKind
{
    Message,
    Note,

    /// <summary>The start of a loop/alt/opt/par/critical/break block.</summary>
    BlockStart,

    /// <summary>"else" / "and" inside a block.</summary>
    BlockDivider,
    BlockEnd,
}

/// <summary>
/// One row of a sequence diagram. A message goes From → To (the same participant for a message to itself); a note
/// covers From..To; a block start/divider carries its kind ("loop", "alt", "else"...) in <see cref="Keyword"/>.
/// </summary>
public sealed record MermaidStep(
    MermaidStepKind Kind,
    string? From = null,
    string? To = null,
    string Text = "",
    bool Dashed = false,
    bool Arrow = true,
    string? Keyword = null,
    string? NoteSide = null,
    int Number = 0);

public sealed record MermaidSequence(IReadOnlyList<MermaidParticipant> Participants, IReadOnlyList<MermaidStep> Steps);

/// <summary>Where a flowchart's nodes go: the rank (row for TD, column for LR) and the place inside it.</summary>
public sealed record MermaidLayering(
    IReadOnlyList<IReadOnlyList<string>> Ranks,
    IReadOnlyList<(string From, string To, IReadOnlyList<string> Through)> Routes);

/// <summary>
/// A small reader for the Mermaid diagrams notes use most: flowcharts and sequence diagrams. Styling lines (classDef,
/// style, click...) are skipped; any other diagram type returns null, so the caller can show the code as it is.
/// </summary>
public static partial class Mermaid
{
    /// <summary>The diagram's type, its first meaningful word ("graph", "flowchart", "sequenceDiagram", "gantt"...).</summary>
    public static string? KindOf(string code) =>
        Statements(code).Select(s => s.Split(' ', 2)[0]).FirstOrDefault();

    public static object? Parse(string code) => KindOf(code) switch
    {
        "graph" or "flowchart" => ParseFlowchart(code),
        "sequenceDiagram" => ParseSequence(code),
        _ => null,
    };

    /// <summary>Lines without comments ("%% ...") and front matter, trimmed, empty ones left out.</summary>
    private static IEnumerable<string> Statements(string code)
    {
        var lines = code.Replace("\r", "").Split('\n');
        var i = 0;
        if (lines.Length > 0 && lines[0].Trim() == "---")
        {
            // Front matter (title, config) up to the closing ---.
            i = Array.FindIndex(lines, 1, l => l.Trim() == "---") + 1;
            if (i == 0)
            {
                yield break;
            }
        }

        for (; i < lines.Length; i++)
        {
            var line = lines[i].Trim();
            if (line.Length == 0 || line.StartsWith("%%", StringComparison.Ordinal))
            {
                continue;
            }

            yield return line;
        }
    }

    // ===================================================================== flowchart

    private static readonly string[] Ignored = ["classDef", "class", "style", "linkStyle", "click", "direction", "accTitle", "accDescr"];

    public static MermaidFlowchart? ParseFlowchart(string code)
    {
        var statements = Statements(code).ToList();
        if (statements.Count == 0)
        {
            return null;
        }

        var header = statements[0].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (header[0] is not ("graph" or "flowchart"))
        {
            return null;
        }

        var direction = header.Length > 1 ? header[1].TrimEnd(';').ToUpperInvariant() : "TD";
        direction = direction == "TB" ? "TD" : direction;
        if (direction is not ("TD" or "BT" or "LR" or "RL"))
        {
            direction = "TD";
        }

        var nodes = new List<MermaidNode>();
        var byId = new Dictionary<string, int>(StringComparer.Ordinal);
        var edges = new List<MermaidEdge>();

        void Add(MermaidNode node)
        {
            if (byId.TryGetValue(node.Id, out var at))
            {
                // A later definition with brackets gives the label and the shape; a bare id keeps the earlier ones.
                if (node.Label != node.Id || node.Shape != MermaidShape.Box)
                {
                    nodes[at] = node;
                }
            }
            else
            {
                byId[node.Id] = nodes.Count;
                nodes.Add(node);
            }
        }

        foreach (var line in statements.Skip(1))
        {
            foreach (var raw in line.Split(';'))
            {
                var statement = raw.Trim();
                var word = statement.Split(' ', 2)[0];
                if (statement.Length == 0 || word == "end" || Ignored.Contains(word))
                {
                    continue;
                }

                if (word == "subgraph")
                {
                    continue; // groups are not drawn: their nodes are
                }

                ParseChain(statement, Add, edges);
            }
        }

        return nodes.Count == 0 ? null : new MermaidFlowchart(direction, nodes, edges);
    }

    /// <summary>"A[x] --> B & C -- yes --> D": nodes joined by links, each side possibly a group with "&amp;".</summary>
    private static void ParseChain(string statement, Action<MermaidNode> add, List<MermaidEdge> edges)
    {
        var at = 0;
        var left = ReadGroup(statement, ref at);
        if (left.Count == 0)
        {
            return;
        }

        left.ForEach(add);
        while (true)
        {
            SkipSpaces(statement, ref at);
            if (at >= statement.Length || ReadLink(statement, ref at) is not { } link)
            {
                return;
            }

            var right = ReadGroup(statement, ref at);
            if (right.Count == 0)
            {
                return;
            }

            right.ForEach(add);
            foreach (var from in left)
            {
                foreach (var to in right)
                {
                    edges.Add(new MermaidEdge(from.Id, to.Id, link.Label, link.Arrow, link.BothWays, link.Line));
                }
            }

            left = right;
        }
    }

    private static List<MermaidNode> ReadGroup(string s, ref int at)
    {
        var group = new List<MermaidNode>();
        while (true)
        {
            SkipSpaces(s, ref at);
            if (ReadNode(s, ref at) is not { } node)
            {
                return group;
            }

            group.Add(node);
            var save = at;
            SkipSpaces(s, ref at);
            if (at < s.Length && s[at] == '&')
            {
                at++;
                continue;
            }

            at = save;
            return group;
        }
    }

    private static readonly (string Open, string Close, MermaidShape Shape)[] Brackets =
    [
        ("(((", ")))", MermaidShape.Circle),
        ("((", "))", MermaidShape.Circle),
        ("([", "])", MermaidShape.Stadium),
        ("[[", "]]", MermaidShape.Subroutine),
        ("[(", ")]", MermaidShape.Database),
        ("[/", "/]", MermaidShape.Box),
        ("[\\", "\\]", MermaidShape.Box),
        ("[/", "\\]", MermaidShape.Box),
        ("[\\", "/]", MermaidShape.Box),
        ("{{", "}}", MermaidShape.Hexagon),
        ("(", ")", MermaidShape.Rounded),
        ("[", "]", MermaidShape.Box),
        ("{", "}", MermaidShape.Diamond),
        (">", "]", MermaidShape.Box),
    ];

    private static MermaidNode? ReadNode(string s, ref int at)
    {
        var start = at;
        while (at < s.Length && (char.IsLetterOrDigit(s[at]) || s[at] is '_' or '.' || (s[at] == '-' && !IsLinkAt(s, at))))
        {
            at++;
        }

        if (at == start)
        {
            return null;
        }

        var id = s[start..at];
        foreach (var (open, close, shape) in Brackets)
        {
            if (string.CompareOrdinal(s, at, open, 0, open.Length) != 0)
            {
                continue;
            }

            var textStart = at + open.Length;
            int end;
            string label;
            if (textStart < s.Length && s[textStart] == '"')
            {
                var quote = s.IndexOf('"', textStart + 1);
                end = quote < 0 ? -1 : s.IndexOf(close, quote + 1, StringComparison.Ordinal);
                label = quote < 0 ? "" : s[(textStart + 1)..quote];
            }
            else
            {
                end = s.IndexOf(close, textStart, StringComparison.Ordinal);
                label = end < 0 ? "" : s[textStart..end];
            }

            if (end < 0)
            {
                continue;
            }

            at = end + close.Length;
            return new MermaidNode(id, CleanLabel(label), shape);
        }

        return new MermaidNode(id, id, MermaidShape.Box);
    }

    private static bool IsLinkAt(string s, int at) =>
        at + 1 < s.Length && s[at] == '-' && s[at + 1] is '-' or '.' or '>';

    private sealed record Link(string? Label, bool Arrow, bool BothWays, MermaidLine Line);

    // "-->", "---", "-.->", "==>", "--x", "--o", "<-->", optionally followed by "|label|".
    [GeneratedRegex(@"\G(?<back><)?(?<op>-{2,}>|-{3,}|={2,}>|={3,}|-\.+->|-\.+-|-{2,}[xo]|={2,}[xo])(?=[\s\w|""(\[{]|$)")]
    private static partial Regex PlainLink();

    // "-- label -->", "== label ==>", "-. label .->".
    [GeneratedRegex(@"\G(?<back><)?(?<open>--|==|-\.)\s+(?<label>[^|]+?)\s*(?<op>-{2,}>|-{3,}|={2,}>|={3,}|\.+->|\.+-|-{2,}[xo])(?=[\s\w""(\[{]|$)")]
    private static partial Regex LabelledLink();

    [GeneratedRegex(@"\G\s*\|(?<label>[^|]*)\|")]
    private static partial Regex PipeLabel();

    private static Link? ReadLink(string s, ref int at)
    {
        string? label = null;
        string op;
        bool back;
        if (PlainLink().Match(s, at) is { Success: true } plain)
        {
            op = plain.Groups["op"].Value;
            back = plain.Groups["back"].Success;
            at += plain.Length;
            if (PipeLabel().Match(s, at) is { Success: true } pipe)
            {
                label = pipe.Groups["label"].Value;
                at += pipe.Length;
            }
        }
        else if (LabelledLink().Match(s, at) is { Success: true } labelled)
        {
            op = labelled.Groups["open"].Value + labelled.Groups["op"].Value;
            back = labelled.Groups["back"].Success;
            label = labelled.Groups["label"].Value;
            at += labelled.Length;
        }
        else
        {
            return null;
        }

        var arrow = op[^1] is '>' or 'x' or 'o';
        var line = op.Contains('.') ? MermaidLine.Dotted : op.Contains('=') ? MermaidLine.Thick : MermaidLine.Solid;
        return new Link(string.IsNullOrWhiteSpace(label) ? null : CleanLabel(label), arrow, back && arrow, line);
    }

    private static void SkipSpaces(string s, ref int at)
    {
        while (at < s.Length && char.IsWhiteSpace(s[at]))
        {
            at++;
        }
    }

    /// <summary>Quotes off, &lt;br&gt; as a new line, markdown backticks and entity-free text.</summary>
    private static string CleanLabel(string label)
    {
        label = label.Trim();
        if (label.Length >= 2 && label[0] == '"' && label[^1] == '"')
        {
            label = label[1..^1];
        }

        if (label.Length >= 2 && label[0] == '`' && label[^1] == '`')
        {
            label = label[1..^1];
        }

        label = BreakTag().Replace(label, "\n");
        return label.Replace("#quot;", "\"").Replace("&quot;", "\"").Replace("&amp;", "&")
            .Replace("&lt;", "<").Replace("&gt;", ">").Trim();
    }

    [GeneratedRegex(@"<br\s*/?>", RegexOptions.IgnoreCase)]
    private static partial Regex BreakTag();

    // ===================================================================== layering

    /// <summary>
    /// Ranks for a flowchart, the classic layered way: links that close a cycle are turned around, every node goes
    /// one rank after its furthest predecessor, a link that skips ranks passes through invisible points (one per
    /// rank, so it bends around the nodes in between), and the order inside each rank is improved by a few sweeps of
    /// the average position of the neighbours, which removes most crossings.
    /// </summary>
    public static MermaidLayering Layer(MermaidFlowchart chart)
    {
        var ids = chart.Nodes.Select(n => n.Id).ToList();
        var order = ids.Select((id, i) => (id, i)).ToDictionary(p => p.id, p => p.i, StringComparer.Ordinal);

        // Back edges (from a depth-first visit in the order of appearance) are reversed for ranking.
        var outgoing = ids.ToDictionary(id => id, _ => new List<string>(), StringComparer.Ordinal);
        foreach (var e in chart.Edges.Where(e => e.From != e.To))
        {
            outgoing[e.From].Add(e.To);
        }

        var state = new Dictionary<string, int>(StringComparer.Ordinal); // 1 visiting, 2 done
        var reversed = new HashSet<(string, string)>();
        void Visit(string id)
        {
            state[id] = 1;
            foreach (var next in outgoing[id])
            {
                if (state.GetValueOrDefault(next) == 1)
                {
                    reversed.Add((id, next));
                }
                else if (state.GetValueOrDefault(next) == 0)
                {
                    Visit(next);
                }
            }

            state[id] = 2;
        }

        foreach (var id in ids.Where(id => state.GetValueOrDefault(id) == 0))
        {
            Visit(id);
        }

        var forward = chart.Edges.Where(e => e.From != e.To)
            .Select(e => reversed.Contains((e.From, e.To)) ? (From: e.To, To: e.From, Flip: true) : (e.From, e.To, Flip: false))
            .ToList();

        // Longest path from the sources, in a topological order.
        var rank = ids.ToDictionary(id => id, _ => 0, StringComparer.Ordinal);
        var indegree = ids.ToDictionary(id => id, _ => 0, StringComparer.Ordinal);
        foreach (var (_, to, _) in forward)
        {
            indegree[to]++;
        }

        var queue = new Queue<string>(ids.Where(id => indegree[id] == 0));
        while (queue.Count > 0)
        {
            var id = queue.Dequeue();
            foreach (var (from, to, _) in forward.Where(f => f.From == id))
            {
                rank[to] = Math.Max(rank[to], rank[from] + 1);
                if (--indegree[to] == 0)
                {
                    queue.Enqueue(to);
                }
            }
        }

        var rankCount = rank.Values.DefaultIfEmpty(0).Max() + 1;
        var ranks = Enumerable.Range(0, rankCount).Select(_ => new List<string>()).ToList();
        foreach (var id in ids)
        {
            ranks[rank[id]].Add(id);
        }

        // Invisible points for links that span more than one rank.
        var routes = new List<(string From, string To, IReadOnlyList<string> Through)>();
        var neighboursUp = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var neighboursDown = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        void Link(string a, string b)
        {
            (neighboursDown.TryGetValue(a, out var d) ? d : neighboursDown[a] = []).Add(b);
            (neighboursUp.TryGetValue(b, out var u) ? u : neighboursUp[b] = []).Add(a);
        }

        var dummy = 0;
        foreach (var (from, to, flip) in forward)
        {
            var through = new List<string>();
            var previous = from;
            for (var r = rank[from] + 1; r < rank[to]; r++)
            {
                var point = $"\u0001{dummy++}";
                ranks[r].Add(point);
                order[point] = order[from];
                through.Add(point);
                Link(previous, point);
                previous = point;
            }

            Link(previous, to);
            if (flip)
            {
                through.Reverse();
                routes.Add((to, from, through));
            }
            else
            {
                routes.Add((from, to, through));
            }
        }

        // Order inside the ranks: barycenter sweeps down and up.
        var position = new Dictionary<string, double>(StringComparer.Ordinal);
        void Number(List<string> r)
        {
            for (var i = 0; i < r.Count; i++)
            {
                position[r[i]] = i;
            }
        }

        foreach (var r in ranks)
        {
            r.Sort((a, b) => order[a].CompareTo(order[b]));
            Number(r);
        }

        for (var sweep = 0; sweep < 4; sweep++)
        {
            var down = sweep % 2 == 0;
            var sequence = down ? Enumerable.Range(1, rankCount - 1) : Enumerable.Range(0, rankCount - 1).Reverse();
            foreach (var ri in sequence)
            {
                var r = ranks[ri];
                var neighbours = down ? neighboursUp : neighboursDown;
                var weight = r.ToDictionary(id => id, id => neighbours.TryGetValue(id, out var n) && n.Count > 0
                    ? n.Average(x => position[x])
                    : position[id], StringComparer.Ordinal);
                var sorted = r.OrderBy(id => weight[id]).ThenBy(id => position[id]).ToList();
                r.Clear();
                r.AddRange(sorted);
                Number(r);
            }
        }

        return new MermaidLayering(ranks.Select(r => (IReadOnlyList<string>)r).ToList(), routes);
    }

    public static bool IsWaypoint(string id) => id.Length > 0 && id[0] == '\u0001';

    // ===================================================================== sequence diagram

    // "A->>B: text", "A-->>+B: text", "A-xB", "A-)B"
    [GeneratedRegex(@"^(?<from>[^\s:+\-<>]+?)\s*(?<op>-->>|->>|-->|->|--x|-x|--\)|-\))\s*(?<act>[+-])?\s*(?<to>[^:]+?)\s*(?::\s*(?<text>.*))?$")]
    private static partial Regex MessageLine();

    [GeneratedRegex(@"^(?<kind>participant|actor)\s+(?<id>.+?)(?:\s+as\s+(?<label>.+))?$")]
    private static partial Regex ParticipantLine();

    [GeneratedRegex(@"^note\s+(?<side>right of|left of|over)\s+(?<who>[^:]+?)\s*:\s*(?<text>.*)$", RegexOptions.IgnoreCase)]
    private static partial Regex NoteLine();

    private static readonly string[] BlockWords = ["loop", "alt", "opt", "par", "critical", "break", "rect"];

    public static MermaidSequence? ParseSequence(string code)
    {
        var statements = Statements(code).ToList();
        if (statements.Count == 0 || statements[0] != "sequenceDiagram")
        {
            return null;
        }

        var participants = new List<MermaidParticipant>();
        var steps = new List<MermaidStep>();
        var autonumber = false;
        var number = 0;

        string Ensure(string id)
        {
            id = id.Trim();
            if (!participants.Any(p => p.Id == id))
            {
                participants.Add(new MermaidParticipant(id, id, false));
            }

            return id;
        }

        foreach (var statement in statements.Skip(1))
        {
            var word = statement.Split(' ', 2)[0];
            if (word == "autonumber")
            {
                autonumber = true;
            }
            else if (ParticipantLine().Match(statement) is { Success: true } p)
            {
                var id = p.Groups["id"].Value.Trim();
                var label = p.Groups["label"].Success ? CleanLabel(p.Groups["label"].Value) : id;
                var actor = p.Groups["kind"].Value == "actor";
                var existing = participants.FindIndex(x => x.Id == id);
                if (existing >= 0)
                {
                    participants[existing] = new MermaidParticipant(id, label, actor);
                }
                else
                {
                    participants.Add(new MermaidParticipant(id, label, actor));
                }
            }
            else if (NoteLine().Match(statement) is { Success: true } n)
            {
                var who = n.Groups["who"].Value.Split(',').Select(Ensure).ToList();
                steps.Add(new MermaidStep(MermaidStepKind.Note, who[0], who[^1], CleanLabel(n.Groups["text"].Value),
                    NoteSide: n.Groups["side"].Value.ToLowerInvariant()));
            }
            else if (BlockWords.Contains(word))
            {
                // A "rect rgb(...)" block only colours its rows: its colour is not a title.
                var title = word == "rect" ? "" : CleanLabel(statement[word.Length..]);
                steps.Add(new MermaidStep(MermaidStepKind.BlockStart, Text: title, Keyword: word));
            }
            else if (word is "else" or "and" or "option")
            {
                steps.Add(new MermaidStep(MermaidStepKind.BlockDivider, Text: CleanLabel(statement[word.Length..]), Keyword: word));
            }
            else if (word == "end")
            {
                steps.Add(new MermaidStep(MermaidStepKind.BlockEnd));
            }
            else if (word is "activate" or "deactivate" or "box" or "title" or "link" or "links" or "create" or "destroy")
            {
                // not drawn
            }
            else if (MessageLine().Match(statement) is { Success: true } m)
            {
                var op = m.Groups["op"].Value;
                steps.Add(new MermaidStep(MermaidStepKind.Message, Ensure(m.Groups["from"].Value), Ensure(m.Groups["to"].Value),
                    CleanLabel(m.Groups["text"].Value), Dashed: op.StartsWith("--", StringComparison.Ordinal),
                    Arrow: op.EndsWith(">>", StringComparison.Ordinal) || op.EndsWith('x') || op.EndsWith(')'),
                    Number: autonumber ? ++number : 0));
            }
        }

        // Blocks left open are closed at the end, so the frames always pair up.
        var open = steps.Count(s => s.Kind == MermaidStepKind.BlockStart) - steps.Count(s => s.Kind == MermaidStepKind.BlockEnd);
        for (var i = 0; i < open; i++)
        {
            steps.Add(new MermaidStep(MermaidStepKind.BlockEnd));
        }

        return participants.Count == 0 ? null : new MermaidSequence(participants, steps);
    }
}
