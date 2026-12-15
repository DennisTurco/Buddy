using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Buddy.Core.Mentor;
using Buddy.Core.Repo;
using Buddy.Core.Vault;

namespace Buddy.App.Project;

/// <summary>
/// The pages built from the vault and the tools around it, all shown by one generic view of cards: your own pages
/// (sub-folders of Pagine/), Decisioni, Glossario, Costi, Settimana… Each page is a small provider that returns a
/// <see cref="PageContent"/>; the cards open their note (or a link in the browser) with a click.
/// </summary>
public partial class ProjectWindow
{
    /// <summary>The built-in generic pages (also in <see cref="Views"/>).</summary>
    private static readonly HashSet<string> GenericPages = ["goals", "company", "week", "flow", "costs", "decisions", "pending", "risks", "notdoing", "health", "glossary", "cleanup", "people", "episodes", "profile", "calls", "registry", "commitments", "aichanges", "features"];

    private const string PagePrefix = "page:";
    private const string NewPageKey = "page:+";

    /// <summary>Weeks back from this one, for the Settimana page (‹ ›).</summary>
    private int _weekOffset;

    private (DateTime At, IReadOnlyList<PullRequestInfo> List, string? Problem)? _prs;
    private (int Offset, DateTime At, PageContent Content)? _weekCache;
    private int _pageRender;

    private static bool IsGeneric(string key) => GenericPages.Contains(key) || key.StartsWith(PagePrefix, StringComparison.Ordinal);

    private string TitleOf(string key) =>
        IsTab(key) ? TitleOf(NavKeyOf(key)) :
        key.StartsWith(PagePrefix, StringComparison.Ordinal) ? key[PagePrefix.Length..] : Views.FirstOrDefault(v => v.Key == key).Title ?? key;

    /// <summary>Fills the generic view for <paramref name="key"/>; slow sources (git, gh) are read in the background.</summary>
    private async Task RenderPageAsync(string key, bool refresh = false)
    {
        var render = ++_pageRender;
        var filter = Filter.Text?.Trim() ?? "";
        PageContent content;
        try
        {
            // Slow sources (git, gh): placeholders in the shape of the cards while they are read, not a blank page.
            Task<PageContent>? slow = key switch
            {
                "week" => WeekPageAsync(refresh),
                "flow" => FlowPageAsync(refresh),
                _ => null,
            };
            if (slow is { IsCompleted: false })
            {
                ShowPageLoading(true);
            }

            content = slow is not null ? await slow : key switch
            {
                "goals" => GoalsPage(filter),
                "company" => CompanyPage(filter),
                "decisions" => DecisionsPage(filter),
                "pending" => PendingPage(filter),
                "risks" => RisksPage(filter),
                "notdoing" => NotDoingPage(filter),
                "health" => HealthPage(filter),
                "cleanup" => CleanupPage(filter),
                "glossary" => GlossaryPage(filter),
                "people" => PeoplePage(filter),
                "episodes" => EpisodesPage(filter),
                "aichanges" => AiChangesPage(filter),
                "profile" => ProfilePage(filter),
                "calls" => CallsPage(filter),
                "registry" => RegistryPage(filter),
                "commitments" => CommitmentsPage(filter),
                "costs" => CostsPage(filter),
                "features" => FeaturesPage(filter),
                _ when key.StartsWith(PagePrefix, StringComparison.Ordinal) => CustomPage(key[PagePrefix.Length..], filter),
                _ => new PageContent("", null, [], [], ""),
            };
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            content = new PageContent("", null, [], [new PageButton("↻ Riprova", "refresh")], $"Non riesco a preparare la pagina: {ex.Message}");
        }

        if (render != _pageRender || _view != key)
        {
            return; // another page (or a newer render) took over meanwhile, and cleared the placeholders itself
        }

        ShowPageLoading(false);

        ViewSubtitle.Text = content.Subtitle;
        PageHeader.Markdown = content.Header ?? "";
        PageHeaderPanel.IsVisible = !string.IsNullOrWhiteSpace(content.Header);
        PageCards.ItemsSource = content.Cards;
        // The card open on the side follows the page: the same card again (after ✏ Modifica, its new text), or closed.
        if (PageDetail.DataContext is PageCard open)
        {
            var again = content.Cards.FirstOrDefault(c => c.Title == open.Title && c.Target == open.Target)
                        ?? content.Cards.FirstOrDefault(c => c.Target == open.Target && c.TaskId == open.TaskId && open.Target is not null && content.Cards.Count(x => x.Target == open.Target) == 1);
            if (again is null)
            {
                ClosePageDetail();
            }
            else
            {
                PageDetail.DataContext = again;
            }
        }
        PageCharts.Children.Clear();
        PageCharts.Children.AddRange(content.Charts);
        if (PageCharts.Parent is StackPanel stack)
        {
            // Charts above the header (Costi) or under it (Il mio profilo): moved within the page's column.
            stack.Children.Remove(PageCharts);
            stack.Children.Insert(stack.Children.IndexOf(PageHeaderPanel) + (content.ChartsFirst ? 0 : 1), PageCharts);
        }
        PageEmpty.Text = content.Empty;
        PageEmptyPanel.IsVisible = content.Cards.Count == 0 && content.Empty.Length > 0;
        PageButtons.Children.Clear();
        var primary = content.Buttons.FirstOrDefault(b => b.Label.StartsWith('＋') || b.Label.StartsWith('+'));
        foreach (var button in content.Buttons)
        {
            var control = new Button { Content = Buddy.App.Chat.Icons.Label(button.Label), Tag = button.Action, Classes = { "small", ButtonRole(button, primary) } };
            if (button.Tip is not null)
            {
                ToolTip.SetTip(control, button.Tip);
            }

            control.Click += OnPageButtonClick;
            PageButtons.Children.Add(control);
        }

        FitPageCards();
    }

    /// <summary>Four grey cards breathing in place of the page's cards (and nothing else) while it loads.</summary>
    private void ShowPageLoading(bool loading)
    {
        PageLoading.IsVisible = loading;
        PageLoadingCards.ItemsSource = loading ? new object[] { 1, 2, 3, 4 } : null;
        if (loading)
        {
            PageCards.ItemsSource = null;
            PageCharts.Children.Clear();
            PageEmptyPanel.IsVisible = false;
            PageHeaderPanel.IsVisible = false;
            FitPageCards();
        }
    }

    /// <summary>Two or three cards per row, whatever the window's width.</summary>
    private void FitPageCards()
    {
        var width = PageScroller.Bounds.Width;
        if (width > 0)
        {
            var perRow = width > 1250 ? 3 : width > 760 ? 2 : 1;
            Resources["PageCardWidth"] = Math.Floor((width - 4 - perRow * 12) / perRow);
            var card = Math.Floor((width - 4 - perRow * 12) / perRow);
            Resources["PageWideWidth"] = perRow >= 2 ? card * 2 + 12 : card;
        }
    }

    /// <summary>The target of a person's card on the Persone page: a click opens the edit form, not the note.</summary>
    private const string PersonTarget = "person:";

    /// <summary>The target of a card that opens a page of this window ("view:goals").</summary>
    private const string ViewTarget = "view:";

    /// <summary>The target of a task's card on the Flusso page: a click shows it on the board.</summary>
    private const string TaskTarget = "flowtask:";

    /// <summary>A card of Decisioni, Glossario or Obiettivi on the side (the board's card panel closes).</summary>
    internal void ShowPageDetail(PageCard card)
    {
        if (Detail.IsVisible)
        {
            _ = CloseDetailAsync();
        }

        PageDetail.DataContext = card;
        PageDetail.IsVisible = true;
    }

    private void ClosePageDetail()
    {
        PageDetail.IsVisible = false;
        PageDetail.DataContext = null;
    }

    /// <summary>A box ticked in the side panel (a call's action): written in its note, refused if the line changed.</summary>
    private async void OnPanelCheckClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if ((sender as CheckBox) is { DataContext: PanelCheck check } box
            && await WriteAsync(() => VaultWriter.SetCheckbox(check.Path, check.Index, check.Raw, box.IsChecked == true)))
        {
            _vault.Refresh();
            AfterEdit();
        }
    }

    /// <summary>"Mostra tutto" / "Mostra meno" on a long page card.</summary>
    private void OnPageCardMoreClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is Button { Parent: StackPanel panel } button && panel.Children.OfType<Border>().FirstOrDefault(b => b.Classes.Contains("clamp")) is { } clamp)
        {
            var open = !clamp.Classes.Contains("open");
            clamp.Classes.Set("open", open);
            button.Content = open ? "Mostra meno" : "Mostra tutto";
        }
    }

    private void OnClosePageDetailClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => ClosePageDetail();

    private void OnPageDetailTaskClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (PageDetail.DataContext is PageCard { TaskId: { } id })
        {
            ClosePageDetail();
            _ = OpenTask(id) || NoteNotFound(id);
        }
    }

    private void OnPageDetailNoteClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (PageDetail.DataContext is PageCard { Target: { } target })
        {
            ClosePageDetail();
            if (!OpenInNotesView(target))
            {
                Shell.Open(Path.IsPathRooted(target) ? target : FullPath(target));
            }
        }
    }

    private async void OnPageCardTapped(object? sender, TappedEventArgs e)
    {
        if ((sender as Control)?.DataContext is not PageCard tapped
            || Avalonia.VisualTree.VisualExtensions.FindAncestorOfType<Button>(e.Source as Avalonia.Visual, includeSelf: true) is not null) // a button on the card
        {
            return;
        }

        if (tapped.OpensPanel)
        {
            ShowPageDetail(tapped);
            return;
        }

        if (tapped.Target is not { } target)
        {
            return;
        }

        if (target.StartsWith(PersonTarget, StringComparison.Ordinal))
        {
            await EditPersonAsync(target[PersonTarget.Length..]);
        }
        else if (target.StartsWith(ProjectTarget, StringComparison.Ordinal))
        {
            PresetRequested?.Invoke(target[ProjectTarget.Length..]); // another project of the company
        }
        else if (target.StartsWith(EpisodeTarget, StringComparison.Ordinal))
        {
            await EditEpisodeAsync(target[EpisodeTarget.Length..]);
        }
        else if (Path.IsPathRooted(target) && File.Exists(target))
        {
            Shell.Open(target); // a note outside the vault (Episodi.md in the journal)
        }
        else if (target.StartsWith(TaskTarget, StringComparison.Ordinal))
        {
            OpenTask(target[TaskTarget.Length..]); // the card on the board, selected
        }
        else if (target.StartsWith(ViewTarget, StringComparison.Ordinal))
        {
            ShowView(target[ViewTarget.Length..]); // a summary card leading to its page (Azienda → Obiettivi, Impegni…)
        }
        else if (target.StartsWith("http", StringComparison.OrdinalIgnoreCase))
        {
            Shell.Open(target);
        }
        else
        {
            OpenInNotesView(target);
        }
    }

    /// <summary>
    /// How a tool bar button looks: the page's main action ("＋ Nuova …") filled, deleting quiet until hovered, the rest
    /// secondary, so the eye goes first to what the page is for.
    /// </summary>
    private static string ButtonRole(PageButton button, PageButton? primary) =>
        button == primary ? "primary"
        : button.Label.StartsWith("🗑", StringComparison.Ordinal) || button.Action.EndsWith(":delete", StringComparison.Ordinal) ? "danger"
        : "secondary";

    private async void OnPageButtonClick(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.Tag is not string action)
        {
            return;
        }

        switch (action)
        {
            case "refresh":
                await RenderPageAsync(_view, refresh: true);
                break;
            case "week:prev":
                _weekOffset++;
                await RenderPageAsync(_view);
                break;
            case "week:recap" when _weekRecap is { } recap:
                ClaudeRequested?.Invoke(recap);
                break;
            case "week:next":
                _weekOffset = Math.Max(0, _weekOffset - 1);
                await RenderPageAsync(_view);
                break;
            case "goal:new":
                await NewGoalAsync();
                break;
            case "goal:note":
                if (NoteTitled(Goals.Note) is { } goalsNote)
                {
                    OpenInNotesView(goalsNote.RelativePath);
                }
                else
                {
                    await NewGoalAsync();
                }

                break;
            case "decision:new":
                await NewDecisionAsync();
                break;
            case "cleanup:all":
                await DeleteAllStaleAsync();
                break;
            case "risk:new":
                await NewRiskAsync();
                break;
            case "risk:premortem":
                await PremortemAsync();
                break;
            case "pending:new":
                await NewPendingAsync();
                break;
            case "notdoing:new":
                await NewNotDoingAsync();
                break;
            case "health:ritual":
                ChatCommandRequested?.Invoke("/punto");
                break;
            case "health:retro":
                ChatCommandRequested?.Invoke("/retro-gestione");
                break;
            case "health:report":
                await ExportStatusReportAsync();
                break;
            case "decide:ask":
                await DecideAskAsync();
                break;
            case "term:new":
                await NewTermAsync();
                break;
            case "person:new":
                await NewPersonAsync();
                break;
            case "person:contacted":
                await MarkContactedAsync();
                break;
            case "person:merge":
                await MergePeopleAsync();
                break;
            case "person:prepare":
                await PrepareConversationAsync();
                break;
            case "person:note" when NoteTitled(People.Note) is { } peopleNote:
                OpenInNotesView(peopleNote.RelativePath);
                break;
            case "person:note" when LoadPeople().SharedFile is { } sharedPeople:
                Shell.Open(Buddy.Core.Context.Links.Obsidian(sharedPeople)); // only the shared note: it is outside the vault, Obsidian opens it
                break;
            case "episode:new":
                await NewEpisodeAsync();
                break;
            case "episode:file":
                var episodesFile = Episodes.PathFor(_settings);
                Shell.Open(File.Exists(episodesFile) ? episodesFile : Path.GetDirectoryName(episodesFile)!);
                break;
            case "profile:new":
                ChatCommandRequested?.Invoke("/resoconto");
                break;
            case "profile:results":
                ChatCommandRequested?.Invoke("/risultati");
                break;
            case "profile:direction":
                ChatCommandRequested?.Invoke("/direzione");
                break;
            case "profile:one-to-one":
                ChatCommandRequested?.Invoke("/colloquio");
                break;
            case "profile:file":
                var reportFile = ProfileReports.PathFor(_settings);
                Shell.Open(File.Exists(reportFile) ? reportFile : Path.GetDirectoryName(reportFile)!);
                break;
            case "episode:reflect":
                ChatCommandRequested?.Invoke("/rifletti");
                break;
            case "said:new:info":
                await NewSaidAsync(SaidKind.Info);
                break;
            case "said:new:accordo":
                await NewSaidAsync(SaidKind.Accordo);
                break;
            case "said:new:impegno":
                await NewSaidAsync(SaidKind.Impegno);
                break;
            case "said:ask":
                await AskSaidAsync();
                break;
            case "said:file" when NoteTitled(Said.Note) is { } registry:
                OpenInNotesView(registry.RelativePath);
                break;
            case "said:file":
                if (await WriteAsync(() => File.WriteAllText(Said.PathFor(_settings.ProjectPath), Said.Header)))
                {
                    _vault.Refresh();
                    Reload();
                    OpenInNotesView(Said.FileName);
                }

                break;
            case "call:new":
                await NewCallAsync();
                break;
            case "call:retry":
                await RetryPendingCallsAsync();
                break;
            case CompanyMeetingAction:
                PrepareCompanyMeeting();
                break;
            case CompanyFolderAction when SharedNotes.Has(_settings):
                Shell.Open(_settings.SharedNotesPath);
                break;
            case "call:folder":
                var calls = Path.Combine(_settings.ProjectPath, CallTranscripts.Folder);
                Directory.CreateDirectory(calls);
                Shell.Open(calls);
                break;
            case "note:new" when _view.StartsWith(PagePrefix, StringComparison.Ordinal):
                await NewPageNoteAsync(_view[PagePrefix.Length..]);
                break;
            case "page:rename" when _view.StartsWith(PagePrefix, StringComparison.Ordinal):
                await RenamePageAsync(_view[PagePrefix.Length..]);
                break;
            case "page:delete" when _view.StartsWith(PagePrefix, StringComparison.Ordinal):
                await DeletePageAsync(_view[PagePrefix.Length..]);
                break;
            case "page:folder" when _view.StartsWith(PagePrefix, StringComparison.Ordinal):
                var folder = Path.Combine(_settings.ProjectPath, CustomPages.Folder, _view[PagePrefix.Length..]);
                Directory.CreateDirectory(folder);
                Shell.Open(folder);
                break;
        }
    }
}
