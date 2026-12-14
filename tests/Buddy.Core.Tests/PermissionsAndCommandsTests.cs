using Buddy.Core.Chat;
using Buddy.Core.Claude;
using Microsoft.Extensions.Options;

namespace Buddy.Core.Tests;

public class PermissionsAndCommandsTests
{
    private static readonly string MissingVault = Path.Combine(Path.GetTempPath(), "buddy-missing-vault");

    private static List<string> Args(ClaudeSettings claude) =>
        new ClaudeSession(Options.Create(new BuddySettings { Claude = claude }), _ => Task.FromResult(PermissionDecision.Allowed))
            .BuildArguments(null).ToList();

    private static List<string> ValuesOf(List<string> args, string flag) =>
        args.Select((a, i) => (a, i)).Where(x => x.a == flag).Select(x => args[x.i + 1]).ToList();

    [Test]
    public void Active_rules_become_allowed_and_disallowed_tools_and_switched_off_ones_are_left_out()
    {
        var args = Args(new ClaudeSettings
        {
            AutoAllowTools = ["Glob"],
            ToolRules =
            [
                new() { Tool = "Read" },
                new() { Tool = " Grep ", Enabled = false },
                new() { Tool = "Bash(git commit:*)", Allow = false },
                new() { Tool = "Bash(git push:*)", Allow = false, Enabled = false },
                new() { Tool = "" },
            ],
        });

        Assert.That(ValuesOf(args, "--allowedTools"), Is.EqualTo(new[] { "Glob", "Read" }));
        Assert.That(ValuesOf(args, "--disallowedTools"), Is.EqualTo(new[] { "Bash(git commit:*)" }));
    }

    [Test]
    public void The_suggested_rules_block_commit_and_push()
    {
        var denied = ClaudeSettings.SuggestedRules.Where(r => !r.Allow).Select(r => r.Tool).ToList();
        Assert.That(denied, Is.SupersetOf(new[] { "Bash(git commit:*)", "Bash(git push:*)", "Bash(gh pr create:*)" }));
    }

    [Test]
    public async Task A_disabled_command_only_says_it_is_off_and_is_not_suggested()
    {
        var settings = new BuddySettings { ProjectPath = MissingVault, Assistant = { DisabledCommands = ["/uso", "/lavora"] } };
        var conversation = ModelCommandTests.Create(settings);

        await conversation.SendAsync("/USO");
        await conversation.SendAsync("/lavora 12");

        Assert.That(conversation.Entries.Where(e => e.Speaker != Speaker.User).Select(e => e.Text),
            Has.All.Contain("è disattivato"));
        Assert.That(conversation.Mode, Is.EqualTo(ChatMode.Local), "nothing went to Claude");
        Assert.That(conversation.Commands.All.Select(c => c.Name), Does.Not.Contain("/uso"));
        Assert.That(conversation.Commands.Everything.Select(c => c.Name), Does.Contain("/uso"));
        Assert.That(conversation.Commands.Matching("/la", ["lavora", "lancia"]).Select(c => c.Name), Is.EqualTo(new[] { "/lancia" }));
    }

    [Test]
    public async Task Riprendi_with_an_id_shows_the_task_and_takes_the_place_of_stato_oggi_modifiche()
    {
        var conversation = ModelCommandTests.Create(new BuddySettings { ProjectPath = MissingVault });

        await conversation.SendAsync("/riprendi t-42");

        Assert.That(conversation.Entries.Last().Text, Does.Contain("Non trovo **T-42**"), "the task's card, as /stato");
        var shown = conversation.Commands.All.Select(c => c.Name).ToList();
        Assert.That(shown, Does.Contain("/riprendi").And.Contain("/scorciatoie"));
        foreach (var old in new[] { "/stato", "/oggi", "/modifiche", "/suggerisci", "/modelli" })
        {
            Assert.That(shown, Does.Not.Contain(old));
            Assert.That(conversation.Commands.Find(old), Is.Not.Null, $"{old} still runs (buttons, the router)");
        }
    }

    [Test]
    public async Task Riavvia_saves_and_restarts()
    {
        var conversation = ModelCommandTests.Create(new BuddySettings { ProjectPath = MissingVault });
        var restarted = 0;
        conversation.RestartRequested = () => restarted++;

        await conversation.SendAsync("/riavvia");

        Assert.That(restarted, Is.EqualTo(1));
        Assert.That(conversation.Commands.All.Select(c => c.Name), Does.Contain("/riavvia"));
    }

    [Test]
    public void No_heavy_command_means_none_and_not_the_defaults()
    {
        Assert.That(new ClaudeSettings().EffectiveHeavyCommands(), Does.Contain("/lavora"));
        Assert.That(new ClaudeSettings { HeavyCommands = [ClaudeSettings.NoHeavyCommand] }.EffectiveHeavyCommands(), Does.Not.Contain("/lavora"));
    }
}

public class DetailLinesTests
{
    [Test]
    public void A_new_line_goes_on_the_text_above_and_only_list_items_become_points()
    {
        Assert.That(Buddy.Core.Vault.BoardEdits.Detail("Fatto quando", "Quando un cliente contatta\ntramite mail\n- il campo c'è\n1. passo"),
            Is.EqualTo("  - Fatto quando:\n    Quando un cliente contatta\n    tramite mail\n    - il campo c'è\n    1. passo"));
        Assert.That(Buddy.Core.Vault.BoardEdits.Detail("Dove", "una riga"), Is.EqualTo("  - Dove: una riga"));
        Assert.That(Buddy.Core.Vault.BoardEdits.Detail(null, "prima\nseconda"), Is.EqualTo("  - prima\n    seconda"));
        Assert.That(Buddy.Core.Vault.BoardEdits.Detail(null, "uno\n\ndue\ncontinua"), Is.EqualTo("  - uno\n  - due\n    continua"));
        Assert.That(Buddy.Core.Vault.BoardEdits.Detail("Fatto quando", "uno\n\ndue"), Is.EqualTo("  - Fatto quando:\n    - uno\n    - due"));
        Assert.That(Buddy.Core.Vault.BoardEdits.Detail("Dove", " \n "), Is.Null);
    }

    [Test]
    public void The_card_shows_the_nested_lines_as_written()
    {
        var raw = "- [ ] T-1 · Titolo\n  - Contesto: x\n  - Fatto quando:\n    Quando un cliente\n    tramite mail\n    - punto";
        Assert.That(Buddy.Core.Vault.ProjectBoard.NestedText(raw),
            Is.EqualTo("- Contesto: x\n- Fatto quando:\n  Quando un cliente\n  tramite mail\n  - punto"));
    }
}
