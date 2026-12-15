using Avalonia.Controls;
using Avalonia.Headless.NUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Buddy.App.Project;
using Buddy.Core;
using Buddy.Core.Vault;
using Microsoft.Extensions.Options;
using NUnit.Framework;

namespace Buddy.App.Tests;

public class CardPanelTests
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
    public void Suggestions_complete_the_name_being_typed_or_the_link_after_brackets()
    {
        Assert.That(Completion.Token("Gino, Ch", 8, people: true, notes: true), Is.EqualTo((6, "Ch", false)));
        Assert.That(Completion.Token("vedi [[Sche", 11, people: true, notes: true), Is.EqualTo((7, "Sche", true)));
        Assert.That(Completion.Token("vedi [[Scheda]] e", 17, people: false, notes: true), Is.Null, "the link is closed");
        Assert.That(Completion.Token("riga uno\nGi", 11, people: true, notes: false), Is.Null, "no names inside a text");
    }

    [AvaloniaTest]
    public async Task The_card_panel_shows_what_is_linked_and_edits_priority_and_done_when_in_place()
    {
        var root = Directory.CreateTempSubdirectory("buddy-card-panel-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(root, "To-Do.md"),
                "# To-Do\n\n## Task\n\n- [ ] T-001 · Sito [priorita:: P2] [obiettivo:: Primi clienti] [chi:: Gino Neri]\n"
                + "  - Fatto quando:\n    - home online\n    - modulo contatti\n- [ ] T-002 · Altro [priorita:: P2]\n");
            File.WriteAllText(Path.Combine(root, "Decisioni.md"), "# Decisioni\n\n## Voci\n\n- 2026-11-02 · Hosting su Aruba — Perché: costi · T-001\n");
            File.WriteAllText(Path.Combine(root, "Persone.md"), "# Persone\n\n## Gino Neri\n\n- **Ruolo:** sistemista\n");
            var settings = new BuddySettings { ProjectPath = root };
            using var vault = new VaultIndex(Options.Create(settings));
            var window = new ProjectWindow(vault, Options.Create(settings)) { Width = 1300, Height = 800 };
            window.Show();
            window.ShowView("board");
            await Settle();

            window.Select(window.Cards.Single(c => c.Id == "T-001"));
            await Settle();
            var linked = ((IEnumerable<AttentionRow>)window.LinkedList.ItemsSource!).Select(r => r.Title).ToList();
            Assert.That(linked, Is.EqualTo(new[] { "Obiettivo: Primi clienti", "Persona: Gino Neri", "Decisione: Hosting su Aruba" }));
            Assert.That(window.DoneWhenPanel.IsVisible, Is.True);
            Assert.That(window.DoneWhenTitle.Text, Is.EqualTo("FATTO QUANDO · 0/2"));

            // Tick the first line of Fatto quando: written in the card with ✓.
            var tick = window.DoneWhenList.GetVisualDescendants().OfType<CheckBox>().First();
            tick.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Settle();
            vault.Refresh();
            await Settle();
            Assert.That(File.ReadAllText(Path.Combine(root, "To-Do.md")), Does.Contain("    - ✓ home online\n    - modulo contatti"));

            // P1 in one click.
            window.Select(window.Cards.Single(c => c.Id == "T-001"));
            await Settle();
            var p1 = window.PriorityPicks.GetVisualDescendants().OfType<Button>().First(b => (string?)b.Tag == "P1");
            p1.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Settle();
            Assert.That(File.ReadAllText(Path.Combine(root, "To-Do.md")), Does.Contain("T-001 · Sito [priorita:: P1]"));

            // A quick edit is offered back like a move: "↶ Annulla" (Ctrl+Z) puts the note as it was.
            Assert.That(window.UndoToast.IsVisible && window.UndoText.Text == "T-001: priorità P1", Is.True);
            Assert.That(await window.UndoMoveAsync(), Is.True);
            Assert.That(File.ReadAllText(Path.Combine(root, "To-Do.md")), Does.Contain("T-001 · Sito [priorita:: P2]"));

            // Ctrl+click marks cards; the bar gives both P3 at once, and one Annulla takes both back.
            vault.Refresh();
            await Settle();
            window.CloseDetail();
            foreach (var id in new[] { "T-001", "T-002" })
            {
                window.ToggleMark(window.Cards.Single(c => c.Id == id));
            }

            Assert.That(window.MarkBar.IsVisible && window.MarkText.Text == "2 card selezionate", Is.True);
            window.MarkBar.GetVisualDescendants().OfType<Button>().First(b => (string?)b.Tag == "P3").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Settle();
            var both = File.ReadAllText(Path.Combine(root, "To-Do.md"));
            Assert.That(both, Does.Contain("T-001 · Sito [priorita:: P3]").And.Contain("T-002 · Altro [priorita:: P3]"));
            Assert.That(window.UndoText.Text, Is.EqualTo("Priorità P3 a 2 card"));
            Assert.That(await window.UndoMoveAsync(), Is.True);
            Assert.That(File.ReadAllText(Path.Combine(root, "To-Do.md")), Does.Contain("T-002 · Altro [priorita:: P2]").And.Contain("Sito [priorita:: P2]"));
            window.ClearMarks();

            // ↓ goes to the next card of the column.
            vault.Refresh();
            await Settle();
            window.Select(window.Cards.Single(c => c.Id == "T-001"));
            window.SelectNeighbour(1);
            Assert.That(((CardView)window.Detail.DataContext!).Id, Is.EqualTo("T-002"));

            // A decision opens on the side, with its task.
            window.ShowView("decisions");
            await Settle();
            var decision = ((IEnumerable<PageCard>)window.PageCards.ItemsSource!).Single();
            Assert.That(decision.OpensPanel && decision.TaskId == "T-001", Is.True);
            window.ShowPageDetail(decision);
            Assert.That(window.PageDetail.IsVisible && !window.Detail.IsVisible, Is.True);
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
    public async Task A_closed_task_is_reopened_in_progress_and_shows_its_parent()
    {
        var root = Directory.CreateTempSubdirectory("buddy-board-reopen-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(root, "To-Do.md"), "---\nprossimo_id: T-003\n---\n# To-Do\n\n## Task\n\n- [ ] T-001 · 2026-12-01 · Login [priorita:: P2]\n");
            File.WriteAllText(Path.Combine(root, "To-Do Fatti.md"), "# To-Do Fatti\n\n## Voci\n\n- [x] T-002 · 2026-12-02 · Pagina · PR #3 · costo: 2% [parte:: T-001]\n");
            var settings = new BuddySettings { ProjectPath = root };
            using var vault = new VaultIndex(Options.Create(settings));
            var window = new ProjectWindow(vault, Options.Create(settings)) { Width = 1300, Height = 800 };
            window.Show();
            window.ShowView("board");
            await Settle();

            var closed = window.Cards.Single(c => c.Id == "T-002");
            Assert.That(closed.Chips.Any(c => c.Text == "↑ parte di T-001"), Is.True, "a closed card says its parent too");
            Assert.That(window.Cards.Single(c => c.Id == "T-001").Chips.Any(c => c.Text == "☑ 1/1 sottotask"), Is.True);
            Assert.That(Flow.StateActions("fatti").Single().Command, Is.EqualTo("corso"));

            await window.MoveCardAsync(closed, "corso");
            await Settle();
            Assert.That(File.ReadAllText(Path.Combine(root, "To-Do.md")), Does.Contain("- [ ] T-002 · ▶ 2026-12-02 · Pagina · PR #3 [parte:: T-001]"));
            Assert.That(File.ReadAllText(Path.Combine(root, "To-Do Fatti.md")), Does.Not.Contain("T-002"));
            Assert.That(window.Cards.Single(c => c.Id == "T-002").Column.Key, Is.EqualTo("corso"));
            Assert.That(await window.UndoMoveAsync(), Is.True, "Annulla puts it back in Fatti");
            Assert.That(File.ReadAllText(Path.Combine(root, "To-Do Fatti.md")), Does.Contain("- [x] T-002"));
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
    public async Task Blocked_tasks_duplicates_and_an_appunto_made_a_task_by_dragging_it()
    {
        var root = Directory.CreateTempSubdirectory("buddy-board-more-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(root, "To-Do.md"),
                "---\nprossimo_id: T-003\n---\n# To-Do\n\n## Task\n\n- [ ] T-001 · 2026-12-01 · API [priorita:: P1] [stima:: 2h]\n  - Fatto quando:\n    - ✓ endpoint\n"
                + "- [ ] T-002 · 2026-12-01 · Interfaccia [priorita:: P2] [dopo:: T-001] [tag:: ui]\n");
            File.WriteAllText(Path.Combine(root, "To-do Appunti.md"), "# To-do Appunti\n\n## Appunti\n\n- 2026-12-10 · Export lento [tag:: bug] [chi:: Gino]\n");
            var settings = new BuddySettings { ProjectPath = root };
            using var vault = new VaultIndex(Options.Create(settings));
            var window = new ProjectWindow(vault, Options.Create(settings)) { Width = 1300, Height = 800 };
            window.Show();
            window.ShowView("board");
            await Settle();

            var blocked = window.Cards.Single(c => c.Id == "T-002");
            Assert.That(blocked.IsBlocked && blocked.Chips.Any(c => c.Text == "🔒 dopo T-001"), Is.True);
            Assert.That(ProjectWindow.CardPreview(window.Cards.Single(c => c.Id == "T-001")), Does.Contain("P1 · stima 2h").And.Contain("- ✓ endpoint"));

            // Saved filter shorthands: #ui keeps only T-002.
            window.Filter.Text = "#ui";
            await Settle();
            Assert.That(window.Cards.Where(c => c.Column.Key == "todo").Select(c => c.Id), Is.EqualTo(new[] { "T-002" }));
            window.Filter.Text = "";
            await Settle();

            // ⧉ Duplica: same task, next ID, today's date, the ✓ gone.
            window.Select(window.Cards.Single(c => c.Id == "T-001"));
            await Settle();
            window.CardDuplicateButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Settle();
            var todo = File.ReadAllText(Path.Combine(root, "To-Do.md"));
            Assert.That(todo, Does.Contain($"- [ ] T-003 · {DateTime.Today:yyyy-MM-dd} · API [priorita:: P1] [stima:: 2h]\n  - Fatto quando:\n    - endpoint"));
            Assert.That(todo, Does.Contain("prossimo_id: T-004"));

            // An appunto dropped on Da fare: the form opens filled from it, then it becomes a task and leaves the inbox.
            vault.Refresh();
            await Settle();
            string? shown = null;
            window.ShowEntryForm = form =>
            {
                shown = form.TitleBox.Text;
                form.DoneWhenBox.Text = "export sotto 2 secondi";
                return Task.FromResult<NewEntry?>(form.Entry);
            };
            await window.PromoteAppuntoAsync(window.Cards.Single(c => c.Column.Key == "appunti"), "todo");
            await Settle();
            Assert.That(shown, Is.EqualTo("Export lento"));
            todo = File.ReadAllText(Path.Combine(root, "To-Do.md"));
            Assert.That(todo, Does.Contain("T-004 · " + DateTime.Today.ToString("yyyy-MM-dd") + " · Export lento").And.Contain("[tag:: bug]").And.Contain("[chi:: Gino]"));
            Assert.That(File.ReadAllText(Path.Combine(root, "To-do Appunti.md")), Does.Not.Contain("Export lento"));
            Assert.That(await window.UndoMoveAsync(), Is.True, "one Annulla puts both notes back");
            Assert.That(File.ReadAllText(Path.Combine(root, "To-do Appunti.md")), Does.Contain("Export lento"));
            Assert.That(File.ReadAllText(Path.Combine(root, "To-Do.md")), Does.Not.Contain("Export lento"));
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
    public void The_parent_task_is_found_by_text_and_kept_when_editing()
    {
        EntryFormWindow.ParentChoice[] open = [new("T-004", "Login con SSO"), new("NUSR-2862", "[AccDataRet] Ausonia")];

        // Words in any order, ID or title, ignoring case.
        Assert.That(open.Where(c => EntryFormWindow.ParentChoice.Matches(c, "sso login")).Select(c => c.Id), Is.EqualTo(new[] { "T-004" }));
        Assert.That(open.Where(c => EntryFormWindow.ParentChoice.Matches(c, "2862")).Select(c => c.Id), Is.EqualTo(new[] { "NUSR-2862" }));
        Assert.That(open.Count(c => EntryFormWindow.ParentChoice.Matches(c, "")), Is.EqualTo(2), "nothing typed: the whole list");

        var form = new EntryFormWindow("todo", "T-010", [], new NewEntry { Id = "T-009", Title = "Pagina", Parent = "T-004" }) { ParentChoices = open };
        Assert.That(form.ParentBox.Text, Is.EqualTo("T-004 · Login con SSO"));
        Assert.That(form.Entry.Parent, Is.EqualTo("T-004"));

        form.ParentBox.Text = "nusr-2862";
        Assert.That(form.Entry.Parent, Is.EqualTo("NUSR-2862"), "an ID typed as it is counts");
        form.ParentBox.Text = "";
        Assert.That(form.Entry.Parent, Is.Empty, "empty: a task of its own");
        form.ParentBox.Text = "qualcosa che non c'è";
        Assert.That(form.PickedParent(), Is.Null, "names no open task: Salva says so");
    }

    [AvaloniaTest]
    public async Task Subtasks_inline_rename_column_limits_and_the_calendar()
    {
        var root = Directory.CreateTempSubdirectory("buddy-board-calendar-").FullName;
        try
        {
            var today = DateOnly.FromDateTime(DateTime.Today);
            File.WriteAllText(Path.Combine(root, "To-Do.md"),
                "---\nprossimo_id: T-004\n---\n# To-Do\n\n## Task\n\n"
                + $"- [ ] T-001 · 2026-12-01 · Sito [priorita:: P1] [scadenza:: {today:yyyy-MM-dd}]\n"
                + "- [ ] T-002 · ▶ 2026-12-01 · Home [parte:: T-001]\n- [ ] T-003 · ▶ 2026-12-01 · Contatti [parte:: T-001]\n");
            var settings = new BuddySettings { ProjectPath = root, LimitInProgress = 1 };
            using var vault = new VaultIndex(Options.Create(settings));
            var window = new ProjectWindow(vault, Options.Create(settings)) { Width = 1300, Height = 800 };
            window.Show();
            window.ShowView("board");
            await Settle();

            var parent = window.Cards.Single(c => c.Id == "T-001");
            Assert.That(parent.Subtasks, Is.EqualTo((0, 2)));
            Assert.That(parent.Chips.Select(c => c.Text), Does.Contain("☑ 0/2 sottotask"));
            Assert.That(window.Cards.Single(c => c.Id == "T-002").Chips.Select(c => c.Text), Does.Contain("↑ parte di T-001"));
            var inProgress = ((IEnumerable<ColumnView>)window.BoardColumns.ItemsSource!).Single(c => c.Column.Key == "corso");
            Assert.That(inProgress.IsOverLimit && inProgress.OverdueText.StartsWith("2 insieme"), Is.True, "over the limit of 1 set in the settings");

            // Renamed on the board, then a dated note added from the panel.
            await window.FinishRenameAsync(parent, "Sito online");
            await Settle();
            Assert.That(File.ReadAllText(Path.Combine(root, "To-Do.md")), Does.Contain("T-001 · 2026-12-01 · Sito online [priorita:: P1]"));
            vault.Refresh();
            await Settle();

            // The deadline on the calendar, dragged to tomorrow.
            window.ShowView("calendar");
            await Settle();
            var entry = window.CalendarEntries().Single(e => e.Card.Id == "T-001");
            Assert.That((entry.Field, entry.Day), Is.EqualTo(("scadenza", today)));
            await window.MoveCalendarEntryAsync(entry, today.AddDays(1));
            await Settle();
            Assert.That(File.ReadAllText(Path.Combine(root, "To-Do.md")), Does.Contain($"[scadenza:: {today.AddDays(1):yyyy-MM-dd}]"));
            Assert.That(window.UndoText.Text, Does.StartWith("T-001: la scadenza al"));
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
