using Buddy.Core.Claude;
using Buddy.Core.Vault;

namespace Buddy.Core.Tests;

public class WorkModesTests
{
    [Test]
    public void Each_mode_shows_its_own_pages_and_everything_shows_all()
    {
        Assert.That(WorkModes.Shows(WorkModes.Strategy, "decisions"), Is.True);
        Assert.That(WorkModes.Shows(WorkModes.Strategy, "board"), Is.False, "the flow of tasks is execution");
        Assert.That(WorkModes.Shows(WorkModes.Execution, "board"), Is.True);
        Assert.That(WorkModes.Shows(WorkModes.Execution, "people"), Is.False);
        Assert.That(WorkModes.Shows(WorkModes.All, "people") && WorkModes.Shows("whatever", "board"), Is.True, "unknown values mean everything");
        Assert.That(WorkModes.Shows(WorkModes.Strategy, "overview") && WorkModes.Shows(WorkModes.Execution, "overview"), Is.True);
    }

    [Test]
    public void Only_strategy_changes_what_Claude_is_told()
    {
        var settings = new BuddySettings { Assistant = { QuickReplies = false } };
        Assert.That(Behaviors.SystemPrompt(settings), Is.Null);

        settings.WorkMode = WorkModes.Execution;
        Assert.That(Behaviors.SystemPrompt(settings), Is.Null, "execution is the usual way of working");

        settings.WorkMode = WorkModes.Strategy;
        Assert.That(Behaviors.SystemPrompt(settings), Does.Contain("MODALITÀ STRATEGIA").And.Contain("opzioni"));
    }

    [Test]
    public void The_mode_is_kept_with_the_project()
    {
        var settings = new BuddySettings { WorkMode = WorkModes.Strategy };
        var preset = ProjectPreset.From(settings, "Startup");
        var other = new BuddySettings();
        other.SwitchTo(preset);
        Assert.That(other.WorkMode, Is.EqualTo(WorkModes.Strategy));
    }

    [Test]
    public void Open_points_come_from_the_Contesto_note()
    {
        var notes = new[]
        {
            new VaultNote("Contesto.md", "# Contesto\n\n## Voci\n\n- Il cliente vuole il B2B\n\n## Punti aperti\n\n- Prezzo: abbonamento o licenza?\n- Chi segue il marketing?\n"),
        };
        Assert.That(Memory.OpenPoints(notes), Is.EqualTo(new[] { "Prezzo: abbonamento o licenza?", "Chi segue il marketing?" }));
        Assert.That(Memory.OpenPoints([]), Is.Empty);
    }
}
