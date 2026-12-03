using Buddy.Core.Text;

namespace Buddy.Core.Tests;

public class MermaidTests
{
    [Test]
    public void Flowchart_reads_shapes_labels_and_links()
    {
        var chart = Mermaid.ParseFlowchart("""
            flowchart LR
                %% a comment
                A[Inizio] --> B{Valido?}
                B -- sì --> C(["Salva"])
                B -->|no| D((Errore))
                C -.-> E[(DB)]
                D ==> A
                classDef red fill:#f00
            """);

        Assert.That(chart, Is.Not.Null);
        Assert.That(chart!.Direction, Is.EqualTo("LR"));
        Assert.That(chart.Nodes.Select(n => (n.Id, n.Label, n.Shape)), Is.EqualTo(new[]
        {
            ("A", "Inizio", MermaidShape.Box),
            ("B", "Valido?", MermaidShape.Diamond),
            ("C", "Salva", MermaidShape.Stadium),
            ("D", "Errore", MermaidShape.Circle),
            ("E", "DB", MermaidShape.Database),
        }));
        Assert.That(chart.Edges.Select(e => (e.From, e.To, e.Label, e.Line)), Is.EqualTo(new[]
        {
            ("A", "B", (string?)null, MermaidLine.Solid),
            ("B", "C", "sì", MermaidLine.Solid),
            ("B", "D", "no", MermaidLine.Solid),
            ("C", "E", null, MermaidLine.Dotted),
            ("D", "A", null, MermaidLine.Thick),
        }));
    }

    [Test]
    public void Flowchart_reads_chains_and_groups()
    {
        var chart = Mermaid.ParseFlowchart("graph TD\n  a & b --> c --- d; d-->e\n  subgraph Gruppo\n  e\n  end");

        Assert.That(chart!.Direction, Is.EqualTo("TD"));
        Assert.That(chart.Nodes.Select(n => n.Id), Is.EqualTo(new[] { "a", "b", "c", "d", "e" }));
        Assert.That(chart.Edges.Select(e => $"{e.From}{e.To}{(e.Arrow ? ">" : "-")}"), Is.EqualTo(new[] { "ac>", "bc>", "cd-", "de>" }));
    }

    [Test]
    public void Flowchart_label_keeps_breaks_and_quotes()
    {
        var chart = Mermaid.ParseFlowchart("graph TD\n  A[\"Riga uno<br/>riga (due)\"] --> B");

        Assert.That(chart!.Nodes[0].Label, Is.EqualTo("Riga uno\nriga (due)"));
    }

    [Test]
    public void Layering_puts_each_node_after_its_predecessors_and_survives_cycles()
    {
        var chart = Mermaid.ParseFlowchart("graph TD\n A-->B\n B-->C\n A-->C\n C-->A")!;
        var layering = Mermaid.Layer(chart);

        var rankOf = layering.Ranks.SelectMany((r, i) => r.Select(id => (id, i))).ToDictionary(p => p.id, p => p.i);
        Assert.That(rankOf["A"], Is.EqualTo(0));
        Assert.That(rankOf["B"], Is.EqualTo(1));
        Assert.That(rankOf["C"], Is.EqualTo(2));

        // A→C skips a rank: it passes through one waypoint on B's rank.
        var skip = layering.Routes.Single(r => r.From == "A" && r.To == "C");
        Assert.That(skip.Through, Has.Count.EqualTo(1));
        Assert.That(Mermaid.IsWaypoint(skip.Through[0]), Is.True);
        Assert.That(layering.Routes, Has.Count.EqualTo(4));
    }

    [Test]
    public void Sequence_reads_participants_messages_notes_and_blocks()
    {
        var sequence = Mermaid.ParseSequence("""
            sequenceDiagram
                autonumber
                actor Utente
                participant FE as Frontend
                Utente->>FE: azione
                loop ogni 5 s
                    FE-->>+Backend: richiesta
                end
                alt ok
                    Backend-->>FE: risposta
                else errore
                    Backend-xFE: 500
                end
                Note over FE,Backend: in cache
                FE->>FE: aggiorna
            """);

        Assert.That(sequence, Is.Not.Null);
        Assert.That(sequence!.Participants.Select(p => (p.Id, p.Label, p.Actor)), Is.EqualTo(new[]
        {
            ("Utente", "Utente", true),
            ("FE", "Frontend", false),
            ("Backend", "Backend", false),
        }));
        Assert.That(sequence.Steps.Select(s => s.Kind), Is.EqualTo(new[]
        {
            MermaidStepKind.Message, MermaidStepKind.BlockStart, MermaidStepKind.Message, MermaidStepKind.BlockEnd,
            MermaidStepKind.BlockStart, MermaidStepKind.Message, MermaidStepKind.BlockDivider, MermaidStepKind.Message,
            MermaidStepKind.BlockEnd, MermaidStepKind.Note, MermaidStepKind.Message,
        }));
        var request = sequence.Steps[2];
        Assert.That((request.From, request.To, request.Text, request.Dashed, request.Number), Is.EqualTo(("FE", "Backend", "richiesta", true, 2)));
        Assert.That(sequence.Steps[1].Text, Is.EqualTo("ogni 5 s"));
        Assert.That((sequence.Steps[9].From, sequence.Steps[9].To, sequence.Steps[9].NoteSide), Is.EqualTo(("FE", "Backend", "over")));
    }

    [Test]
    public void Other_diagram_types_are_left_to_the_code_view()
    {
        Assert.That(Mermaid.KindOf("gantt\n  title Piano"), Is.EqualTo("gantt"));
        Assert.That(Mermaid.Parse("gantt\n  title Piano"), Is.Null);
        Assert.That(Mermaid.Parse(""), Is.Null);
    }
}
