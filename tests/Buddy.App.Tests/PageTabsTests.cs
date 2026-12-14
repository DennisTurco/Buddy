using Avalonia.Controls;
using Avalonia.Headless.NUnit;
using Avalonia.Threading;
using Buddy.App.Project;
using Buddy.Core;
using Buddy.Core.Vault;
using Microsoft.Extensions.Options;
using NUnit.Framework;

namespace Buddy.App.Tests;

public class PageTabsTests
{
    private static async Task Settle()
    {
        for (var i = 0; i < 15; i++)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(30);
        }
    }

    [AvaloniaTest]
    public async Task A_page_with_tabs_has_one_entry_and_opens_on_the_tab_shown_last()
    {
        var root = Directory.CreateTempSubdirectory("buddy-tabs-").FullName;
        try
        {
            var settings = new BuddySettings { ProjectPath = root };
            using var vault = new VaultIndex(Options.Create(settings));
            var window = new ProjectWindow(vault, Options.Create(settings)) { Width = 1200, Height = 700 };
            window.Show();
            await Settle();

            var pages = ((IEnumerable<NavItem>)window.Nav.ItemsSource!).Select(n => n.Key).ToList();
            Assert.That(pages, Does.Contain("talks").And.Not.Contain("calls").And.Not.Contain("registry").And.Not.Contain("prs"));

            window.ShowView("talks");
            await Settle();
            Assert.That(window.CurrentView, Is.EqualTo("calls"), "the first tab, the first time");
            Assert.That(window.PageTabsBar.IsVisible, Is.True);
            Assert.That(window.PageTabs.Children.OfType<Button>().Select(b => b.Content), Is.EqualTo(new[] { "Trascrizioni", "Registro", "Impegni" }));
            Assert.That(((NavItem)window.Nav.SelectedItem!).Key, Is.EqualTo("talks"), "a tab selects its page in the side bar");

            window.PageTabs.Children.OfType<Button>().Single(b => (string?)b.Content == "Registro")
                .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            await Settle();
            Assert.That(window.CurrentView, Is.EqualTo("registry"));
            Assert.That(window.PageTabs.Children.OfType<Button>().Single(b => b.Classes.Contains("on")).Content, Is.EqualTo("Registro"));

            window.ShowView("overview");
            await Settle();
            Assert.That(window.PageTabsBar.IsVisible, Is.False, "no tabs on a page without");
            window.ShowView("talks");
            await Settle();
            Assert.That(window.CurrentView, Is.EqualTo("registry"), "back on the tab shown last");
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

    [AvaloniaTest]
    public async Task The_overview_lists_what_needs_a_look_today_one_line_each()
    {
        var root = Directory.CreateTempSubdirectory("buddy-overview-").FullName;
        try
        {
            var soon = DateTime.Today.AddDays(10).ToString("dd/MM/yyyy", System.Globalization.CultureInfo.InvariantCulture);
            File.WriteAllText(Path.Combine(root, "Obiettivi.md"), $"# Obiettivi\n\n- **Primi clienti** — entro il {soon}\n");
            File.WriteAllText(Path.Combine(root, "To-Do.md"),
                "# To-Do\n\n## Task\n\n- [ ] T-001 · Sito [obiettivo:: Primi clienti]\n- [ ] T-002 · ⏸ Permessi [chi:: Gino Neri]\n");
            File.WriteAllText(Path.Combine(root, "Da controllare.md"), "# Da controllare\n\n## Voci\n\n- [ ] T-003 · Export voti\n");
            File.WriteAllText(Path.Combine(root, "Persone.md"), "# Persone\n\n## Gino Neri\n\n- **Ruolo:** sistemista\n");
            var settings = new BuddySettings { ProjectPath = root };
            using var vault = new VaultIndex(Options.Create(settings));
            var window = new ProjectWindow(vault, Options.Create(settings)) { Width = 1200, Height = 700 };
            window.Show();
            await Settle();

            var groups = ((IEnumerable<AttentionGroup>)window.AttentionList.ItemsSource!).ToList();
            Assert.That(groups.Select(g => g.Title), Does.Contain("🔍 Da controllare: aspettano te")
                .And.Contain("🎯 Obiettivi a rischio").And.Contain("👥 Da risentire"));
            Assert.That(groups.Single(g => g.Title.Contains("controllare")).Rows.Single().Target, Is.EqualTo("task:T-003"));
            Assert.That(groups.Single(g => g.Title.Contains("Obiettivi")).Rows.Single().Meta, Does.Contain("a rischio"));
            Assert.That(groups.Single(g => g.Title.Contains("risentire")).Rows.Single().Title, Does.StartWith("Gino Neri · aspetta T-002"));

            // Obiettivi is one entry; without a company there is no Azienda tab, so no strip.
            window.ShowView("objectives");
            await Settle();
            Assert.That(window.CurrentView, Is.EqualTo("goals"));
            Assert.That(window.PageTabsBar.IsVisible, Is.False);
            Assert.That(((IEnumerable<NavItem>)window.Nav.ItemsSource!).Select(n => n.Key), Does.Contain("objectives").And.Not.Contain("goals").And.Not.Contain("company"));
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
