using Buddy.Core.Claude;
using Microsoft.Extensions.Options;

namespace Buddy.Core.Tests;

public class TokenMeterTests
{
    private const string Vault = "/home/u/vault";
    private const string Repo = "/home/u/repo";

    [Test]
    public async Task A_turn_is_split_into_context_task_vault_read_and_vault_update()
    {
        var events = new List<ClaudeEvent>();
        await using var session = new ClaudeSession(
            Options.Create(new BuddySettings { ProjectPath = Vault, Claude = { WorkingDirectory = Repo } }),
            _ => Task.FromResult(PermissionDecision.Allowed));
        session.EventReceived += events.Add;

        // Call 1: reads the context (10k, mostly cached), then reads a vault note.
        await session.HandleLineAsync("""{"type":"stream_event","event":{"type":"message_start","message":{"usage":{"input_tokens":100,"cache_creation_input_tokens":900,"cache_read_input_tokens":9000,"output_tokens":1}}}}""");
        await session.HandleLineAsync("""{"type":"assistant","message":{"content":[{"type":"tool_use","id":"t1","name":"Read","input":{"file_path":"/home/u/vault/To-Do.md"}}]}}""");
        await session.HandleLineAsync("""{"type":"stream_event","event":{"type":"message_delta","usage":{"output_tokens":50}}}""");
        await session.HandleLineAsync("""{"type":"user","message":{"content":[{"type":"tool_result","tool_use_id":"t1","content":"note text"}]}}""");

        // Call 2: 2,000 new tokens (the note), then edits a code file and the vault note in one go.
        await session.HandleLineAsync("""{"type":"stream_event","event":{"type":"message_start","message":{"usage":{"input_tokens":10,"cache_creation_input_tokens":1990,"cache_read_input_tokens":10050,"output_tokens":1}}}}""");
        await session.HandleLineAsync("""{"type":"assistant","message":{"content":[{"type":"tool_use","id":"t2","name":"Edit","input":{"file_path":"src/a.cs","old_string":"aaaa","new_string":"bbbb"}},{"type":"tool_use","id":"t3","name":"Write","input":{"file_path":"/home/u/vault/To-Do.md","content":"bbbb"}}]}}""");
        await session.HandleLineAsync("""{"type":"stream_event","event":{"type":"message_delta","usage":{"output_tokens":400}}}""");
        await session.HandleLineAsync("""{"type":"user","message":{"content":[{"type":"tool_result","tool_use_id":"t2","content":"ok"},{"type":"tool_result","tool_use_id":"t3","content":"ok"}]}}""");

        // Call 3: the answer.
        await session.HandleLineAsync("""{"type":"stream_event","event":{"type":"message_start","message":{"usage":{"input_tokens":20,"cache_creation_input_tokens":0,"cache_read_input_tokens":12450,"output_tokens":1}}}}""");
        await session.HandleLineAsync("""{"type":"stream_event","event":{"type":"message_delta","usage":{"output_tokens":300}}}""");
        await session.HandleLineAsync("""{"type":"result","is_error":false,"result":"ok","total_cost_usd":0.5,"session_id":"s1"}""");

        var done = events.OfType<ClaudeTurnCompleted>().Single();
        Assert.That(done.Tokens, Is.Not.Null);
        Assert.That(done.Tokens!.Calls, Is.EqualTo(3));
        var split = done.Tokens.Finish(0.5m);

        Assert.That(split.Cost, Is.EqualTo(0.5m).Within(0.00001m), "the parts add up to the turn's cost");
        Assert.That(split.Tokens, Is.EqualTo(10000 + 50 + 12050 + 400 + 12470 + 300).Within(2), "every token processed is counted once");
        Assert.That(split.Context.Tokens, Is.GreaterThan(10000), "the first prompt, plus its re-reads");
        Assert.That(split.VaultRead.Tokens, Is.GreaterThan(2000), "the note read, plus its re-read");
        Assert.That(split.VaultWrite.Tokens, Is.GreaterThan(0));
        Assert.That(split.Task.Tokens, Is.GreaterThanOrEqualTo(300), "the answer");
        Assert.That(split.VaultRead.Cost, Is.GreaterThan(0));

        // Next turn starts from zero.
        await session.HandleLineAsync("""{"type":"result","is_error":false,"result":"ok","total_cost_usd":0.5,"session_id":"s1"}""");
        Assert.That(events.OfType<ClaudeTurnCompleted>().Last().Tokens, Is.Null);
    }

    [Test]
    public async Task Without_streamed_usage_the_result_totals_are_used()
    {
        var events = new List<ClaudeEvent>();
        await using var session = new ClaudeSession(Options.Create(new BuddySettings()), _ => Task.FromResult(PermissionDecision.Allowed));
        session.EventReceived += events.Add;

        await session.HandleLineAsync("""{"type":"result","is_error":false,"result":"ok","total_cost_usd":0.1,"usage":{"input_tokens":5,"cache_read_input_tokens":995,"output_tokens":20},"session_id":"s1"}""");

        var meter = events.OfType<ClaudeTurnCompleted>().Single().Tokens!;
        Assert.That(meter.Totals, Is.EqualTo((5L, 0L, 995L, 20L)));
        var split = meter.Finish(0.1m);
        Assert.That(split.Context.Tokens, Is.EqualTo(1000));
        Assert.That(split.Task.Tokens, Is.EqualTo(20));
    }

    [TestCase("Read", """{"file_path":"/home/u/vault/Note.md"}""", TokenUse.VaultRead)]
    [TestCase("Read", """{"file_path":"src/Program.cs"}""", TokenUse.Task)]
    [TestCase("Grep", """{"pattern":"TODO","path":"/home/u/vault"}""", TokenUse.VaultRead)]
    [TestCase("Edit", """{"file_path":"/home/u/vault/To-Do.md"}""", TokenUse.VaultWrite)]
    [TestCase("Edit", """{"file_path":"/home/u/vault-other/To-Do.md"}""", TokenUse.Task)]
    [TestCase("Bash", """{"command":"cat /home/u/vault/To-Do.md"}""", TokenUse.VaultRead)]
    [TestCase("Bash", """{"command":"sed -i 's/a/b/' /home/u/vault/To-Do.md"}""", TokenUse.VaultWrite)]
    [TestCase("Bash", """{"command":"dotnet test"}""", TokenUse.Task)]
    public void Tools_are_classified_by_the_vault_folder(string tool, string input, TokenUse expected)
    {
        using var json = System.Text.Json.JsonDocument.Parse(input);
        Assert.That(new TokenMeter(Vault, Repo).Classify(tool, json.RootElement), Is.EqualTo(expected));
    }

    [Test]
    public void Requests_are_kept_across_a_restart()
    {
        var path = Path.Combine(Directory.CreateTempSubdirectory("buddy-usage-").FullName, "usage.json");
        try
        {
            var split = new TokenSplit(new TokenShare(1000, 0.02m), new TokenShare(500, 0.05m), new TokenShare(200, 0.01m), new TokenShare(100, 0.02m));
            var usage = new ClaudeUsage();
            usage.PersistTo(path);
            usage.AddTurn(0.10m, "opus", new RequestRecord(DateTimeOffset.Now, RequestRecord.Shorten("fai   il\ntask"), "opus", 0.10m, 12, 3, 10, 20, 1700, 70, split));

            var again = new ClaudeUsage();
            again.PersistTo(path);
            var request = again.Requests.Single();
            Assert.That(request.Request, Is.EqualTo("fai il task"));
            Assert.That(request.Split, Is.EqualTo(split));
            Assert.That(request.ShortSplit(), Is.EqualTo("contesto 20% · task 50% · vault ↓10% ↑20%"));
            Assert.That(again.SplitSince(DateTimeOffset.Now.AddHours(-1)).Cost, Is.EqualTo(0.10m));
            Assert.That(again.Describe(), Does.Contain("lettura vault 0,01 $"));
        }
        finally
        {
            File.Delete(path);
        }
    }
}
