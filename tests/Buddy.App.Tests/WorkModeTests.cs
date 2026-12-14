using Avalonia.Headless.NUnit;
using Avalonia.Threading;
using Buddy.App.Project;
using Buddy.Core;
using Buddy.Core.Vault;
using Microsoft.Extensions.Options;
using NUnit.Framework;

namespace Buddy.App.Tests;

public class WorkModeTests
{
    private static async Task Settle()
    {
        for (var i = 0; i < 15; i++)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(30);
        }
    }

    [Test]
    public void Every_page_of_the_side_bar_has_a_line_icon()
    {
        // An emoji missing from Icons.ForEmoji is drawn as a coloured emoji, out of style with the others.
        var missing = ProjectWindow.PageLabels.Where(l => Buddy.App.Chat.Icons.Split(l).Key is null).ToList();
        Assert.That(missing, Is.Empty, "add the emoji to Icons.ForEmoji (Chat/LineIcon.cs) with a geometry in Theme.axaml");
    }

    [AvaloniaTest]
    public async Task Strategy_keeps_its_pages_and_shows_decisions_and_open_points()
    {
        var root = Directory.CreateTempSubdirectory("buddy-mode-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(root, "Decisioni.md"), "# Decisioni\n\n- 2026-12-01 · Si parte dal B2B — Perché: clienti già pronti\n");
            File.WriteAllText(Path.Combine(root, "Obiettivi.md"), "# Obiettivi\n\n- **Primi clienti** — validare il prezzo\n");
            File.WriteAllText(Path.Combine(root, "To-Do.md"), "# To-Do\n\n- [ ] T-001 · Sito [obiettivo:: Primi clienti]\n- [ ] T-002 · Refactoring\n");
            File.WriteAllText(Path.Combine(root, "Contesto.md"), "# Contesto\n\n## Voci\n\n## Punti aperti\n\n- Prezzo: abbonamento o licenza?\n");
            var settings = new BuddySettings { ProjectPath = root };
            using var vault = new VaultIndex(Options.Create(settings));
            var window = new ProjectWindow(vault, Options.Create(settings)) { Width = 1200, Height = 700 };
            string? told = null;
            window.WorkModeChanged = mode => told = mode;
            window.Show();
            await Settle();
            window.ShowView("board");

            window.SetWorkMode(WorkModes.Strategy);
            await Settle();

            var pages = ((IEnumerable<NavItem>)window.Nav.ItemsSource!).Select(n => n.Key).ToList();
            Assert.That(told, Is.EqualTo(WorkModes.Strategy));
            Assert.That(settings.WorkMode, Is.EqualTo(WorkModes.Strategy));
            Assert.That(window.CurrentView, Is.EqualTo("overview"), "the board is not a strategy page");
            Assert.That(pages, Does.Not.Contain("work").And.Not.Contain("tests"), "Bacheca and Test are of the execution");
            Assert.That(pages, Does.Contain("overview").And.Contain("objectives"));
            Assert.That(window.StrategyPanel.IsVisible, Is.True);
            Assert.That(window.ChecksPanel.IsVisible, Is.False, "the periodic checks give way");
            Assert.That(((IEnumerable<StrategyLine>)window.StrategyDecisions.ItemsSource!).Single().Text, Does.Contain("B2B"));
            Assert.That(((IEnumerable<StrategyLine>)window.StrategyOpenPoints.ItemsSource!).Single().Text, Is.EqualTo("Prezzo: abbonamento o licenza?"));

            window.ShowView("goals");
            await Settle();
            var goalCards = ((IEnumerable<PageCard>)window.PageCards.ItemsSource!).ToList();
            Assert.That(goalCards.Select(c => c.Title), Is.EqualTo(new[] { "Primi clienti", Goals.NoGoal }));

            window.SetWorkMode(WorkModes.Execution);
            await Settle();
            pages = ((IEnumerable<NavItem>)window.Nav.ItemsSource!).Select(n => n.Key).ToList();
            Assert.That(pages, Does.Contain("work"), "Bacheca, one entry for its tabs Attivi and Archivio");
            Assert.That(window.StrategyPanel.IsVisible, Is.False);
            Assert.That(window.ChecksPanel.IsVisible, Is.True);
        }
        finally
        {
            try
            {
                Directory.Delete(root, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }
}
