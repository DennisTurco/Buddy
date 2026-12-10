using System.Text.RegularExpressions;
using Buddy.Core.Prompts;

namespace Buddy.Core.Tests;

public class PromptLibraryTests
{
    private string? _savedFolder;

    [SetUp]
    public void SetUp()
    {
        _savedFolder = PromptLibrary.OverrideFolder;
        PromptLibrary.OverrideFolder = null; // only the built-in prompts, whatever is on this PC
    }

    [TearDown]
    public void TearDown() => PromptLibrary.OverrideFolder = _savedFolder;

    [Test]
    public void Every_prompt_renders_with_all_its_placeholders_filled()
    {
        Assert.That(PromptLibrary.Names, Has.Count.GreaterThan(30));
        foreach (var name in PromptLibrary.Names)
        {
            var values = PromptLibrary.Placeholders(name).Select(p => (p, (object?)$"<{p}>")).ToArray();
            var text = PromptLibrary.Render(name, values);
            Assert.That(text, Does.Not.Contain("{{").And.Not.Contain("}}"), name);
            Assert.That(text.Trim(), Is.Not.Empty, name);
            Assert.That(text, Does.Not.Contain("\r"), name);
            foreach (var (placeholder, _) in values)
            {
                Assert.That(text, Does.Contain($"<{placeholder}>"), $"{name}: {placeholder}");
            }
        }
    }

    [Test]
    public void Every_prompt_file_is_used_by_the_code()
    {
        var src = Path.Combine(RepoRoot(), "src");
        var code = string.Join("\n", Directory.EnumerateFiles(src, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
            .Select(File.ReadAllText));
        var unused = PromptLibrary.Names.Where(n => !code.Contains($"\"{n}\"", StringComparison.Ordinal)).ToList();
        Assert.That(unused, Is.Empty, "prompt files nobody renders");

        var rendered = Regex.Matches(code, @"PromptLibrary\.Render\(""(?<name>[^""]+)""").Select(m => m.Groups["name"].Value).Distinct();
        Assert.That(rendered.Except(PromptLibrary.Names), Is.Empty, "prompts rendered but missing");
    }

    [Test]
    public void A_missing_or_unknown_value_is_a_mistake_in_the_code()
    {
        Assert.Throws<InvalidOperationException>(() => PromptLibrary.Render("Mentor/check-in", ("persona", "p")));
        Assert.Throws<InvalidOperationException>(() => PromptLibrary.Render("Mentor/check-in", ("persona", "p"), ("priorities", "x"), ("altro", "y")));
        Assert.Throws<InvalidOperationException>(() => PromptLibrary.Render("Mentor/non-esiste"));
    }

    [Test]
    public void Values_are_filled_in_once_and_the_last_line_break_is_not_part_of_the_prompt()
    {
        var text = PromptLibrary.Render("Mentor/check-in", ("persona", "{{priorities}}"), ("priorities", "- uno"));
        Assert.That(text, Does.StartWith("{{priorities}}\n"), "text typed by the user is not a placeholder");
        Assert.That(text, Does.EndWith("Rispondi solo con il messaggio da mostrare."));
    }

    [Test]
    public void A_users_version_wins_and_may_leave_values_out()
    {
        var folder = Directory.CreateTempSubdirectory("buddy-prompts-").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(folder, "Mentor"));
            File.WriteAllText(Path.Combine(folder, "Mentor", "check-in.md"), "﻿Buongiorno!\r\nPriorità: {{priorities}} {{nuovo}}\r\n");
            PromptLibrary.OverrideFolder = folder;

            Assert.That(PromptLibrary.Render("Mentor/check-in", ("persona", "p"), ("priorities", "x")), Is.EqualTo("Buongiorno!\nPriorità: x {{nuovo}}"));
            Assert.That(PromptLibrary.Render("Mentor/task-retro", ("persona", "p"), ("today", "oggi"), ("task", "T-1")),
                Does.Contain("Ha appena finito il task T-1"), "the others stay the built-in ones");
        }
        finally
        {
            PromptLibrary.OverrideFolder = null;
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>
    /// The folder of Buddy.sln: up from the test binaries, or (when they are built elsewhere with -p:OutDir) up from
    /// this source file.
    /// </summary>
    private static string RepoRoot([System.Runtime.CompilerServices.CallerFilePath] string here = "")
    {
        foreach (var start in new[] { AppContext.BaseDirectory, Path.GetDirectoryName(here) ?? "" })
        {
            for (var dir = new DirectoryInfo(start); dir is not null; dir = dir.Parent)
            {
                if (File.Exists(Path.Combine(dir.FullName, "Buddy.sln")))
                {
                    return dir.FullName;
                }
            }
        }

        throw new DirectoryNotFoundException("Buddy.sln non trovato");
    }
}
