using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Threading;
using Buddy.App.Project;
using Buddy.App.Settings;
using Buddy.Core;
using Buddy.Core.Chat;
using Buddy.Core.Vault;
using Microsoft.Extensions.Options;
using NUnit.Framework;

namespace Buddy.App.Tests;

/// <summary>The Funzioni page (use counts, hide a page) and the first run's example project.</summary>
public class FeaturesUiTests
{
    private string _root = "";
    private string _data = "";

    [SetUp]
    public void SetUp()
    {
        _root = Directory.CreateTempSubdirectory("buddy-features-ui-").FullName;
        _data = SettingsStore.Folder;
        SettingsStore.Folder = Path.Combine(_root, "data"); // the hidden-page flags must not touch the real ones
    }

    [TearDown]
    public void TearDown()
    {
        SettingsStore.Folder = _data;
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
            // a watcher may still hold the folder for a moment
        }
    }

    [AvaloniaTest]
    public async Task The_Funzioni_page_counts_uses_and_hides_a_page_from_the_side_bar()
    {
        var project = Path.Combine(_root, "Progetti", "Demo");
        FlowTemplate.CreateProject(project, "Demo");
        var settings = new BuddySettings { ProjectPath = project };
        using var vault = new VaultIndex(Options.Create(settings));
        var usage = new FeatureUsage(Path.Combine(_root, "usage.json"));
        var today = DateOnly.FromDateTime(DateTime.Now);
        usage.Record("/riprendi", today);
        usage.Record("/riprendi", today);
        var window = new ProjectWindow(vault, Options.Create(settings)) { Width = 1300, Height = 760, Usage = usage };
        window.Show();
        window.ShowView("features");
        await SettleAsync();

        var cards = Cards(window);
        var resume = cards.Single(c => c.Title == FeatureCatalog.All.Single(f => f.Id == "riprendi").Title);
        Assert.That(resume.Subtitle, Does.StartWith("usata 2 volte"));
        Assert.That(resume.Chips.Select(c => c.Text), Does.Contain("in uso"));
        Assert.That(cards.Count(c => c.Chips.Any(ch => ch.Text == "mai provata")), Is.GreaterThan(5));

        var graph = cards.Single(c => c.Actions.Any(a => a.Local == "feature:hide:graph"));
        Assert.That(graph.Chips.Select(c => c.Text), Does.Contain("pagina"));
        Assert.That(await window.RunFeatureActionAsync("feature:hide:graph"), Is.True);
        await SettleAsync();
        Assert.That(SettingsStore.PageHidden("graph"), Is.True);
        window.ShowView("features");
        await SettleAsync();
        var hidden = Cards(window).Single(c => c.Actions.Any(a => a.Local == "feature:show:graph"));
        Assert.That(hidden.Chips.Select(c => c.Text), Does.Contain("nascosta"));

        Assert.That(await window.RunFeatureActionAsync("feature:show:graph"), Is.True);
        Assert.That(SettingsStore.PageHidden("graph"), Is.False);
        Assert.That(await window.RunFeatureActionAsync("said:done:x"), Is.False, "other actions are left to the rest of the board");
        window.Close();
    }

    [AvaloniaTest]
    public void The_first_run_creates_the_example_project_only_without_a_project()
    {
        var folder = Path.Combine(_root, "Progetti", ExampleProject.Name);
        var settings = new BuddySettings();
        var wizard = new FirstRunWindow(settings) { ExampleFolder = folder };
        Assert.That(wizard.ExampleBox.Parent, Is.Not.Null, "offered: there is no project yet");
        Assert.That(wizard.ExampleBox.IsChecked, Is.True);
        wizard.Show();
        wizard.Finish();

        Assert.That(wizard.Result.ProjectPath, Is.EqualTo(folder));
        Assert.That(Directory.GetFiles(folder, "To-Do.md", SearchOption.AllDirectories), Is.Not.Empty);
        Assert.That(new FirstRunWindow(new BuddySettings { ProjectPath = folder }).ExampleBox.Parent, Is.Null, "not offered with a project");
    }

    private static List<PageCard> Cards(ProjectWindow window) => ((IEnumerable<PageCard>)window.PageCards.ItemsSource!).ToList();

    private static async Task SettleAsync(int milliseconds = 400)
    {
        var until = DateTime.UtcNow.AddMilliseconds(milliseconds);
        while (DateTime.UtcNow < until)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            await Task.Delay(20);
        }

        Dispatcher.UIThread.RunJobs();
    }
}