using System.Text.Json;
using Buddy.Core;
using Buddy.Core.Context;
using Buddy.Core.Llm;
using Buddy.Core.Mentor;
using Buddy.Core.Vault;
using Microsoft.Extensions.Options;

namespace Buddy.Evals;

/// <summary>The prompt to send: an optional system part and the user part (Claude gets them joined).</summary>
public sealed record Rendered(string? System, string User)
{
    /// <summary>What a model without a system role reads, and what is saved next to the answer.</summary>
    public string Combined => System is null ? User : $"{System}\n\n---\n\n{User}";
}

/// <summary>A model's answer as the checks see it: the text and, for the kinds with a parser, what the app reads in it.</summary>
public sealed class Answer(string text)
{
    public string Text { get; } = text;

    /// <summary>Null for the kinds without a parser.</summary>
    public bool? Parsed { get; init; }

    public EpisodeFindings? Findings { get; init; }

    public CallSummary? Call { get; init; }

    /// <summary>The people found by a deterministic kind (people-relevant).</summary>
    public IReadOnlyList<string>? Relevant { get; init; }
}

/// <summary>
/// A prompt function under test: what its case needs in "input", how the prompt is built with the app's own code, which
/// model it goes to by default and how the app reads the answer. A kind without a model (people-relevant) is checked
/// right away, also in a dry run.
/// </summary>
public sealed record Kind(
    string Name,
    string[] RequiredInputs,
    string[] OptionalInputs,
    string? DefaultModel, // "haiku", "sonnet": Claude; "local": the configured Ollama model; null: no model
    string[] Checks,
    Func<EvalCase, BuddySettings, Rendered?> Render,
    Func<EvalCase, string, Answer> Read)
{
    public bool UsesModel => DefaultModel is not null;
}

public static class Kinds
{
    private static readonly string[] Text = ["contains", "notContains", "anyOf", "maxChars", "section"];
    private static readonly string[] Findings = ["parses", "noChanges", "changes", "maxChanges", "newPeople", "noNewPeople", "valuesNotContain", "lesson"];

    public static readonly IReadOnlyList<Kind> All =
    [
        new("call-people", ["note"], [], "haiku", [.. Text, .. Findings], CallPeoplePrompt, ReadFindings),
        new("episode-analysis", ["episode"], ["profile"], "haiku", [.. Text, .. Findings, "aboutMe"], EpisodePrompt, ReadFindings),
        new("call-clean", ["transcript"], ["title", "date", "participants", "task", "notes", "glossary"], "haiku",
            [.. Text, "parses", "participants", "summary", "decisions", "actions", "remember", "open"], CallCleanPrompt,
            (_, text) => CallTranscripts.Parse(text) is { } call ? new Answer(text) { Parsed = true, Call = call } : new Answer(text) { Parsed = false }),
        new("conversation-prep", ["person", "topic"], ["episodes", "profile"], "haiku", Text, PrepPrompt, (_, text) => new Answer(text)),
        new("said-query", ["question", "registry"], [], "haiku", Text, SaidPrompt, (_, text) => new Answer(text)),
        new("people-relevant", ["question"], [], null, ["relevant", "exactly"], (_, _) => null,
            (c, _) => new Answer("") { Relevant = People.RelevantTo(c.People, EvalCase.Text(c.Input, "question")).Select(p => p.Name).ToList() }),
        new("local-answer", ["question"], ["notes"], "local", Text, LocalAnswerPrompt, (_, text) => new Answer(text)),
    ];

    public static Kind? Find(string name) => All.FirstOrDefault(k => k.Name == name);

    private static Answer ReadFindings(EvalCase c, string text) =>
        EpisodeAnalysis.Parse(text, c.People) is { } findings ? new Answer(text) { Parsed = true, Findings = findings } : new Answer(text) { Parsed = false };

    // ---- call-people: what a call says about the people in it (MentorService.AnalyzeCallPeopleAsync) -------------

    private static Rendered CallPeoplePrompt(EvalCase c, BuddySettings settings)
    {
        var call = CallTranscripts.Read(new VaultNote($"Trascrizioni/{System.IO.Path.GetFileName(c.Name)}.md", EvalCase.Text(c.Input, "note")));
        bool IsMe(string name) => Said.IsMe(name, c.Me);
        var involved = call.People.Where(n => !IsMe(n)).Select(n => People.Find(c.People, n)).OfType<Person>()
            .Concat(People.Named(c.People, call.Content))
            .Where(p => !IsMe(p.Name))
            .DistinctBy(p => p.Name).ToList();
        return new Rendered(null, CallPeople.Prompt(call, involved, c.Me));
    }

    // ---- episode-analysis (MentorService, after /episodio) --------------------------------------------------------

    private static Episode EpisodeOf(JsonElement e, DateOnly today) => new(
        EvalCase.Date(e, "date", today), EvalCase.Text(e, "title"), EvalCase.List(e, "people"), EvalCase.Text(e, "facts"),
        EvalCase.Text(e, "reaction"), EvalCase.Text(e, "outcome"), "", [], Lesson: EvalCase.Text(e, "lesson"));

    private static Rendered EpisodePrompt(EvalCase c, BuddySettings settings)
    {
        var episode = EpisodeOf(c.Input.GetProperty("episode"), c.Today);
        var involved = episode.People.Select(n => People.Find(c.People, n)).OfType<Person>()
            .Concat(People.Named(c.People, $"{episode.Facts}\n{episode.Outcome}"))
            .DistinctBy(p => p.Name).ToList();
        var profile = EvalCase.Text(c.Input, "profile");
        return new Rendered(null, EpisodeAnalysis.Prompt(episode, involved, profile.Length > 0 ? profile : null));
    }

    // ---- call-clean: the transcript cleaned and summarised (CallTranscripts) -------------------------------------

    private static Rendered CallCleanPrompt(EvalCase c, BuddySettings settings)
    {
        var input = c.Input;
        var task = EvalCase.Text(input, "task");
        var call = new CallTranscript($"Trascrizioni/{System.IO.Path.GetFileName(c.Name)}.md",
            EvalCase.Text(input, "title") is { Length: > 0 } title ? title : "Call", EvalCase.Date(input, "date", c.Today),
            EvalCase.List(input, "participants"), task.Length > 0 ? task : null, false, "", 0, 0, "")
        {
            Notes = EvalCase.Text(input, "notes"),
        };
        var glossary = EvalCase.List(input, "glossary")
            .Select(g => g.Split('—', 2, StringSplitOptions.TrimEntries))
            .Select(parts => new GlossaryTerm(parts[0], parts.Length > 1 ? parts[1] : "", []))
            .ToList();
        return new Rendered(null, CallTranscripts.Prompt(call, EvalCase.Text(input, "transcript"), c.People, glossary, c.Me));
    }

    // ---- conversation-prep: /prepara ------------------------------------------------------------------------------

    private static Rendered PrepPrompt(EvalCase c, BuddySettings settings)
    {
        var name = EvalCase.Text(c.Input, "person");
        var person = People.Find(c.People, name) ?? throw new InvalidOperationException($"«{name}» non è in «people»");
        var episodes = c.Input.TryGetProperty("episodes", out var list) && list.ValueKind == JsonValueKind.Array
            ? list.EnumerateArray().Select(e => EpisodeOf(e, c.Today)).ToList()
            : [];
        var profile = EvalCase.Text(c.Input, "profile");
        return new Rendered(null, ConversationPrep.Prompt(person, EvalCase.Text(c.Input, "topic"), episodes, [],
            profile.Length > 0 ? profile : null, c.Today));
    }

    // ---- said-query: /chiedi on the registry ----------------------------------------------------------------------

    private static Rendered SaidPrompt(EvalCase c, BuddySettings settings) =>
        new(null, SaidQuery.Prompt(EvalCase.Text(c.Input, "question"), Said.ParseRegistry(EvalCase.Text(c.Input, "registry"), Said.FileName),
            [], c.People, c.Me, "vault-di-prova", c.Today));

    // ---- local-answer: a question to the local model, with the context the app builds from the notes ---------------

    private static Rendered LocalAnswerPrompt(EvalCase c, BuddySettings settings)
    {
        var vault = Directory.CreateTempSubdirectory("buddy-evals-").FullName;
        try
        {
            if (c.PeopleNote.Length > 0)
            {
                File.WriteAllText(System.IO.Path.Combine(vault, People.Note + ".md"), c.PeopleNote);
            }

            if (c.Input.TryGetProperty("notes", out var notes) && notes.ValueKind == JsonValueKind.Object)
            {
                foreach (var note in notes.EnumerateObject())
                {
                    var path = System.IO.Path.Combine(vault, note.Name);
                    Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
                    File.WriteAllText(path, EvalCase.Text(note.Value));
                }
            }

            var local = Clone(settings);
            local.ProjectPath = vault;
            local.AlwaysIncludedNotes = [];
            var options = Options.Create(local);
            using var index = new VaultIndex(options);
            var context = new ContextBuilder(index, options, new FixedClock(c.Today)).Build(EvalCase.Text(c.Input, "question"));

            // As LocalAssistant.SystemPrompt with no prompt of the user's own: default prompt, tone, philosophy.
            var system = $"{LocalAssistant.DefaultSystemPrompt}\nTono: {Personalities.Describe(local.Mentor)}" + Philosophy.Instruction
                         + (local.Assistant.QuickReplies ? "\n" + Buddy.Core.Chat.QuickReplies.Instruction : "");
            return new Rendered($"{system}\nCONTESTO:\n{context.Text}", EvalCase.Text(c.Input, "question"));
        }
        finally
        {
            try
            {
                Directory.Delete(vault, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }

    private static BuddySettings Clone(BuddySettings settings) =>
        JsonSerializer.Deserialize<BuddySettings>(JsonSerializer.Serialize(settings)) ?? new BuddySettings();

    private sealed class FixedClock(DateOnly today) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(today.ToDateTime(new TimeOnly(9, 0)), TimeSpan.Zero);
    }
}
