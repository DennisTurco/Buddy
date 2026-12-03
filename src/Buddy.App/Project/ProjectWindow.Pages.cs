using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Input;
using Avalonia.Interactivity;
using Buddy.Core.Claude;
using Buddy.Core.Mentor;
using Buddy.Core.Repo;
using Buddy.Core.Vault;

namespace Buddy.App.Project;

/// <summary>
/// The pages built from the vault and the tools around it, all shown by one generic view of cards: your own pages
/// (sub-folders of Pagine/), Decisioni, Glossario, Costi, Settimana and the open PRs. Each page is a small provider that
/// returns a <see cref="PageContent"/>; the cards open their note (or the PR in the browser) with a click.
/// </summary>
public partial class ProjectWindow
{
    /// <summary>The built-in generic pages (also in <see cref="Views"/>).</summary>
    private static readonly HashSet<string> GenericPages = ["week", "flow", "costs", "decisions", "glossary", "people", "episodes", "profile", "calls", "registry", "commitments", "prs", "aichanges"];

    private const string PagePrefix = "page:";
    private const string NewPageKey = "page:+";

    /// <summary>Weeks back from this one, for the Settimana page (‹ ›).</summary>
    private int _weekOffset;

    private (DateTime At, IReadOnlyList<PullRequestInfo> List, string? Problem)? _prs;
    private (int Offset, DateTime At, PageContent Content)? _weekCache;
    private int _pageRender;

    private static bool IsGeneric(string key) => GenericPages.Contains(key) || key.StartsWith(PagePrefix, StringComparison.Ordinal);

    private string TitleOf(string key) =>
        key.StartsWith(PagePrefix, StringComparison.Ordinal) ? key[PagePrefix.Length..] : Views.FirstOrDefault(v => v.Key == key).Title ?? key;

    /// <summary>The side bar's extra entries (the group «Le tue pagine»): your pages, then "＋ Nuova pagina…".</summary>
    private IEnumerable<NavItem> CustomPageNav() =>
        CustomPages.List(_settings.ProjectPath)
            .Select(p => new NavItem(PagePrefix + p, $"📁  {p}", CustomPages.Notes(_vault, p).Count is var n and > 0 ? n.ToString(CultureInfo.InvariantCulture) : ""))
            .Append(new NavItem(NewPageKey, "＋  Nuova pagina…", ""));

    private async Task CreatePageAsync()
    {
        var name = await Settings.Dialogs.AskAsync(this, "Nuova pagina",
            "Nome della pagina (diventa la cartella Pagine/<nome> nel vault; dentro ci metti le tue note):");
        if (name is null)
        {
            ShowView(_lastRealView);
            return;
        }

        try
        {
            var page = CustomPages.CreatePage(_settings.ProjectPath, name);
            Reload();
            ShowView(PagePrefix + page);
        }
        catch (IOException ex)
        {
            await Settings.Dialogs.ShowMessageAsync(this, ex.Message);
            ShowView(_lastRealView);
        }
    }

    private string _lastRealView = "overview";

    internal async Task RenamePageAsync(string page)
    {
        if (await Settings.Dialogs.AskAsync(this, "Rinomina pagina", "Nuovo nome della pagina:", page) is not { } name)
        {
            return;
        }

        string renamed = page;
        if (await WriteAsync(() => renamed = CustomPages.RenamePage(_settings.ProjectPath, page, name)))
        {
            _vault.Refresh();
            Reload();
            ShowView(PagePrefix + renamed);
        }
    }

    internal async Task DeletePageAsync(string page)
    {
        var count = CustomPages.Notes(_vault, page).Count;
        var what = count == 0 ? "La pagina è vuota." : $"Contiene {count} not{(count == 1 ? "a" : "e")}.";
        if (!await Settings.Dialogs.ConfirmAsync(this,
                $"Eliminare la pagina «{page}»? {what} Finisce nel cestino del vault (.trash), da cui si può recuperare.", "Elimina"))
        {
            return;
        }

        if (await WriteAsync(() => CustomPages.DeletePage(_settings.ProjectPath, page)))
        {
            _vault.Refresh();
            Reload();
            ShowView("overview");
        }
    }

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
                "prs" => PullRequestsPageAsync(filter, refresh),
                _ => null,
            };
            if (slow is { IsCompleted: false })
            {
                ShowPageLoading(true);
            }

            content = slow is not null ? await slow : key switch
            {
                "decisions" => DecisionsPage(filter),
                "glossary" => GlossaryPage(filter),
                "people" => PeoplePage(filter),
                "episodes" => EpisodesPage(filter),
                "aichanges" => AiChangesPage(filter),
                "profile" => ProfilePage(filter),
                "calls" => CallsPage(filter),
                "registry" => RegistryPage(filter),
                "commitments" => CommitmentsPage(filter),
                "costs" => CostsPage(filter),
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
            var control = new Button { Content = button.Label, Tag = button.Action, Classes = { "small", ButtonRole(button, primary) } };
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

    /// <summary>The target of a task's card on the Flusso page: a click shows it on the board.</summary>
    private const string TaskTarget = "flowtask:";

    private async void OnPageCardTapped(object? sender, TappedEventArgs e)
    {
        if ((sender as Control)?.DataContext is not PageCard { Target: { } target }
            || Avalonia.VisualTree.VisualExtensions.FindAncestorOfType<Button>(e.Source as Avalonia.Visual, includeSelf: true) is not null) // a button on the card
        {
            return;
        }

        if (target.StartsWith(PersonTarget, StringComparison.Ordinal))
        {
            await EditPersonAsync(target[PersonTarget.Length..]);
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
            case "decision:new":
                await NewDecisionAsync();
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

    // ---- Your pages -------------------------------------------------------------------------------------------

    private PageContent CustomPage(string page, string filter)
    {
        var notes = CustomPages.Notes(_vault, page)
            .Where(n => filter.Length == 0 || n.Title.Contains(filter, StringComparison.CurrentCultureIgnoreCase)
                                           || n.Content.Contains(filter, StringComparison.CurrentCultureIgnoreCase))
            .ToList();
        var cards = notes.Select(n =>
        {
            var body = CustomPages.Body(n);
            var created = CustomPages.Created(n);
            var task = Regex.Match(n.Content, @"^task:\s*(\S+)", RegexOptions.Multiline) is { Success: true } t ? t.Groups[1].Value : null;
            var chips = new List<Chip>();
            if (task is not null)
            {
                chips.Add(new Chip(task, ChipKind.Plain));
            }

            return new PageCard(n.Title, created?.ToString("d MMMM yyyy", Italian), chips,
                NoteLinks.ToMarkdown(body.Length > 600 ? body[..600] + " …" : body), n.RelativePath, "#B99BF5");
        }).ToList();
        return new PageContent(
            $"{notes.Count} not{(notes.Count == 1 ? "a" : "e")} in {CustomPages.Folder}/{page} · click su una nota per leggerla o modificarla",
            null, cards,
            [
                new PageButton("＋ Nuova nota", "note:new", "Scrivi una nota in questa pagina (titolo e testo, in markdown)"),
                new PageButton("📂 Apri la cartella", "page:folder"),
                new PageButton("✏ Rinomina", "page:rename", "Cambia il nome della pagina (e della sua cartella)"),
                new PageButton("🗑 Elimina", "page:delete", "Sposta la pagina e le sue note nel cestino del vault (.trash)"),
            ],
            filter.Length > 0 ? "Nessuna nota corrisponde alla ricerca." : "Ancora nessuna nota: aggiungine una con «＋ Nuova nota».");
    }

    private async Task NewPageNoteAsync(string page)
    {
        var values = await Settings.Dialogs.FormAsync(this, $"Nuova nota in «{page}»",
            new Settings.Dialogs.Field("Titolo", Required: true),
            new Settings.Dialogs.Field("Testo (markdown; Ctrl+Invio per salvare)", Multiline: true));
        if (values is null)
        {
            return;
        }

        if (await WriteAsync(() => CustomPages.CreateNote(_settings.ProjectPath, page, values[0], values[1])))
        {
            AfterEdit();
        }
    }

    /// <summary>A card title from markdown: no bold or code marks, cut at a word near <paramref name="max"/> characters.</summary>
    private static string PlainTitle(string markdown, int max)
    {
        var text = Regex.Replace(markdown, @"\*\*|__|`|\[\[|\]\]", "").Trim();
        if (text.Length <= max)
        {
            return text;
        }

        var cut = text.LastIndexOf(' ', max);
        return text[..(cut > max / 2 ? cut : max)].TrimEnd(',', ';', ':', ' ') + "…";
    }

    // ---- Decisioni ------------------------------------------------------------------------------------------

    private VaultNote? NoteTitled(string title) =>
        _vault.Notes.Where(n => n.Title.Equals(title, StringComparison.OrdinalIgnoreCase)).OrderBy(n => n.RelativePath.Length).FirstOrDefault();

    private PageContent DecisionsPage(string filter)
    {
        var note = NoteTitled(Decisions.Note);
        var all = note is null ? [] : Decisions.Parse(note.Content, _settings.TaskIdPattern);
        var shown = all.Where(d => filter.Length == 0 || d.Raw.Contains(filter, StringComparison.CurrentCultureIgnoreCase)).ToList();
        var cards = shown.Select(d => new PageCard(
            PlainTitle(d.What, 140),
            d.Date?.ToString("d MMMM yyyy", Italian),
            d.TaskId is null ? [] : [new Chip(d.TaskId, ChipKind.Plain)],
            NoteLinks.ToMarkdown((PlainTitle(d.What, 140).EndsWith('…') ? d.What + "\n\n" : "") + (d.Why is null ? "" : $"**Perché:** {d.Why}")),
            note?.RelativePath,
            "#F2B544")).ToList();
        var tasks = all.Where(d => d.TaskId is not null).Select(d => d.TaskId).Distinct().Count();
        return new PageContent(
            note is null ? "Nel vault non c'è ancora la nota «Decisioni»: la crea il primo «Registra decisione»."
                : $"{all.Count} decisioni su {tasks} task · le scelte fatte e perché, che Claude non deve contraddire",
            null, cards,
            [new PageButton("＋ Registra decisione", "decision:new", "Una riga in Decisioni.md: cosa, perché e il task")],
            filter.Length > 0 ? "Nessuna decisione corrisponde alla ricerca." : "Nessuna decisione registrata.");
    }

    private async Task NewDecisionAsync()
    {
        var task = (_selected?.Item.Id) ?? "";
        var values = await Settings.Dialogs.FormAsync(this, "Registra una decisione",
            new Settings.Dialogs.Field("Cosa si è deciso", Required: true, Multiline: true),
            new Settings.Dialogs.Field("Perché (il motivo, chi l'ha deciso)", Multiline: true),
            new Settings.Dialogs.Field("Task (es. NUSR-2367, facoltativo)", task));
        if (values is null)
        {
            return;
        }

        var line = Decisions.Format(DateOnly.FromDateTime(DateTime.Today), values[0], values[1], values[2].Length > 0 ? values[2].ToUpperInvariant() : null);
        var path = NoteTitled(Decisions.Note) is { } note ? FullPath(note.RelativePath) : FullPath(Decisions.Note + ".md");
        if (await WriteAsync(() =>
            {
                if (!File.Exists(path))
                {
                    File.WriteAllText(path, $"# Decisioni\n\nScelte fatte e perché.\n\n## {Decisions.Section}\n\n");
                }

                VaultWriter.InsertItemFirst(path, Decisions.Section, line);
            }))
        {
            AfterEdit();
        }
    }

    // ---- Glossario ------------------------------------------------------------------------------------------

    private PageContent GlossaryPage(string filter)
    {
        var note = NoteTitled(Glossary.Note);
        var terms = note is null ? [] : Glossary.Parse(note.Content);
        var others = _vault.Notes.Where(n => note is null || n.RelativePath != note.RelativePath).ToList();
        var cards = terms
            .Where(t => filter.Length == 0 || t.Term.Contains(filter, StringComparison.CurrentCultureIgnoreCase)
                                           || t.Meaning.Contains(filter, StringComparison.CurrentCultureIgnoreCase))
            .Select(t =>
            {
                var pattern = new Regex($@"(?<!\w){Regex.Escape(t.Term)}(?!\w)", RegexOptions.IgnoreCase);
                var usedIn = others.Where(n => pattern.IsMatch(n.Content)).Select(n => n.Title).ToList();
                var chips = new List<Chip> { new(usedIn.Count == 0 ? "non citato nelle note" : $"in {usedIn.Count} not{(usedIn.Count == 1 ? "a" : "e")}", usedIn.Count == 0 ? ChipKind.Warm : ChipKind.Plain) };
                var markdown = t.Meaning + (usedIn.Count == 0 ? "" : $"\n\nCitato in: {string.Join(", ", usedIn.Take(6).Select(u => $"[[{u}]]"))}{(usedIn.Count > 6 ? "…" : "")}");
                var target = t.Links.Select(NoteTitled).OfType<VaultNote>().FirstOrDefault()?.RelativePath ?? note?.RelativePath;
                return new PageCard(t.Term, null, chips, NoteLinks.ToMarkdown(markdown), target, "#7FD1AE");
            }).ToList();
        return new PageContent(
            note is null ? "Nel vault non c'è ancora la nota «Glossario»: la crea il primo «Nuovo termine»."
                : $"{terms.Count} termini del progetto con il loro significato · click per la nota collegata",
            null, cards,
            [new PageButton("＋ Nuovo termine", "term:new", "Una riga in Glossario.md: termine e significato")],
            filter.Length > 0 ? "Nessun termine corrisponde alla ricerca." : "Glossario vuoto.");
    }

    private async Task NewTermAsync()
    {
        var values = await Settings.Dialogs.FormAsync(this, "Nuovo termine del glossario",
            new Settings.Dialogs.Field("Termine", Required: true),
            new Settings.Dialogs.Field("Significato (anche [[Nota collegata]])", Required: true, Multiline: true));
        if (values is null)
        {
            return;
        }

        var path = NoteTitled(Glossary.Note) is { } note ? FullPath(note.RelativePath) : FullPath(Glossary.Note + ".md");
        if (await WriteAsync(() =>
            {
                if (!File.Exists(path))
                {
                    File.WriteAllText(path, Glossary.Template);
                }

                VaultWriter.AppendItem(path, Glossary.Section, Glossary.Format(values[0], values[1]));
            }))
        {
            AfterEdit();
        }
    }

    // ---- Persone ----------------------------------------------------------------------------------------------

    private PageContent PeoplePage(string filter)
    {
        var note = NoteTitled(People.Note);
        var people = note is null ? [] : People.Parse(note.Content);
        if (note is not null && people.Any(p => p.Id.Length == 0))
        {
            // Once per note: everyone gets a stable id (the vault watcher then shows the note as written).
            try
            {
                People.EnsureIds(FullPath(note.RelativePath));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Read-only or busy: the ids are written at the next edit.
            }
        }

        var others = _vault.Notes.Where(n => note is null || n.RelativePath != note.RelativePath).ToList();
        var onCards = _board is null ? [] : People.OnCards(_board, people);
        var episodes = Episodes.Read(Episodes.PathFor(_settings));
        var said = Said.All(_vault, _settings.ProjectPath); // the registry and the calls: what each one said or owes
        var duplicates = People.LikelyDuplicates(people);
        var cards = people
            .Where(p => filter.Length == 0 || p.Raw.Contains(filter, StringComparison.CurrentCultureIgnoreCase))
            .Select(p =>
            {
                var theirs = onCards.Where(c => c.Person == p).ToList();
                // Full name or nickname: a first name alone would count every namesake.
                var pattern = new Regex($@"(?<!\w)(?:{string.Join("|", p.Nicknames.Prepend(p.Name).Select(Regex.Escape))})(?!\w)", RegexOptions.IgnoreCase);
                var citedIn = others.Where(n => pattern.IsMatch(n.Content)).Select(n => n.Title).ToList();
                var today = DateOnly.FromDateTime(DateTime.Today);
                var chips = new List<Chip>
                {
                    new("👥 " + p.LastContactLabel(today),
                        theirs.Any(c => c.Column.Key == "attesa") && (p.LastContact is not { } last || today.DayNumber - last.DayNumber >= People.StaleContactDays)
                            ? ChipKind.Warm
                            : ChipKind.Plain),
                };
                if (p.Relationship.Length > 0)
                {
                    chips.Add(new Chip($"🤝 {p.Relationship}", p.Relationship switch
                    {
                        "ottimo" or "buono" => ChipKind.Good,
                        "delicato" => ChipKind.Warm,
                        "critico" => ChipKind.Hot,
                        _ => ChipKind.Plain,
                    }));
                }

                var lived = Episodes.Involving(episodes, p);
                var theirSaid = SaidBy(said, p);
                var owes = theirSaid.Where(e => e.IsOpenCommitment).ToList();
                if (owes.Count > 0)
                {
                    chips.Add(new Chip($"✅ ti deve {owes.Count} cos{(owes.Count == 1 ? "a" : "e")}", owes.Any(e => e.IsLate(today)) ? ChipKind.Hot : ChipKind.Warm));
                }

                if (lived.Count > 0)
                {
                    chips.Add(new Chip($"📓 {lived.Count} episod{(lived.Count == 1 ? "io" : "i")}", ChipKind.Plain));
                }

                if (theirs.Count > 0)
                {
                    chips.Add(new Chip($"👤 {theirs.Count} card", theirs.Any(c => c.Column.Key == "attesa") ? ChipKind.Warm : ChipKind.Plain));
                }

                if (citedIn.Count > 0)
                {
                    chips.Add(new Chip($"in {citedIn.Count} not{(citedIn.Count == 1 ? "a" : "e")}", ChipKind.Plain));
                }

                if (p.Notes.Length == 0)
                {
                    chips.Add(new Chip("senza note su quando sentirla", ChipKind.Warm));
                }

                var twins = duplicates.Where(d => d.First == p || d.Second == p).Select(d => d.First == p ? d.Second : d.First).ToList();
                if (twins.Count > 0)
                {
                    chips.Add(new Chip("🔗 forse è anche " + string.Join(", ", twins.Select(t => t.Name)), ChipKind.Warm));
                }

                var body = new StringBuilder();
                // A list stays a list (each line an item); a single line is inline after its label.
                void Section(string? label, string value)
                {
                    if (value.Length == 0)
                    {
                        return;
                    }

                    var text = People.IsList(value) ? People.AsList(value) : value;
                    body.AppendLine(label is null ? text : People.IsList(value) ? $"**{label}:**\n\n{text}" : $"**{label}:** {text}").AppendLine();
                }

                Section(null, p.Description);
                Section("Come comunicare", p.Communication);
                Section("Note", p.Notes);
                if (Episodes.LessonLine(episodes, p) is { Length: > 0 } lesson)
                {
                    body.AppendLine(lesson).AppendLine();
                }

                if (owes.Count > 0)
                {
                    Section("Ti deve", string.Join("\n", owes.Take(4).Select(e => $"- {(e.IsLate(today) ? "⚠ " : "")}{(e.Due is { } due ? $"entro {due.ToString("d MMM", Italian)} · " : "")}{e.Text}")));
                }

                var recent = theirSaid.Where(e => !e.IsOpenCommitment).Take(3).ToList();
                if (recent.Count > 0)
                {
                    Section("Ultime cose dette", string.Join("\n", recent.Select(e => $"- {e.Date.ToString("d MMM", Italian)} · *{e.KindWord}* · {e.Text}")));
                }

                if (lived.Count > 0)
                {
                    Section("Ultimi episodi", string.Join("\n", lived.Take(3).Select(e => $"- {e.Date.ToString("d MMM", Italian)} · {e.Title}")));
                }

                if (theirs.Count > 0)
                {
                    body.AppendLine("**Card:** " + string.Join(", ", theirs.Select(c =>
                        $"{(c.Item.Id ?? PlainTitle(c.Item.Title, 40)).Replace("`", "")} ({c.Column.Title})"))).AppendLine();
                }

                if (citedIn.Count > 0)
                {
                    body.AppendLine($"Citata in: {string.Join(", ", citedIn.Take(6).Select(c => $"[[{c}]]"))}{(citedIn.Count > 6 ? "…" : "")}");
                }

                return new PageCard(p.Display, p.Role.Length > 0 ? p.Role : null, chips, NoteLinks.ToMarkdown(body.ToString().TrimEnd()),
                    PersonTarget + p.Name, "#E39BC4")
                {
                    Actions = [new PageCardAction("🧠 Cosa ci siamo detti", $"Claude riassume cosa ti sei detto con {p.Name}: accordi, impegni aperti, decisioni, con le fonti",
                        Buddy.Core.Vault.SaidQuery.Prompt($"Cosa ci siamo detti con {p.Name}? Accordi, impegni aperti (suoi e miei), decisioni e cose utili da ricordare, dalla più recente.",
                            said, CallTranscripts.List(_vault), people, _settings.Mentor.UserName, _settings.ProjectPath, today)),
                        new PageCardAction("🏷 Alias…", $"Aggiungi altri nomi con cui compare {p.Name}: soprannomi, utente GitHub, nickname", "") { Local = PersonAliasAction + p.Name },
                        new PageCardAction("🔗 Unisci…", $"{p.Name} è scritta due volte? Scegli l'altra scheda: diventa un alias di questa e le informazioni si uniscono", "")
                            { Local = PersonMergeAction + p.Name }],
                };
            }).ToList();
        return new PageContent(
            note is null ? "Nel vault non c'è ancora la nota «Persone»: la crea la prima «Nuova persona»."
                : $"{people.Count} persone del progetto · click su una persona per modificarla · chiedi al Buddy «con chi parlo di …?»",
            null, cards,
            [
                new PageButton("＋ Nuova persona", "person:new", "Una scheda in Persone.md: nome, soprannome, compito, descrizione e note"),
                new PageButton("🗣 Prepara conversazione…", "person:prepare",
                    "Come impostare una conversazione con una persona e la bozza del primo messaggio (anche /prepara in chat)"),
                new PageButton("🔗 Unisci persone…", "person:merge", "Due schede della stessa persona (nome, utente GitHub, soprannome): una diventa alias dell'altra"),
                new PageButton("✅ Ho sentito…", "person:contacted", "Segna che oggi hai sentito una persona (anche /sentita nome in chat)"),
                new PageButton("📄 Apri la nota", "person:note", "La nota Persone.md così com'è scritta nel vault"),
            ],
            filter.Length > 0 ? "Nessuna persona corrisponde alla ricerca." : "Ancora nessuna persona: aggiungine una con «＋ Nuova persona».");
    }

    /// <summary>The form of a person, empty for a new one or filled in to edit; null when cancelled.</summary>
    internal Func<PersonFields?, Task<PersonFields?>>? ShowPersonForm { get; set; }

    private async Task<PersonFields?> PersonFormAsync(PersonFields? person)
    {
        if (ShowPersonForm is { } stub)
        {
            return await stub(person); // tests
        }

        var values = await Settings.Dialogs.FormAsync(this, person is null ? "Nuova persona" : $"Modifica «{person.Name}»",
            new Settings.Dialogs.Field("Nome", person?.Name ?? "", Required: true),
            new Settings.Dialogs.Field("Soprannomi e alias (come la chiamate, utente GitHub, nickname…; separati da virgola)", person?.Nicknames ?? ""),
            new Settings.Dialogs.Field("Compito (ruolo nel progetto, es. product owner, DBA, tester)", person?.Role ?? ""),
            new Settings.Dialogs.Field("Descrizione (di cosa si occupa, per cosa sentirla)", person?.Description ?? "", Multiline: true, Height: 80),
            new Settings.Dialogs.Field("Rapporto (cosa serve per lavorarci bene, non un giudizio sulla persona)", person?.Relationship ?? "",
                Choices: People.Relationships),
            new Settings.Dialogs.Field("Come comunicare (cosa funziona: per iscritto, brevi, con i dati, orari…)", person?.Communication ?? "",
                Multiline: true, Height: 80),
            new Settings.Dialogs.Field("Note (quando contattarla, cosa chiederle; Ctrl+Invio per salvare)", person?.Notes ?? "", Multiline: true, Height: 100));
        return values is null ? null : new PersonFields(values[0], values[1], values[2], values[3], values[6], values[4], values[5], person?.LastContact);
    }

    private async Task NewPersonAsync()
    {
        if (await PersonFormAsync(null) is not { } person)
        {
            return;
        }

        var path = NoteTitled(People.Note) is { } note ? FullPath(note.RelativePath) : FullPath(People.Note + ".md");
        if (await WriteAsync(() => People.Add(path, People.Format(person))))
        {
            AfterEdit();
        }
    }

    /// <summary>
    /// "✏ Modifica…": the same form, filled in; the person's section is rewritten (the date of the last contact kept).
    /// With the page filtered down to one person (e.g. from Ctrl+K) that one, otherwise it asks who.
    /// </summary>
    internal async Task EditPersonAsync(string? name = null)
    {
        if (NoteTitled(People.Note) is not { } note)
        {
            await Settings.Dialogs.ShowMessageAsync(this, "Aggiungi prima qualcuno con «＋ Nuova persona».");
            return;
        }

        var people = People.Parse(note.Content);
        var filter = Filter.Text?.Trim() ?? "";
        var shown = people.Where(p => filter.Length == 0 || p.Raw.Contains(filter, StringComparison.CurrentCultureIgnoreCase)).ToList();
        name ??= shown.Count == 1 ? shown[0].Name
            : await Settings.Dialogs.AskAsync(this, "Modifica persona",
                "Chi vuoi modificare? (nome o soprannome)\nPersone: " + string.Join(", ", people.Select(p => p.Nicknames.Count > 0 ? p.Nicknames[0] : p.Name)) + ".");
        if (string.IsNullOrWhiteSpace(name))
        {
            return;
        }

        if (People.Find(people, name) is not { } person)
        {
            await Settings.Dialogs.ShowMessageAsync(this, $"Nelle Persone non trovo «{name.Trim()}».");
            return;
        }

        if (await PersonFormAsync(person.Fields) is not { } edited)
        {
            return;
        }

        if (await WriteAsync(() => People.Update(FullPath(note.RelativePath), person.Id.Length > 0 ? person.Id : person.Name, edited, expected: person.Raw)))
        {
            if (filter.Equals(person.Name, StringComparison.CurrentCultureIgnoreCase) && edited.Name.Trim() != person.Name)
            {
                Filter.Text = edited.Name.Trim(); // renamed while the page showed just them: keep showing them
            }

            AfterEdit();
        }
    }

    /// <summary>Card buttons of a person: "person:alias:Name" adds aliases, "person:merge:Name" joins a duplicate into them.</summary>
    private const string PersonAliasAction = "person:alias:";

    private const string PersonMergeAction = "person:merge:";

    /// <summary>"🏷 Alias…": more names the person goes by, added to their nicknames (so they are recognised and not added again).</summary>
    private async Task AddPersonAliasesAsync(string name)
    {
        if (NoteTitled(People.Note) is not { } note || People.Find(People.Parse(note.Content), name) is not { } person)
        {
            return;
        }

        var aliases = await Settings.Dialogs.AskAsync(this, $"Alias di {person.Name}",
            "Altri nomi con cui compare (soprannome, utente GitHub, nickname nelle call…), separati da virgola."
            + (person.Nicknames.Count > 0 ? $"\nHa già: {string.Join(", ", person.Nicknames)}." : ""));
        if (string.IsNullOrWhiteSpace(aliases))
        {
            return;
        }

        if (await WriteAsync(() => People.AddAliases(FullPath(note.RelativePath), person.Name, aliases)))
        {
            AfterEdit();
        }
    }

    /// <summary>
    /// "🔗 Unisci…": two cards of the same person become one. The one kept is <paramref name="keep"/> (from its card) or
    /// the first chosen; the other is chosen from the list, the likely duplicates first. Asks before writing.
    /// </summary>
    private async Task MergePeopleAsync(string? keep = null)
    {
        if (NoteTitled(People.Note) is not { } note)
        {
            await Settings.Dialogs.ShowMessageAsync(this, "Aggiungi prima qualcuno con «＋ Nuova persona».");
            return;
        }

        var people = People.Parse(note.Content);
        if (people.Count < 2)
        {
            await Settings.Dialogs.ShowMessageAsync(this, "Servono almeno due persone per unirle.");
            return;
        }

        var duplicates = People.LikelyDuplicates(people);
        bool Twins(Person p, Person? of) => of is null
            ? duplicates.Any(d => d.First == p || d.Second == p)
            : duplicates.Any(d => (d.First == p && d.Second == of) || (d.First == of && d.Second == p));
        IReadOnlyList<Settings.Dialogs.Choice> Ordered(Person? of) =>
            people.Where(p => p != of)
                .OrderBy(p => Twins(p, of) ? 0 : 1)
                .Select(p => new Settings.Dialogs.Choice(p.Display, (Twins(p, of) ? "forse doppione · " : "") + p.Role, p.Name))
                .ToList();

        keep ??= await Settings.Dialogs.PickAsync(this, "Unisci persone", "Quale scheda tieni? (il suo nome resta quello principale)", Ordered(null));
        if (keep is null || People.Find(people, keep) is not { } kept)
        {
            return;
        }

        var other = await Settings.Dialogs.PickAsync(this, "Unisci persone",
            $"Quale scheda è sempre {kept.Name}? Il suo nome e i suoi soprannomi diventano alias di {kept.Name}, le informazioni si uniscono e la sua scheda sparisce.",
            Ordered(kept));
        if (other is null || People.Find(people, other) is not { } duplicate)
        {
            return;
        }

        if (!await Settings.Dialogs.ConfirmAsync(this,
                $"Unisco «{duplicate.Display}» in «{kept.Display}»?\n\n«{duplicate.Name}» diventa un alias di {kept.Name}; descrizione, note e come comunicare si sommano "
                + $"e la scheda di {duplicate.Name} viene tolta dalla nota Persone.", "Unisci"))
        {
            return;
        }

        if (await WriteAsync(() => People.Merge(FullPath(note.RelativePath), kept.Id.Length > 0 ? kept.Id : kept.Name,
                duplicate.Id.Length > 0 ? duplicate.Id : duplicate.Name, kept.Raw, duplicate.Raw)))
        {
            AfterEdit();
        }
    }

    /// <summary>"🗣 Prepara conversazione…": who and about what, then /prepara in the chat (Claude answers there).</summary>
    private async Task PrepareConversationAsync()
    {
        var people = NoteTitled(People.Note) is { } note ? People.Parse(note.Content) : [];
        var filter = Filter.Text?.Trim() ?? "";
        var shown = people.Where(p => filter.Length > 0 && p.Raw.Contains(filter, StringComparison.CurrentCultureIgnoreCase)).ToList();
        var text = await Settings.Dialogs.AskAsync(this, "Prepara una conversazione",
            "Con chi e di cosa? (es. «Chicca rilascio di venerdì»)\nPersone: "
            + string.Join(", ", people.Select(p => p.Nicknames.Count > 0 ? p.Nicknames[0] : p.Name)) + ".",
            shown.Count == 1 ? (shown[0].Nicknames.Count > 0 ? shown[0].Nicknames[0] : shown[0].Name) + " " : "");
        if (!string.IsNullOrWhiteSpace(text))
        {
            ChatCommandRequested?.Invoke($"/prepara {text.Trim()}");
        }
    }

    private async Task MarkContactedAsync()
    {
        if (NoteTitled(People.Note) is not { } note)
        {
            await Settings.Dialogs.ShowMessageAsync(this, "Aggiungi prima qualcuno con «＋ Nuova persona».");
            return;
        }

        var people = People.Parse(note.Content);
        var name = await Settings.Dialogs.AskAsync(this, "Ho sentito…",
            "Chi hai sentito oggi? (nome o soprannome)\nPersone: " + string.Join(", ", people.Select(p => p.Nicknames.Count > 0 ? p.Nicknames[0] : p.Name)) + ".");
        if (string.IsNullOrWhiteSpace(name))
        {
            return;
        }

        Person? marked = null;
        if (await WriteAsync(() => marked = People.MarkContacted(FullPath(note.RelativePath), name, DateOnly.FromDateTime(DateTime.Today))))
        {
            if (marked is null)
            {
                await Settings.Dialogs.ShowMessageAsync(this, $"Nelle Persone non trovo «{name.Trim()}».");
                return;
            }

            AfterEdit();
        }
    }

    // ---- Episodi ----------------------------------------------------------------------------------------------

    private PageContent EpisodesPage(string filter)
    {
        var path = Episodes.PathFor(_settings);
        var episodes = Episodes.Read(path);
        var cards = episodes
            .Where(e => filter.Length == 0 || e.Raw.Contains(filter, StringComparison.CurrentCultureIgnoreCase))
            .Select(e =>
            {
                var chips = e.People.Select(p => new Chip($"👤 {p}", ChipKind.Plain)).ToList();
                if (e.Changes.Count > 0)
                {
                    chips.Add(new Chip($"✏ {e.Changes.Count} modific{(e.Changes.Count == 1 ? "a" : "he")} alle schede", ChipKind.Warm));
                }

                var body = new StringBuilder();
                void Section(string label, string value)
                {
                    if (value.Length > 0)
                    {
                        body.AppendLine(People.IsList(value) ? $"**{label}:**\n\n{People.AsList(value)}" : $"**{label}:** {value}").AppendLine();
                    }
                }

                Section("Cosa è successo", e.Facts);
                Section("Come ho reagito", e.Reaction);
                Section("Com'è finita", e.Outcome);
                Section("Su di me", e.AboutMe);
                Section("💡 Da ricordare", e.Lesson);
                if (e.Changes.Count > 0)
                {
                    Section("Modifiche alle schede", string.Join("\n", e.Changes.Select(c => "- " + c)));
                }

                // Screenshots (![[…]]) are found in the episodes' folder, where the form saved them.
                return new PageCard(e.Title, e.Date.ToString("dddd d MMMM yyyy", Italian), chips,
                    NoteLinks.ToMarkdown(body.ToString().TrimEnd(), EpisodesFolder, EpisodesFolder), EpisodeTarget + e.Key, "#C9A86A")
                {
                    // The local model goes back over it with questions, in the chat; nothing leaves the PC.
                    Actions = [new PageCardAction("🧭 Riflettiamo", "Il modello locale ti fa qualche domanda, una alla volta, per capire cosa c'era sotto e come superarlo", "")
                        { Local = ChatCommandAction + "/rifletti " + e.Key }],
                };
            }).ToList();
        var where = string.IsNullOrWhiteSpace(_settings.Mentor.JournalPath) ? "nella cartella del progetto" : "nel tuo diario";
        return new PageContent(
            $"{episodes.Count} episodi · in {Episodes.FileName} {where}, privati · dopo ogni episodio l'AI aggiorna le schede delle Persone (se è importante) o te lo propone",
            null, cards,
            [
                new PageButton("＋ Nuovo episodio", "episode:new", "Cosa è successo, con chi, come hai reagito e com'è finita (anche /episodio testo in chat)"),
                new PageButton("📄 Apri il file", "episode:file", $"{Episodes.FileName} così com'è scritto"),
                new PageButton("🧭 Cosa si ripete?", "episode:reflect", "Il modello locale legge gli ultimi episodi e ti aiuta a capire cosa torna (persone, reazioni, situazioni)"),
            ],
            filter.Length > 0 ? "Nessun episodio corrisponde alla ricerca." : "Ancora nessun episodio: raccontane uno con «＋ Nuovo episodio» o con /episodio in chat.");
    }

    /// <summary>The folder of Episodi.md (the journal, or the project): its images go in its Allegati folder.</summary>
    private string EpisodesFolder => Path.GetDirectoryName(Path.GetFullPath(Episodes.PathFor(_settings)))!;

    /// <summary>The form of an episode, empty for a new one or filled in to edit; null when cancelled (tests set it).</summary>
    internal Func<Episode?, Task<Episode?>>? ShowEpisodeForm { get; set; }

    /// <summary>The target of an episode's card on the Episodi page: a click opens its form, not the file.</summary>
    private const string EpisodeTarget = "episode:";

    private async Task<Episode?> EpisodeFormAsync(Episode? episode)
    {
        if (ShowEpisodeForm is { } stub)
        {
            return await stub(episode);
        }

        var people = NoteTitled(People.Note) is { } note ? People.Parse(note.Content) : [];
        var names = people.Count == 0 ? "" : " — " + string.Join(", ", people.Select(p => p.Nicknames.Count > 0 ? p.Nicknames[0] : p.Name));
        // Screenshots (a chat, an email…) pasted with Ctrl+V or dropped: saved next to Episodi.md, in its Allegati folder.
        var folder = EpisodesFolder;
        void Images(TextBox box) => EnableImages(box, folder);
        var values = await Settings.Dialogs.FormAsync(this, episode is null ? "Nuovo episodio" : $"Episodio «{episode.Title}»",
            new Settings.Dialogs.Field("Quando (AAAA-MM-GG, «oggi», «ieri», «lunedì»…)", episode?.Date.ToString("yyyy-MM-dd") ?? "oggi"),
            new Settings.Dialogs.Field("Titolo (in breve)", episode?.Title ?? "", Required: true),
            new Settings.Dialogs.Field("Persone coinvolte (separate da virgola)" + names, string.Join(", ", episode?.People ?? [])),
            new Settings.Dialogs.Field("Cosa è successo (solo i fatti; Ctrl+V incolla anche uno screenshot)", episode?.Facts ?? "", Multiline: true,
                Required: true, Height: 110, Prepare: Images),
            new Settings.Dialogs.Field("Come ho reagito, come mi sono sentito", episode?.Reaction ?? "", Multiline: true, Height: 80, Prepare: Images),
            new Settings.Dialogs.Field("Com'è finita; cosa rifarei diversamente", episode?.Outcome ?? "", Multiline: true, Height: 80, Prepare: Images));
        if (values is null)
        {
            return null;
        }

        var today = DateOnly.FromDateTime(DateTime.Today);
        var when = values[0].Trim().ToLowerInvariant() switch
        {
            "" or "oggi" => today,
            "ieri" => today.AddDays(-1),
            var text => Reminders.ParseDay(text, today) is { } day ? (day > today ? day.AddDays(-7) : day) : episode?.Date ?? today, // "lunedì": the last one
        };
        var named = values[2].Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(n => People.Find(people, n)?.Name ?? n).Distinct().ToList();

        // Editing keeps what the analysis wrote (Su di me, the changes made to the cards).
        return new Episode(when, values[1].Trim(), named, values[3], values[4], values[5], episode?.AboutMe ?? "", episode?.Changes ?? [],
            Lesson: episode?.Lesson ?? "");
    }

    /// <summary>
    /// "＋ Nuovo episodio": the form, then the episode is saved and the chat analyses it (/episodio-analizza): the cards of
    /// the people involved change at once for a macroscopic event, otherwise the changes are proposed there.
    /// </summary>
    internal async Task NewEpisodeAsync()
    {
        if (await EpisodeFormAsync(null) is not { } episode)
        {
            return;
        }

        Episode? saved = null;
        if (await WriteAsync(() => saved = Episodes.Add(Episodes.PathFor(_settings), episode)) && saved is not null)
        {
            ChatCommandRequested?.Invoke($"/episodio-analizza {saved.Key}");
            Reload();
        }
    }

    /// <summary>
    /// A click on an episode: its form, filled in. Saved in place; when what happened (facts, reaction, outcome) changed,
    /// the chat analyses it again (a change already on a card is not made twice).
    /// </summary>
    internal async Task EditEpisodeAsync(string key)
    {
        var path = Episodes.PathFor(_settings);
        if (Episodes.Read(path).FirstOrDefault(e => e.Key == key) is not { } episode)
        {
            await Settings.Dialogs.ShowMessageAsync(this, $"L'episodio «{key}» non è più in {Episodes.FileName}: la nota è cambiata.");
            return;
        }

        if (await EpisodeFormAsync(episode) is not { } edited)
        {
            return;
        }

        if (edited.Key != episode.Key && Episodes.Read(path).Any(e => e.Key.Equals(edited.Key, StringComparison.CurrentCultureIgnoreCase)))
        {
            await Settings.Dialogs.ShowMessageAsync(this, $"C'è già un episodio «{edited.Key}»: cambia il titolo.");
            return;
        }

        Episode? saved = null;
        if (await WriteAsync(() => saved = Episodes.Update(path, episode.Key, current =>
                // Changed while the form was open (the mentor's analysis or reflection, Obsidian): not overwritten.
                current.Raw.ReplaceLineEndings("\n").Trim() == episode.Raw.ReplaceLineEndings("\n").Trim()
                    ? edited
                    : throw new VaultConflictException(Episodes.FileName))) && saved is not null)
        {
            if (edited.Facts != episode.Facts || edited.Reaction != episode.Reaction || edited.Outcome != episode.Outcome
                || !edited.People.SequenceEqual(episode.People))
            {
                ChatCommandRequested?.Invoke($"/episodio-analizza {saved.Key}");
            }

            Reload();
        }
    }

    // ---- Il mio profilo -----------------------------------------------------------------------------------------

    private static readonly Avalonia.Media.Color Lilac = Avalonia.Media.Color.Parse("#B99BF5");
    private static readonly Avalonia.Media.Color Grey = Avalonia.Media.Color.Parse("#A0A4B8");
    private static readonly Avalonia.Media.Color Green = Avalonia.Media.Color.Parse("#7BC47F");
    private static readonly Avalonia.Media.Color Amber = Avalonia.Media.Color.Parse("#E0B05C");
    private static readonly Avalonia.Media.Color Red = Avalonia.Media.Color.Parse("#E8857A");
    private static readonly Avalonia.Media.Color Blue = Avalonia.Media.Color.Parse("#7FA7E8");
    private static readonly Avalonia.Media.Color Teal = Avalonia.Media.Color.Parse("#5CC2C7");
    private static readonly Avalonia.Media.Color Pink = Avalonia.Media.Color.Parse("#D98BC8");

    /// <summary>
    /// The latest report of the mentor (Resoconto.md, in the journal): the portrait and the marks with how they moved on
    /// top; then the charts (the marks as a radar and over time, mood and hours from Andamento.md, the episodes month by
    /// month, the relationships with the people, the interventions' balance); then strengths, things to improve, next
    /// steps, one card per intervention, the skills from the pills.
    /// </summary>
    private PageContent ProfilePage(string filter)
    {
        var path = ProfileReports.PathFor(_settings);
        var reports = ProfileReports.Read(path);
        var report = reports.Count > 0 ? reports[0] : null;
        var previous = reports.Count > 1 ? reports[1] : null;
        var journal = _settings.Mentor.JournalPath ?? "";
        PageButton[] buttons =
        [
            new PageButton("＋ Nuovo resoconto", "profile:new", "Il mentore rilegge diario, profilo ed episodi e ti dà un resoconto con i voti (anche /resoconto in chat)"),
            new PageButton("📄 Apri il file", "profile:file", $"{ProfileReports.FileName} così com'è scritto, con i resoconti precedenti"),
        ];

        var header = new StringBuilder();
        if (report is not null)
        {
            if (report.Summary.Length > 0)
            {
                header.AppendLine(report.Summary).AppendLine();
            }

            if (report.Since.Length > 0)
            {
                header.AppendLine($"**Rispetto al {previous?.Date.ToString("d MMMM", Italian) ?? "resoconto precedente"}:** {report.Since}").AppendLine();
            }

            if (report.Average is { } average)
            {
                var line = $"*Media dei voti {average.ToString("0.0", Italian)}/10";
                if (previous?.Average is { } before)
                {
                    line += $" (il {previous.Date.ToString("d MMMM", Italian)} era {before.ToString("0.0", Italian)})";
                }

                header.AppendLine(line + ". Sono ipotesi dai fatti del diario, non giudizi: se non ti ritrovi, correggi il file.*");
            }
        }

        var charts = filter.Length == 0 ? ProfileCharts(reports, journal) : [];

        bool Matches(string text) => filter.Length == 0 || text.Contains(filter, StringComparison.CurrentCultureIgnoreCase);
        var cards = new List<PageCard>();
        void ListCard(string title, string? subtitle, IReadOnlyList<string> items, string accent)
        {
            var shown = items.Where(Matches).ToList();
            if (shown.Count > 0)
            {
                cards.Add(new PageCard(title, subtitle, [], string.Join("\n", shown.Select(i => "- " + i)), path, accent));
            }
        }

        if (report is not null)
        {
            // Why each mark: the evidence the mentor read, how many facts it rests on, how it moved since last time. A
            // mark on fewer than MinEvidence facts is not given as a number ("in formazione").
            var reasons = report.Scores
                .Where(s => Matches($"{s.Aspect} {s.Reason} {string.Join(" ", s.Evidence ?? [])}"))
                .Select(s =>
                {
                    var change = ProfileReports.Change(report, previous, s.Aspect);
                    var trend = change switch { > 0 => $" ↑{change}", < 0 => $" ↓{-change}", _ => "" };
                    var count = s.Evidence is { } ev ? $" · {Facts(ev.Count)}" : "";
                    var mark = s.Shown is { } v ? $"{v}/10{trend}{count}"
                        : s.Forming ? $"in formazione · {Facts(s.Evidence!.Count)} su {ProfileReports.MinEvidence}"
                        : "n.d.";
                    var line = $"- **{s.Aspect}** {mark}" + (s.Reason.Length > 0 ? $" — {s.Reason}" : "");
                    return s.Evidence is { Count: > 0 } facts ? $"{line}\n  - *{string.Join(" · ", facts)}*" : line;
                })
                .ToList();
            if (reasons.Count > 0)
            {
                var forming = report.Forming.Count();
                var unknown = report.Scores.All(s => s.Evidence is null);
                cards.Add(new PageCard("Perché questi voti",
                    unknown ? "indizi non contati: chiedi un nuovo resoconto per vederli"
                    : forming > 0 ? $"un voto compare con almeno {ProfileReports.MinEvidence} indizi distinti · {forming} ancora in formazione"
                    : $"ogni voto poggia su almeno {ProfileReports.MinEvidence} indizi distinti",
                    [], string.Join("\n", reasons), path, "#B99BF5"));
            }

            ListCard("Punti di forza", null, report.Strengths, "#7BC47F");
            ListCard("Da migliorare", null, report.Improvements, "#E0B05C");
            ListCard("Prossimi passi", "piccole azioni per le prossime due settimane", report.NextSteps, "#7FA7E8");
            void Interventions(IReadOnlyList<Intervention> items, bool positive)
            {
                foreach (var item in items.Where(i => Matches($"{i.What} {i.Why}")))
                {
                    var when = DateOnly.TryParseExact(item.When, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)
                        ? day.ToString("dddd d MMMM yyyy", Italian) : null;
                    cards.Add(new PageCard(item.What, when,
                        [positive ? new Chip("✅ intervento positivo", ChipKind.Good) : new Chip("⚠ da fare diversamente", ChipKind.Hot)],
                        item.Why.Length > 0 ? (positive ? "**Perché ha funzionato:** " : "**Cosa potevi fare diversamente:** ") + item.Why : null,
                        path, positive ? "#7BC47F" : "#E8857A"));
                }
            }

            Interventions(report.Positive, positive: true);
            Interventions(report.Negative, positive: false);
        }

        // Skills, from the pills and their reviews.
        var pills = Path.Combine(journal, "Pillole.md");
        if (filter.Length == 0 && journal.Length > 0 && File.Exists(pills) && SkillsMap.Parse(File.ReadAllText(pills)) is { Count: > 0 } skills)
        {
            cards.Add(new PageCard("Competenze", "dalle pillole e dai ripassi", [], SkillsMap.ToMarkdown(skills), pills, "#5CC2C7"));
        }

        if (reports.Count > 1 && filter.Length == 0)
        {
            var history = new StringBuilder("| Data | Media | Voti |\n|---|---|---|\n");
            foreach (var past in reports.Take(6))
            {
                history.AppendLine($"| {past.Date.ToString("d MMM yyyy", Italian)} | {past.Average?.ToString("0.0", Italian) ?? "n.d."} | "
                                   + string.Join(" · ", past.Rated.Select(s => $"{s.Aspect} {s.Shown}")) + " |");
            }

            cards.Add(new PageCard("Com'è cambiato", $"{reports.Count} resoconti", [], history.ToString(), path, "#B99BF5"));
        }

        return new PageContent(
            report is null
                ? $"Il resoconto del mentore su di te · in {ProfileReports.FileName}, privato"
                : $"Resoconto del {report.Date.ToString("d MMMM yyyy", Italian)}"
                  + (previous is null ? "" : $" · confronto con il {previous.Date.ToString("d MMMM", Italian)}")
                  + $" · in {ProfileReports.FileName}, privato",
            header.Length > 0 ? header.ToString().TrimEnd() : null, cards, buttons,
            report is null
                ? "Ancora nessun resoconto: chiedilo con «＋ Nuovo resoconto» o con /resoconto in chat. Più episodi, diari e retro ci sono, più è preciso."
                : "Nessuna voce corrisponde alla ricerca.")
        {
            Charts = charts,
        };
    }

    /// <summary>"1 indizio", "3 indizi".</summary>
    private static string Facts(int count) => count == 1 ? "1 indizio" : $"{count} indizi";

    /// <summary>The profile page's charts, each only when there is something to draw.</summary>
    private List<Control> ProfileCharts(IReadOnlyList<ProfileReport> reports, string journal)
    {
        var charts = new List<Control>();
        var report = reports.Count > 0 ? reports[0] : null;
        var previous = reports.Count > 1 ? reports[1] : null;

        // The marks as a radar, the previous report dashed under them.
        // Marks still forming (too few facts) are drawn as missing, with a note saying why.
        string? Note(AspectScore s) => s.Forming ? "pochi indizi" : null;
        if (report is not null && report.Scores.Any(s => s.Score is not null))
        {
            var series = new List<ChartSeries> { new("Oggi", Lilac, report.Scores.Select(s => (double?)s.Shown).ToList()) };
            var legend = new List<(string, Avalonia.Media.Color, bool)> { ($"{report.Date.ToString("d MMM", Italian)}", Lilac, false) };
            if (previous is not null)
            {
                series.Add(new ChartSeries("Prima", Grey, ProfileReports.Aspects
                    .Select(a => (double?)previous.Scores.FirstOrDefault(s => s.Aspect == a)?.Shown).ToList(), Dashed: true));
                legend.Add(($"{previous.Date.ToString("d MMM", Italian)}", Grey, true));
            }

            var missing = report.Scores.Count(s => s.Shown is null);
            charts.Add(ChartPanels.Panel("Il tuo profilo a colpo d'occhio",
                missing > 0 ? $"{missing} aspett{(missing == 1 ? "o" : "i")} senza voto: servono almeno {ProfileReports.MinEvidence} indizi nel diario" : "voti da 1 a 10",
                new RadarChart { Axes = report.Scores.Select(s => s.Aspect).ToList(), Series = series, Notes = report.Scores.Select(Note).ToList() }, legend));

            charts.Add(ChartPanels.Panel("I voti",
                previous is null ? "il primo resoconto: dal prossimo vedrai come cambiano" : $"↑↓ rispetto al {previous.Date.ToString("d MMMM", Italian)}",
                new BarChart
                {
                    Rows = report.Scores.Select(s => new BarRow(s.Aspect, s.Shown, ProfileReports.Change(report, previous, s.Aspect),
                        s.Forming ? $"in formazione {s.Evidence!.Count}/{ProfileReports.MinEvidence}" : null)).ToList(),
                }));
        }

        // The marks over time: the average, and the aspects that moved the most.
        if (reports.Count > 1)
        {
            var timeline = reports.Take(8).Reverse().ToList();
            Avalonia.Media.Color[] palette = [Blue, Green, Amber];
            var moved = ProfileReports.Aspects
                .Select(a => (Aspect: a, Values: timeline.Select(r => r.Scores.FirstOrDefault(s => s.Aspect == a)?.Shown).ToList()))
                .Where(x => x.Values.Count(v => v is not null) >= 2)
                .OrderByDescending(x => Math.Abs((x.Values.Last(v => v is not null) ?? 0) - (x.Values.First(v => v is not null) ?? 0)))
                .Take(3)
                .ToList();
            var series = new List<ChartSeries> { new("Media", Lilac, timeline.Select(r => r.Average).ToList()) };
            series.AddRange(moved.Select((m, i) => new ChartSeries(m.Aspect, palette[i], m.Values.Select(v => (double?)v).ToList())));
            charts.Add(ChartPanels.Panel("Come cambiano i voti", "la media e gli aspetti che si sono mossi di più",
                new LineChart { Labels = timeline.Select(r => r.Date.ToString("d MMM", Italian)).ToList(), Series = series, Min = 0, Max = 10 },
                series.Select(s => (s.Name, s.Color, false))));
        }

        // Mood and hours, week by week, from the weekly retro.
        var weeks = ProfileTrends.ReadAndamento(journal).TakeLast(12).ToList();
        if (weeks.Any(w => w.Mood is not null))
        {
            var moods = weeks.Where(w => w.Mood is not null).Select(w => w.Mood!.Value).ToList();
            charts.Add(ChartPanels.Panel("Umore per settimana", $"media {moods.Average().ToString("0.0", Italian)} su 5 · dai check-out (Andamento.md)",
                new LineChart
                {
                    Labels = weeks.Select(w => ProfileTrends.ShortWeek(w.Week)).ToList(),
                    Series = [new ChartSeries("Umore", Pink, weeks.Select(w => w.Mood).ToList())],
                    Min = 1, Max = 5, Step = 1,
                }));
        }

        if (weeks.Any(w => w.Hours is not null))
        {
            Avalonia.Media.Color Kept(WeekTrend w) => w.KeptKind switch { "sì" => Green, "in parte" => Amber, "no" => Red, _ => Grey };
            var kept = weeks.Count(w => w.KeptKind == "sì");
            var rated = weeks.Count(w => w.KeptKind.Length > 0);
            charts.Add(ChartPanels.Panel("Ore attive e abitudini",
                rated > 0 ? $"abitudine della settimana mantenuta {kept} volte su {rated}" : "ore al PC per settimana",
                new ColumnChart
                {
                    Labels = weeks.Select(w => ProfileTrends.ShortWeek(w.Week)).ToList(),
                    Columns = weeks.Select(w => (IReadOnlyList<ColumnPart>)[new ColumnPart(Math.Round(w.Hours ?? 0), Kept(w))]).ToList(),
                },
                rated > 0 ? [("mantenuta", Green, false), ("in parte", Amber, false), ("no", Red, false), ("non valutata", Grey, false)] : null));
        }

        // The episodes, month by month: those that went smoothly and those that hurt.
        var episodes = Episodes.Read(Episodes.PathFor(_settings));
        if (episodes.Count > 0)
        {
            var months = ProfileTrends.EpisodesByMonth(episodes, DateOnly.FromDateTime(DateTime.Today));
            var tense = months.Sum(m => m.Tense);
            var total = months.Sum(m => m.Calm + m.Tense);
            charts.Add(ChartPanels.Panel("Episodi con i colleghi", $"ultimi 6 mesi: {total} episodi, {tense} tes{(tense == 1 ? "o" : "i")}",
                new ColumnChart
                {
                    Labels = months.Select(m => m.Month.ToString("MMM", Italian)).ToList(),
                    Columns = months.Select(m => (IReadOnlyList<ColumnPart>)[new ColumnPart(m.Calm, Teal), new ColumnPart(m.Tense, Red)]).ToList(),
                },
                [("sereni", Teal, false), ("tesi", Red, false)]));
        }

        // How things stand with the people of the project.
        if (NoteTitled(People.Note) is { } peopleNote && People.Parse(peopleNote.Content) is { Count: > 0 } people)
        {
            var (counts, unset) = ProfileTrends.Relationships(people);
            if (counts.Any(c => c.Count > 0))
            {
                Avalonia.Media.Color[] shades = [Green, Teal, Blue, Amber, Red];
                charts.Add(ChartPanels.Panel("Rapporti con le persone",
                    $"{people.Count} persone nella nota Persone" + (unset > 0 ? $" · {unset} senza rapporto scritto" : ""),
                    new ColumnChart
                    {
                        Labels = counts.Select(c => c.Relationship).ToList(),
                        Columns = counts.Select((c, i) => (IReadOnlyList<ColumnPart>)[new ColumnPart(c.Count, shades[i])]).ToList(),
                    }));
            }
        }

        // The interventions' balance in the latest report.
        if (report is not null && report.Positive.Count + report.Negative.Count > 0)
        {
            var (good, bad) = (report.Positive.Count, report.Negative.Count);
            charts.Add(ChartPanels.Panel("Bilancio degli interventi",
                $"{good} riuscit{(good == 1 ? "o" : "i")} · {bad} da fare diversamente, nel resoconto del {report.Date.ToString("d MMMM", Italian)}",
                ChartPanels.Ratio(good, bad, Green, Red), [("riusciti", Green, false), ("da fare diversamente", Red, false)]));
        }

        return charts;
    }

    // ---- Costi ------------------------------------------------------------------------------------------------

    private PageContent CostsPage(string filter)
    {
        var header = new StringBuilder();
        var today = DateOnly.FromDateTime(DateTime.Today);
        if (_usage is { } usage)
        {
            var days = usage.Days;
            decimal Sum(Func<DateOnly, bool> when) => days.Where(d => when(d.Key)).Sum(d => d.Value.Cost);
            var monday = today.AddDays(-(((int)today.DayOfWeek + 6) % 7));
            header.AppendLine($"**Oggi** {usage.TodayCost.ToString("0.00", Italian)} $ · **questa settimana** {Sum(d => d >= monday).ToString("0.00", Italian)} $ · "
                              + $"**questo mese** {Sum(d => d.Year == today.Year && d.Month == today.Month).ToString("0.00", Italian)} $")
                .AppendLine();

            AppendTokenSplit(header, usage, today, monday, filter);
            header.AppendLine().AppendLine("*Lo storico per giorno e per modello parte da quando il Buddy ha iniziato a registrarlo.*");
        }

        // Tasks by Claude cost, from the "costo: …" tag the flow writes on the item.
        var tasks = (_board?.Columns ?? [])
            .SelectMany(c => c.Items.Select(i => (Column: c, Item: i)))
            .Where(x => x.Item.Id is not null && x.Item.Cost is > 0)
            .GroupBy(x => x.Item.Id!)
            .Select(g => g.OrderByDescending(x => x.Item.Date ?? DateOnly.MinValue).First())
            .Where(x => filter.Length == 0 || x.Item.Title.Contains(filter, StringComparison.CurrentCultureIgnoreCase)
                                           || x.Item.Id!.Contains(filter, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(x => x.Item.Cost)
            .ToList();
        var total = tasks.Sum(t => t.Item.Cost ?? 0);
        var cards = tasks.Select(t =>
        {
            var chips = new List<Chip> { new($"💳 {t.Item.Cost!.Value.ToString("0.00", Italian)} $", t.Item.Cost > 10 ? ChipKind.Hot : t.Item.Cost > 4 ? ChipKind.Warm : ChipKind.Plain), new(t.Column.Title, ChipKind.Plain) };
            if (t.Item.Field("stima") is { } estimate)
            {
                chips.Add(new Chip($"⏱ stima {estimate}", ChipKind.Plain));
            }

            if (t.Item.Rework > 0)
            {
                chips.Add(new Chip($"🔁 {t.Item.Rework}", ChipKind.Warm));
            }

            return new PageCard($"{t.Item.Id} · {t.Item.Title.Replace("`", "")}", t.Item.Date?.ToString("d MMMM yyyy", Italian), chips, null,
                t.Column.NotePath, total > 0 && t.Item.Cost >= total / Math.Max(1, tasks.Count) * 2 ? "#E8857A" : "#B99BF5");
        }).ToList();
        return new PageContent(
            $"Quanto hai speso con Claude · {tasks.Count} task con il costo segnato, {total.ToString("0.00", Italian)} $ in tutto",
            header.ToString(), cards, [],
            "Nessun task ha ancora il costo segnato (lo scrive /chiudi nella voce: «costo: 7,22 $»).")
        {
            Charts = _usage is { } shown ? CostCharts(shown, today) : [],
            ChartsFirst = true,
        };
    }

    private static readonly Color CostAccent = Color.Parse("#B99BF5");

    /// <summary>The colour of each part of the tokens, the same in the bar and its legend.</summary>
    private static Color TokenColor(TokenUse use) => use switch
    {
        TokenUse.Context => Color.Parse("#B99BF5"),
        TokenUse.Task => Color.Parse("#7FD1AE"),
        TokenUse.VaultRead => Color.Parse("#8AB4F8"),
        _ => Color.Parse("#F2B544"),
    };

    /// <summary>
    /// The Costi page's charts: the last 30 days of spending (with the average and the most expensive day), where this
    /// week's tokens went (and what to do when the context dominates), and the spending per model.
    /// </summary>
    private static List<Control> CostCharts(ClaudeUsage usage, DateOnly today)
    {
        var charts = new List<Control>();
        var days = usage.Days;
        var month = Enumerable.Range(0, 30).Select(i => today.AddDays(i - 29)).ToList();
        var costs = month.Select(d => (double)(days.TryGetValue(d, out var stat) ? stat.Cost : 0)).ToList();
        if (costs.Any(c => c > 0))
        {
            var peak = month[costs.IndexOf(costs.Max())];
            var spent = costs.Sum();
            var active = costs.Count(c => c > 0);
            charts.Add(ChartPanels.Panel("Spesa degli ultimi 30 giorni",
                $"{spent.ToString("0.00", Italian)} $ in {active} giorni con Claude · il più caro: {peak.ToString("dddd d MMMM", Italian)}, "
                + $"{costs.Max().ToString("0.00", Italian)} $",
                new ColumnChart
                {
                    Labels = month.Select(d => d.Day.ToString(Italian)).ToList(),
                    Columns = month.Select((d, i) => (IReadOnlyList<ColumnPart>)[new ColumnPart(costs[i], d == today ? CostAccent : Color.FromArgb(200, CostAccent.R, CostAccent.G, CostAccent.B))]).ToList(),
                    LabelEvery = 5,
                    ShowTotals = false,
                    Unit = "$",
                    Average = active > 0 ? spent / active : null,
                    Highlight = 29,
                    Height = 180,
                }, wide: true));
        }

        static DateTimeOffset Start(DateOnly day) => new(day.ToDateTime(TimeOnly.MinValue), TimeZoneInfo.Local.GetUtcOffset(day.ToDateTime(TimeOnly.MinValue)));
        var monday = today.AddDays(-(((int)today.DayOfWeek + 6) % 7));
        var week = usage.SplitSince(Start(monday));
        var (split, period) = week.Cost > 0 ? (week, "questa settimana") : (usage.SplitSince(DateTimeOffset.MinValue), $"ultime {usage.Requests.Count} richieste");
        if (split.Cost > 0)
        {
            var uses = Enum.GetValues<TokenUse>();
            var share = uses.ToDictionary(u => u, u => (double)(split[u].Cost / split.Cost));
            var top = share.MaxBy(s => s.Value);
            var advice = top.Key == TokenUse.Context && top.Value >= 0.5
                ? " Conversazioni lunghe e istruzioni grandi la fanno crescere: una conversazione nuova (↺) per ogni lavoro la tiene bassa."
                : "";
            var body = new StackPanel { Spacing = 8 };
            body.Children.Add(ChartPanels.Segments(uses.Select(u => ((double)split[u].Cost, TokenColor(u))).ToList()));
            charts.Add(ChartPanels.Panel($"Dove vanno i token · {period}",
                $"{TokenSplit.Label(top.Key)}: {Math.Round(top.Value * 100):0}% della spesa ({split.Cost.ToString("0.00", Italian)} $).{advice}",
                body,
                uses.Select(u => ($"{TokenSplit.Label(u)} {Math.Round(share[u] * 100):0}%", TokenColor(u), false))));
        }

        var models = usage.Models.Where(m => m.Value.Cost > 0).OrderByDescending(m => m.Value.Cost).ToList();
        if (models.Count > 0)
        {
            var max = (double)models.Max(m => m.Value.Cost);
            charts.Add(ChartPanels.Panel("Spesa per modello",
                "media a turno: " + string.Join(" · ", models.Select(m => $"{m.Key} {(m.Value.Turns == 0 ? 0 : m.Value.Cost / m.Value.Turns).ToString("0.00", Italian)} $")),
                new BarChart
                {
                    Rows = models.Select(m => new BarRow($"{m.Key} ({m.Value.Turns} turni)", (double)m.Value.Cost)).ToList(),
                    Max = max,
                    Color = CostAccent,
                    Unit = " $",
                }));
        }

        return charts;
    }

    /// <summary>
    /// Where the tokens went (context, task, vault read, vault update), today / this week / everything tracked,
    /// then the latest requests one by one with the same split.
    /// </summary>
    private static void AppendTokenSplit(StringBuilder header, ClaudeUsage usage, DateOnly today, DateOnly monday, string filter)
    {
        var requests = usage.Requests;
        if (requests.Count == 0)
        {
            header.AppendLine().AppendLine("*Il dettaglio per richiesta (contesto, task, vault) parte dalla prossima risposta di Claude.*");
            return;
        }

        static DateTimeOffset Start(DateOnly day) => new(day.ToDateTime(TimeOnly.MinValue), TimeZoneInfo.Local.GetUtcOffset(day.ToDateTime(TimeOnly.MinValue)));
        var periods = new (string Label, TokenSplit Split)[]
        {
            ("Oggi", usage.SplitSince(Start(today))),
            ("Settimana", usage.SplitSince(Start(monday))),
            ($"Ultime {requests.Count} richieste", usage.SplitSince(DateTimeOffset.MinValue)),
        };
        static string Cell(TokenShare share, TokenSplit of) =>
            $"{share.Cost.ToString("0.00", Italian)} $ · {ClaudeUsage.TokenText(share.Tokens)}"
            + (of.Cost > 0 ? $" · {Math.Round(share.Cost / of.Cost * 100):0}%" : "");

        header.AppendLine().AppendLine("### Dove vanno i token")
            .AppendLine($"| Voce | {string.Join(" | ", periods.Select(p => p.Label))} |")
            .AppendLine($"|---|{string.Concat(periods.Select(_ => "---|"))}");
        foreach (var use in Enum.GetValues<TokenUse>())
        {
            header.AppendLine($"| {TokenSplit.Label(use)} | {string.Join(" | ", periods.Select(p => Cell(p.Split[use], p.Split)))} |");
        }

        header.AppendLine($"| **Totale** | {string.Join(" | ", periods.Select(p => $"**{p.Split.Cost.ToString("0.00", Italian)} $** · {ClaudeUsage.TokenText(p.Split.Tokens)}"))} |")
            .AppendLine()
            .AppendLine("*Lettura contesto: istruzioni, CLAUDE.md, skill, conversazione e messaggio letti all'inizio. Esecuzione task: codice letto, comandi, "
                        + "ragionamento e risposta. Lettura e aggiornamento vault: note del progetto lette o scritte. A ogni passo Claude rilegge tutta la "
                        + "conversazione: quelle riletture sono contate a chi le ha portate dentro. I costi sono una stima ripartita sul costo vero del turno.*");

        var shown = requests.AsEnumerable().Reverse()
            .Where(r => filter.Length == 0 || r.Request.Contains(filter, StringComparison.CurrentCultureIgnoreCase))
            .Take(30).ToList();
        if (shown.Count == 0)
        {
            return;
        }

        header.AppendLine().AppendLine("### Ultime richieste")
            .AppendLine("| Quando | Richiesta | Modello | Passi | Contesto | Task | Vault ↓ | Vault ↑ | Totale |")
            .AppendLine("|---|---|---|---|---|---|---|---|---|");
        foreach (var r in shown)
        {
            var local = r.At.ToLocalTime();
            var when = DateOnly.FromDateTime(local.DateTime) == today ? local.ToString("HH:mm", Italian) : local.ToString("d MMM HH:mm", Italian);
            var text = r.Request.Replace("|", "/").Replace("`", "").Replace("*", "").Replace("[", "(").Replace("]", ")");
            string Part(TokenShare share) => share.Tokens == 0 ? "–" : $"{share.Cost.ToString("0.000", Italian)} $ · {ClaudeUsage.TokenText(share.Tokens)}";
            header.AppendLine($"| {when} | {(text.Length > 70 ? text[..70] + "…" : text)} | {r.Model} | {r.Calls} | {Part(r.Split.Context)} | {Part(r.Split.Task)} | "
                              + $"{Part(r.Split.VaultRead)} | {Part(r.Split.VaultWrite)} | **{r.Cost.ToString("0.000", Italian)} $** · {ClaudeUsage.TokenText(r.TotalTokens)} · {r.Seconds:0}s |");
        }
    }

    private static string Bar(decimal value, decimal full)
    {
        var blocks = full <= 0 ? 0 : (int)Math.Round(Math.Min(1, value / full) * 10);
        return new string('█', blocks) + new string('░', 10 - blocks);
    }

    // ---- Settimana --------------------------------------------------------------------------------------------

    /// <summary>The closed tasks with their first trace, read once in a while (the timelines read git and the notes).</summary>
    private (DateTime At, IReadOnlyList<ClosedTask> Tasks)? _flowCache;

    /// <summary>Closed tasks read for the lead time and the estimates: the latest ones, enough for a picture.</summary>
    private const int FlowClosedTasks = 30;

    private static readonly Color[] AgeColors = [Color.Parse("#7FD1AE"), Color.Parse("#F2B544"), Color.Parse("#FF8A65"), Color.Parse("#E57373")];

    /// <summary>
    /// "Flusso": how long the open items have been waiting (per column, by age), how long the last closed tasks took
    /// (working days from their first trace to the closing) and how that compares with their estimates; under the
    /// charts, the items waiting longest, each opening its card on the board.
    /// </summary>
    private async Task<PageContent> FlowPageAsync(bool refresh)
    {
        if (_board is not { } board)
        {
            return new PageContent("", null, [], [], "La bacheca non è ancora pronta.");
        }

        var today = DateOnly.FromDateTime(DateTime.Today);
        var charts = new List<Control>();

        // Aging: every open column, its items split by age.
        var aging = FlowStats.Aging(board, today);
        var columns = FlowStats.OpenColumns.Where(c => aging.Any(a => a.ColumnKey == c)).ToList();
        if (columns.Count > 0)
        {
            var histogram = FlowStats.AgeHistogram(aging, columns);
            var oldest = aging[0];
            charts.Add(ChartPanels.Panel("Da quanto aspettano le voci aperte",
                $"{aging.Count} voci aperte · la più vecchia: {oldest.Id ?? "«" + Short(oldest.Title) + "»"} in {oldest.ColumnTitle}, da {oldest.Days} giorni",
                new ColumnChart
                {
                    Labels = columns.Select(c => board.Columns.First(b => b.Key == c).Title).ToList(),
                    Columns = histogram.Select(h => (IReadOnlyList<ColumnPart>)h.Select((n, b) => new ColumnPart(n, AgeColors[b])).ToList()).ToList(),
                    Height = 190,
                },
                FlowStats.AgeBuckets.Select((b, i) => (b.Label, AgeColors[i], false))));
        }

        // Closed tasks: their first trace from the timeline (board, notes, journal, commits), read in the background.
        IReadOnlyList<ClosedTask> closed;
        if (!refresh && _flowCache is { } cached && DateTime.Now - cached.At < TimeSpan.FromMinutes(10))
        {
            closed = cached.Tasks;
        }
        else
        {
            _repo ??= new GitRepo(Microsoft.Extensions.Options.Options.Create(_settings), TimeProvider.System);
            var repo = _repo;
            var items = board.Columns.Where(c => c.Key == "fatti").SelectMany(c => c.Items)
                .Where(i => i.Id is not null && i.Date is not null)
                .OrderByDescending(i => i.Date).Take(FlowClosedTasks).ToList();
            closed = await Task.Run(async () =>
            {
                var list = new List<ClosedTask>();
                foreach (var item in items)
                {
                    var events = await TaskTimeline.BuildAsync(item.Id!, board, _vault, repo, _settings.Mentor.JournalPath, _settings.ProjectPath);
                    var start = events.Count > 0 ? events.Min(e => e.Date) : item.Date!.Value;
                    list.Add(new ClosedTask(item.Id!, item.Title, start < item.Date!.Value ? start : item.Date.Value, item.Date.Value,
                        FlowStats.EstimateHours(item.Field("stima"))));
                }

                return (IReadOnlyList<ClosedTask>)list;
            });
            _flowCache = (DateTime.Now, closed);
        }

        if (closed.Count > 0)
        {
            var counts = FlowStats.LeadHistogram(closed);
            var median = FlowStats.Median(closed.Select(t => (double)t.Workdays)) ?? 0;
            var longest = closed.MaxBy(t => t.Workdays)!;
            charts.Add(ChartPanels.Panel("Quanto ci mette un task a chiudersi",
                $"mediana {Format(median)} giorni lavorativi sugli ultimi {closed.Count} chiusi · il più lungo: {longest.Id}, {longest.Workdays} giorni",
                new ColumnChart
                {
                    Labels = FlowStats.LeadBuckets.Select(b => b.Label + " g").ToList(),
                    Columns = counts.Select(n => (IReadOnlyList<ColumnPart>)[new ColumnPart(n, Color.Parse("#5FBF77"))]).ToList(),
                    Height = 190,
                }));

            var estimated = closed.Where(t => t.EstimateHours is > 0).ToList();
            if (estimated.Count >= 3)
            {
                var slope = 1 / FlowStats.HoursPerDay;
                var overrun = FlowStats.Overrun(estimated) ?? 1;
                var verdict = overrun switch
                {
                    < 0.8 => $"In mediana chiudi prima della stima ({Format(overrun)}×)",
                    <= 1.25 => $"In mediana le stime tengono ({Format(overrun)}×)",
                    _ => $"In mediana un task dura {Format(overrun)} volte la stima",
                };
                charts.Add(ChartPanels.Panel("Stima contro realtà",
                    $"{verdict}, su {estimated.Count} task stimati. Conta i giorni lavorativi trascorsi (8 h l'uno): attese e revisioni comprese, non solo le ore di lavoro.",
                    new ScatterChart
                    {
                        Points = estimated.Select(t => new ScatterPoint(t.EstimateHours!.Value, t.Workdays,
                            t.Workdays * FlowStats.HoursPerDay > t.EstimateHours.Value * 1.25 ? Color.Parse("#E8857A") : Color.Parse("#5FBF77"))).ToList(),
                        XLabel = "stima (ore)",
                        YLabel = "giorni lavorativi",
                        ReferenceSlope = slope,
                        ReferenceLabel = "come stimato",
                    },
                    [("nei tempi", Color.Parse("#5FBF77"), false), ("oltre la stima", Color.Parse("#E8857A"), false), ("come stimato", Color.Parse("#A0A4B8"), true)]));
            }
            else
            {
                var hint = new TextBlock
                {
                    Text = $"Servono almeno 3 task chiusi con la stima: ora {estimated.Count} su {closed.Count}. La stima si scrive nella voce ([stima:: 4h], anche 1g o 30m).",
                    TextWrapping = Avalonia.Media.TextWrapping.Wrap,
                };
                hint.Classes.Add("muted");
                charts.Add(ChartPanels.Panel("Stima contro realtà", null, hint));
            }
        }

        // The items waiting longest, as cards that open on the board.
        var cards = aging.Take(9).Select(a => new PageCard(
            a.Id is null ? Short(a.Title, 90) : $"{a.Id} · {Short(a.Title, 80)}", a.ColumnTitle,
            [new Chip($"⏳ {a.Days} giorni", a.Days > 90 ? ChipKind.Hot : a.Days > 30 ? ChipKind.Warm : ChipKind.Plain)], null,
            a.Id is null ? a.NotePath : TaskTarget + a.Id, Flow.AccentHex(a.ColumnKey))).ToList();
        return new PageContent(
            "Come si muove il lavoro: da quanto aspettano le voci aperte, quanto ci mettono i task a chiudersi, quanto tengono le stime",
            cards.Count > 0 ? "**Le voci che aspettano da più tempo** (un clic le apre sulla bacheca)" : null, cards,
            [new PageButton("↻ Aggiorna", "refresh", "Rilegge la cronologia dei task chiusi (bacheca, note, commit)")],
            "Nessuna voce aperta: la bacheca è vuota.")
        {
            Charts = charts,
            ChartsFirst = true,
        };

        static string Short(string text, int max = 40) => text.Length > max ? text[..(max - 1)] + "…" : text;
        static string Format(double value) => value.ToString(value % 1 == 0 ? "0" : "0.0", Italian);
    }

    private async Task<PageContent> WeekPageAsync(bool refresh)
    {
        if (!refresh && _weekCache is { } cached && cached.Offset == _weekOffset && DateTime.Now - cached.At < TimeSpan.FromMinutes(2))
        {
            return cached.Content;
        }

        var today = DateOnly.FromDateTime(DateTime.Today);
        var monday = today.AddDays(-(((int)today.DayOfWeek + 6) % 7) - 7 * _weekOffset);
        var sunday = monday.AddDays(6);

        // Commits of the user in the week, per day ("2026-11-03 subject").
        _repo ??= new GitRepo(Microsoft.Extensions.Options.Options.Create(_settings), TimeProvider.System);
        var commits = new Dictionary<DateOnly, List<string>>();
        if (_repo.IsAvailable)
        {
            var log = await Task.Run(() => _repo.GetLogAsync(TimeSpan.FromDays(today.DayNumber - monday.DayNumber + 1)));
            foreach (var line in log.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (line.Length > 11 && DateOnly.TryParse(line[..10], CultureInfo.InvariantCulture, out var day) && day >= monday && day <= sunday)
                {
                    (commits.TryGetValue(day, out var list) ? list : commits[day] = []).Add(line[11..]);
                }
            }
        }

        var closed = (_board?.Columns ?? []).Where(c => c.Key is "fatti" or "controllare")
            .SelectMany(c => c.Items.Select(i => (Column: c, Item: i)))
            .Where(x => x.Item.Date is { } d && d >= monday && d <= sunday)
            .ToList();
        var spending = _usage?.Days ?? new Dictionary<DateOnly, Buddy.Core.Claude.ClaudeUsage.ModelStat>();
        var diary = string.IsNullOrWhiteSpace(_settings.Mentor.JournalPath) ? null : Path.Combine(_settings.Mentor.JournalPath, "Diario");

        // Who you last heard on each day (only the latest contact per person is kept, in the Persone note).
        var people = NoteTitled(People.Note) is { } peopleNote ? People.Parse(peopleNote.Content) : [];

        // Not only the code: commitments done and taken, calls, agreements and decisions, episodes with colleagues.
        var said = Said.All(_vault, _settings.ProjectPath);
        var activity = WeekActivity.Collect(said, CallTranscripts.List(_vault), Episodes.Read(Episodes.PathFor(_settings)), monday, sunday);
        var week = new StringBuilder(); // the week as shown, for the recap

        var cards = new List<PageCard>();
        for (var day = monday; day <= sunday; day = day.AddDays(1))
        {
            var chips = new List<Chip>();
            var body = new StringBuilder();
            foreach (var person in people.Where(p => p.LastContact == day))
            {
                chips.Add(new Chip($"👥 {(person.Nicknames.Count > 0 ? person.Nicknames[0] : person.Name)}", ChipKind.Plain));
            }

            if (spending.TryGetValue(day, out var spent) && spent.Cost > 0)
            {
                chips.Add(new Chip($"💳 {spent.Cost.ToString("0.00", Italian)} $", spent.Cost > 3 ? ChipKind.Warm : ChipKind.Plain));
            }

            if (commits.TryGetValue(day, out var dayCommits))
            {
                chips.Add(new Chip($"⎇ {dayCommits.Count} commit", ChipKind.Plain));
                foreach (var subject in dayCommits.Take(4))
                {
                    body.AppendLine($"- {subject.Replace("`", "")}");
                }

                if (dayCommits.Count > 4)
                {
                    body.AppendLine($"- …e altri {dayCommits.Count - 4}");
                }
            }

            foreach (var (column, item) in closed.Where(x => x.Item.Date == day))
            {
                chips.Add(new Chip(column.Key == "fatti" ? $"✅ {item.Id} chiuso" : $"🔍 {item.Id} in revisione", ChipKind.Good));
            }

            if (activity.TryGetValue(day, out var did))
            {
                AddActivity(did, chips, body, today);
            }

            var mood = diary is null ? null : Mood(Path.Combine(diary, $"{day:yyyy-MM-dd}.md"));
            if (mood is { } m)
            {
                chips.Add(new Chip($"{(m >= 4 ? "🙂" : m == 3 ? "😐" : "🙁")} umore {m}/5", m >= 4 ? ChipKind.Good : m <= 2 ? ChipKind.Hot : ChipKind.Plain));
            }

            var weekend = day.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday;
            if (weekend && chips.Count == 0)
            {
                continue;
            }

            cards.Add(new PageCard(day.ToString("dddd d MMMM", Italian), day == today ? "oggi" : null, chips,
                body.Length > 0 ? NoteLinks.ToMarkdown(body.ToString()) : (chips.Count == 0 ? "*niente di registrato*" : null), null,
                day == today ? "#7FD1AE" : "#A0A4B8") { IsQuiet = chips.Count == 0 && body.Length == 0 && day != today });
            if (chips.Count > 0 || body.Length > 0)
            {
                week.AppendLine($"### {day.ToString("dddd d MMMM", Italian)}")
                    .AppendLine(string.Join(" · ", chips.Select(c => c.Text)))
                    .AppendLine(body.ToString().TrimEnd()).AppendLine();
            }
        }

        var weekCost = spending.Where(d => d.Key >= monday && d.Key <= sunday).Sum(d => d.Value.Cost);
        var done = activity.Values.Sum(a => a.Done.Count);
        var calls = activity.Values.Sum(a => a.Calls.Count);
        var agreed = activity.Values.Sum(a => a.Said.Count(e => e.Kind is SaidKind.Accordo or SaidKind.Decisione));
        _weekRecap = WeekActivity.RecapPrompt(monday, sunday, week.ToString(), said.Where(e => e.IsOpenCommitment).ToList(), today, _settings.Mentor.UserName);
        var content = new PageContent(
            $"Settimana dal {monday.ToString("d MMMM", Italian)} al {sunday.ToString("d MMMM", Italian)} · {commits.Values.Sum(c => c.Count)} commit · "
            + $"{closed.Count} task chiusi o in revisione · {done} impegni chiusi · {calls} call · {agreed} accordi e decisioni · "
            + $"{weekCost.ToString("0.00", Italian)} $ con Claude",
            null, cards,
            [
                new PageButton("‹ Settimana prima", "week:prev"),
                new PageButton("Settimana dopo ›", "week:next"),
                new PageButton("🧠 Recap della settimana", "week:recap",
                    "Claude scrive il recap da tutto quello che vedi qui: commit, task, impegni, call, accordi e decisioni, e cosa resta aperto"),
                new PageButton("↻ Aggiorna", "refresh"),
            ],
            "Niente in questa settimana.");
        _weekCache = (_weekOffset, DateTime.Now, content);
        return content;
    }

    /// <summary>The request behind "🧠 Recap della settimana", for the week on screen.</summary>
    private string? _weekRecap;

    /// <summary>A day's activity besides the commits, as chips and short lists on its card (at most 4 per list).</summary>
    private static void AddActivity(DayActivity did, List<Chip> chips, StringBuilder body, DateOnly today)
    {
        string Source(SaidEntry e) => e.SourceTitle is { } title && title != Said.Note ? $" *(call «{title}»)*" : "";
        void List(string heading, IReadOnlyList<string> lines)
        {
            if (lines.Count == 0)
            {
                return;
            }

            body.AppendLine().AppendLine($"**{heading}**").AppendLine();
            foreach (var line in lines.Take(4))
            {
                body.AppendLine($"- {line}");
            }

            if (lines.Count > 4)
            {
                body.AppendLine($"- …e altri {lines.Count - 4}");
            }
        }

        if (did.Done.Count > 0)
        {
            chips.Add(new Chip($"✅ {did.Done.Count} impegn{(did.Done.Count == 1 ? "o chiuso" : "i chiusi")}", ChipKind.Good));
        }

        if (did.Calls.Count > 0)
        {
            chips.Add(new Chip($"🎙 {did.Calls.Count} call", ChipKind.Plain));
        }

        var agreed = did.Said.Where(e => e.Kind is SaidKind.Accordo or SaidKind.Decisione).ToList();
        if (agreed.Count > 0)
        {
            chips.Add(new Chip($"🤝 {agreed.Count} accord{(agreed.Count == 1 ? "o o decisione" : "i e decisioni")}", ChipKind.Plain));
        }

        if (did.Episodes.Count > 0)
        {
            chips.Add(new Chip($"📓 {did.Episodes.Count} episod{(did.Episodes.Count == 1 ? "io" : "i")}", ChipKind.Plain));
        }

        List("Impegni chiusi", did.Done.Select(e => $"✔ {(e.Who.Length > 0 ? $"**{e.Who}** · " : "")}{e.Text}{Source(e)}").ToList());
        List("Call", did.Calls.Select(c => $"🎙 [[{Path.GetFileNameWithoutExtension(c.RelativePath)}|{c.Title}]]"
                                            + (c.People.Count > 0 ? $" con {string.Join(", ", c.People)}" : "")).ToList());
        List("Accordi e decisioni", agreed.Select(e => $"{(e.Kind == SaidKind.Decisione ? "⚖" : "🤝")} {(e.Who.Length > 0 ? $"**{e.Who}** · " : "")}{e.Text}{Source(e)}").ToList());
        List("Impegni presi", did.Taken.Where(e => !e.Done).Select(e => $"☐ {(e.Who.Length > 0 ? $"**{e.Who}** · " : "")}{e.Text}"
                                                                    + (e.Due is { } due ? $" · entro {due.ToString("d MMM", Italian)}{(due < today ? " ⚠" : "")}" : "")).ToList());
        List("Cose dette", did.Said.Where(e => e.Kind == SaidKind.Info).Select(e => $"💬 {(e.Who.Length > 0 ? $"**{e.Who}** · " : "")}{e.Text}").ToList());
        List("Episodi", did.Episodes.Select(e => $"📓 {e.Title}").ToList());
    }

    /// <summary>The mood of a day from its journal note ("umore 4", "4/5" in the check-out), or null.</summary>
    internal static int? Mood(string diaryFile)
    {
        if (!File.Exists(diaryFile))
        {
            return null;
        }

        try
        {
            var text = File.ReadAllText(diaryFile);
            var match = Regex.Match(text, @"umore[^0-9\n]{0,20}([1-5])\b|\b([1-5])\s*/\s*5\b", RegexOptions.IgnoreCase);
            return match.Success ? int.Parse(match.Groups[1].Success ? match.Groups[1].Value : match.Groups[2].Value, CultureInfo.InvariantCulture) : null;
        }
        catch (IOException)
        {
            return null;
        }
    }

    // ---- PR ---------------------------------------------------------------------------------------------------

    private async Task<PageContent> PullRequestsPageAsync(string filter, bool refresh)
    {
        await LoadPullRequestsAsync(refresh);
        if (_prs is null)
        {
            return new PageContent("", null, [], [new PageButton("↻ Riprova", "refresh")], "Non riesco a leggere le PR.");
        }

        var (_, prs, error) = _prs!.Value;
        var columns = (_board?.Columns ?? []).SelectMany(c => c.Items.Where(i => i.Id is not null).Select(i => (Id: i.Id!, c.Title))).ToList();
        var cards = prs
            .Where(p => filter.Length == 0 || p.Title.Contains(filter, StringComparison.CurrentCultureIgnoreCase)
                                           || p.Branch.Contains(filter, StringComparison.CurrentCultureIgnoreCase))
            .Select(p =>
            {
                var chips = new List<Chip>();
                if (p.IsDraft)
                {
                    chips.Add(new Chip("bozza", ChipKind.Plain));
                }

                if (p.ChecksLabel.Length > 0)
                {
                    chips.Add(new Chip(p.ChecksLabel, p.Checks == "failure" ? ChipKind.Hot : p.Checks == "success" ? ChipKind.Good : ChipKind.Warm));
                }

                if (p.ReviewLabel.Length > 0)
                {
                    chips.Add(new Chip(p.ReviewLabel, p.Review == "APPROVED" ? ChipKind.Good : p.Review == "CHANGES_REQUESTED" ? ChipKind.Hot : ChipKind.Plain));
                }

                var task = p.TaskId is { } id && columns.FirstOrDefault(c => c.Id.Equals(id, StringComparison.OrdinalIgnoreCase)) is { Id: not null } where
                    ? $"Task **{id}** in «{where.Title}»"
                    : p.TaskId is { } loose ? $"Task {loose} (non trovato nella bacheca)" : null;
                if (p.TaskId is { } taskId)
                {
                    chips.Add(new Chip(taskId, ChipKind.Plain));
                }

                return new PageCard($"#{p.Number} · {p.Title}",
                    $"{p.Branch}{(p.Updated is { } u ? $" · aggiornata {u.LocalDateTime.ToString("d MMM HH:mm", Italian)}" : "")}",
                    chips, task, p.Url, p.Checks == "failure" ? "#E8857A" : "#6FA8DC");
            }).ToList();
        return new PageContent(
            error is null ? $"Le tue PR aperte su GitHub ({prs.Count}) · click per aprirla nel browser" : "PR aperte su GitHub",
            null, cards, [new PageButton("↻ Aggiorna", "refresh", "Rilegge le PR con gh")],
            error ?? "Nessuna PR aperta a tuo nome. 🎉");
    }
}
