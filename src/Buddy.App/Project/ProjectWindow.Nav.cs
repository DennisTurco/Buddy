using System.Globalization;

namespace Buddy.App.Project;

/// <summary>
/// The side bar's pages in groups that fold and unfold (remembered between runs). The flow's pages stay always in sight;
/// a folded group shows its pages' numbers on its heading, and opens by itself while one of its pages is shown.
/// </summary>
public partial class ProjectWindow
{
    /// <summary>The groups, in order; "" is the flow's group, with no heading. Your pages go in <see cref="PagesGroup"/>.</summary>
    private static readonly (string Key, string Title, string[] Pages)[] NavGroups =
    [
        ("", "", ["overview", "objectives", "work", "tests", "progress"]),
        ("team", "Persone e accordi", ["persons", "talks"]),
        ("knowledge", "Conoscenza", ["notes", "reference", "cleanup"]),
        (PagesGroup, "Le tue pagine", []),
        (MoreGroup, "Altro", ["graph", "aichanges", "features"]),
    ];

    private const string PagesGroup = "pages";

    /// <summary>The pages seldom needed: folded every time the window opens, whatever was left last time.</summary>
    private const string MoreGroup = "more";

    /// <summary>Whether Altro was unfolded in this window (never remembered, see <see cref="MoreGroup"/>).</summary>
    private bool _moreOpen;

    private bool GroupClosed(string group) => group == MoreGroup ? !_moreOpen : SettingsStore.NavGroupClosed(group);

    private void SetGroupClosed(string group, bool closed)
    {
        if (group == MoreGroup)
        {
            _moreOpen = !closed;
        }
        else
        {
            SettingsStore.SetNavGroupClosed(group, closed);
        }
    }
    private const string HeaderPrefix = "group:";

    /// <summary>Every page with its badge, as the last render computed them (the groups are laid out from these).</summary>
    private IReadOnlyList<NavItem> _navPages = [];

    /// <summary>The side bar's pages top to bottom, folded groups included: Ctrl+1…9 opens the first nine.</summary>
    private IReadOnlyList<string> _navOrder = [];

    /// <summary>A folded group open for the moment because the page on screen is in it (see <see cref="OpenGroupOf"/>).</summary>
    private string? _forcedOpenGroup;

    private static string GroupOf(string page) =>
        IsTab(page) ? GroupOf(NavKeyOf(page)) :
        NavGroups.FirstOrDefault(g => g.Pages.Contains(page)).Key
        ?? (page.StartsWith(PagePrefix, StringComparison.Ordinal) ? PagesGroup : "");

    /// <summary>Lays out the side bar from <see cref="_navPages"/>, and selects the page shown. Call with _switchingView set.</summary>
    private void BuildNav()
    {
        var items = new List<NavItem>();
        foreach (var (key, title, _) in NavGroups)
        {
            var pages = _navPages.Where(p => GroupOf(p.Key) == key).ToList();
            if (pages.Count == 0)
            {
                continue;
            }

            if (key.Length == 0)
            {
                items.AddRange(pages);
                continue;
            }

            // Folded, unless the page on screen was opened from elsewhere (Ctrl+K, Ctrl+1…9, a link) while it was.
            var open = !GroupClosed(key) || key == _forcedOpenGroup;
            // Group headings in small capitals (styled as overline): they name a group, they are not a page.
            items.Add(new NavItem(HeaderPrefix + key, title.ToUpper(System.Globalization.CultureInfo.GetCultureInfo("it-IT")), open ? "" : FoldedBadge(pages), IsHeader: true, IsOpen: open));
            if (open)
            {
                items.AddRange(pages);
            }
        }

        _navOrder = NavGroups.SelectMany(g => _navPages.Where(p => GroupOf(p.Key) == g.Key && p.Key != NewPageKey)).Select(p => p.Key).ToList();
        Nav.ItemsSource = items;
        Nav.SelectedItem = items.FirstOrDefault(n => n.Key == NavKeyOf(_view));
        BuildRail();
    }

    // ---- The rail: the side bar folded to its icons -----------------------------------------------------------

    /// <summary>The narrow strip shown instead of the folded side bar: one icon per page, a gap between groups.</summary>
    private void BuildRail()
    {
        string? lastGroup = null;
        SideRailList.ItemsSource = _navPages.Where(p => p.Key != NewPageKey).Select(p =>
        {
            var group = GroupOf(p.Key);
            var item = new RailItem(p.Key, IconOf(p.Label), TextOf(p.Label), p.Badge, p.Key == NavKeyOf(_view),
                StartsGroup: lastGroup is not null && group != lastGroup);
            lastGroup = group;
            return item;
        }).ToList();
    }

    /// <summary>"🏠  Panoramica" → "🏠"; "Panoramica" → "Panoramica".</summary>
    private static string IconOf(string label) => label.Split("  ", 2)[0];

    private static string TextOf(string label) => label.Split("  ", 2) is [_, var text] ? text : label;

    private void OnRailItemClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if ((sender as Avalonia.Controls.Control)?.DataContext is RailItem item)
        {
            ShowView(item.Key);
        }
    }

    // ---- Notes list by folder ---------------------------------------------------------------------------------

    /// <summary>The notes the list shows (all, or those matching the filter), before grouping.</summary>
    private IReadOnlyList<NoteView> _shownNotes = [];

    private bool _notesFiltered;

    /// <summary>The text the files are filtered by ("" for all).</summary>
    private string _notesFilter = "";

    /// <summary>The vault's files that are not notes, and all its folders (empty ones too), read on reload.</summary>
    private IReadOnlyList<VaultFileView> _vaultFiles = [];

    private IReadOnlyList<string> _vaultFolders = [];

    /// <summary>Reads the project folder: every folder and every file the notes do not already list (hidden ones skipped).</summary>
    private void ScanVaultFiles()
    {
        var root = _settings.ProjectPath;
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
        {
            _vaultFiles = [];
            _vaultFolders = [];
            return;
        }

        try
        {
            var notes = _notes.Select(n => n.Note.RelativePath.Replace('/', Path.DirectorySeparatorChar)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.Hidden | FileAttributes.System };
            static bool Visible(string relative) => !relative.Replace('\\', '/').Split('/').Any(p => p.StartsWith('.'));
            _vaultFolders = Directory.EnumerateDirectories(root, "*", options).Select(d => Path.GetRelativePath(root, d)).Where(Visible).ToList();
            _vaultFiles = Buddy.Core.Vault.StaleNotes.SafeFiles(root)
                .Select(f => (Full: f, Relative: Path.GetRelativePath(root, f)))
                .Where(f => !notes.Contains(f.Relative))
                .Select(f =>
                {
                    var info = new FileInfo(f.Full);
                    return new VaultFileView(f.Relative, info.Length, info.LastWriteTime);
                })
                .ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _vaultFiles = [];
            _vaultFolders = [];
        }
    }
    private bool _buildingNotes;

    /// <summary>
    /// Fills the notes list: the project's top notes, then each folder, under a heading that folds it. While filtering
    /// every folder is open (the matches must show); a folded folder still lists <paramref name="keep"/>, the note
    /// being read, so it stays selected, and <paramref name="reveal"/>, a note about to be selected. Selects
    /// <paramref name="keep"/> if it is there.
    /// </summary>
    private void BuildNotesList(NoteView? keep, NoteView? reveal = null)
    {
        _buildingNotes = true;
        var selectedFile = NotesList.SelectedItem as VaultFileView;
        try
        {
            // Every entry with its folder: the notes shown, then the other files (those matching the filter while filtering).
            var entries = _shownNotes.Select(n => (Folder: n.Folder, Name: Path.GetFileName(n.Note.RelativePath), Item: (object)n))
                .Concat(_vaultFiles.Where(f => _notesFilter.Length == 0 || f.RelativePath.Contains(_notesFilter, StringComparison.CurrentCultureIgnoreCase))
                    .Select(f => (f.Folder, f.Name, Item: (object)f)))
                .ToList();
            var folders = new HashSet<string>(_notesFiltered ? [] : _vaultFolders, StringComparer.OrdinalIgnoreCase);
            foreach (var entry in entries)
            {
                for (var folder = entry.Folder; folder.Length > 0; folder = Path.GetDirectoryName(folder) ?? "")
                {
                    folders.Add(folder);
                }
            }

            static bool Inside(string folder, string parent) =>
                folder.Equals(parent, StringComparison.OrdinalIgnoreCase)
                || folder.StartsWith(parent + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                || folder.StartsWith(parent + '/', StringComparison.OrdinalIgnoreCase);

            var items = new List<object>();
            void Emit(string parent)
            {
                // Like a code editor: the folders first, then the files, each in name order.
                foreach (var folder in folders.Where(f => string.Equals(Path.GetDirectoryName(f) ?? "", parent, StringComparison.OrdinalIgnoreCase))
                             .OrderBy(f => Path.GetFileName(f), StringComparer.CurrentCultureIgnoreCase))
                {
                    var open = _notesFiltered || !SettingsStore.NotesFolderClosed(folder);
                    items.Add(new NoteFolderHeader(folder, entries.Count(e => Inside(e.Folder, folder)), open));
                    if (open)
                    {
                        Emit(folder);
                    }
                    else
                    {
                        // A folded folder still lists the note being read (it stays selected) and the one about to be.
                        items.AddRange(entries.Where(e => Inside(e.Folder, folder)).Select(e => e.Item)
                            .Where(i => i.Equals(keep) || i.Equals(reveal) || i.Equals(selectedFile)));
                    }
                }

                items.AddRange(entries.Where(e => string.Equals(e.Folder, parent, StringComparison.OrdinalIgnoreCase))
                    .OrderBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase).Select(e => e.Item));
            }

            Emit("");
            NotesList.ItemsSource = items;
            NotesList.SelectedItem = keep is not null && items.Contains(keep) ? keep
                : keep is null && selectedFile is not null && items.Contains(selectedFile) ? selectedFile : null;
        }
        finally
        {
            _buildingNotes = false;
        }

        if (NotesList.SelectedItem is not VaultFileView && !Equals(NotesList.SelectedItem, keep))
        {
            OnNoteSelectionChanged(); // the note on screen is gone (filtered out, deleted): the view follows
        }
    }

    private void ToggleNotesFolder(string folder, NoteView? keep)
    {
        if (!_notesFiltered)
        {
            SettingsStore.SetNotesFolderClosed(folder, !SettingsStore.NotesFolderClosed(folder));
        }

        BuildNotesList(keep);
    }

    /// <summary>A folded group's badge: its pages' numbers added up ("3/5" counts are kept apart: "3/5 · 4").</summary>
    private static string FoldedBadge(IEnumerable<NavItem> pages)
    {
        var badges = pages.Select(p => p.Badge).Where(b => b.Length > 0).ToList();
        var sum = badges.Select(b => int.TryParse(b, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : (int?)null)
            .OfType<int>().Sum();
        var others = badges.Where(b => !int.TryParse(b, NumberStyles.None, CultureInfo.InvariantCulture, out _));
        return string.Join(" · ", others.Concat(sum > 0 ? [sum.ToString(CultureInfo.InvariantCulture)] : []));
    }

    /// <summary>On showing a page: if its group is folded it opens for now, until the page changes or it is folded again.</summary>
    private void OpenGroupOf(string page)
    {
        var group = GroupOf(page);
        _forcedOpenGroup = group.Length > 0 && GroupClosed(group) ? group : null;
    }

    private void ToggleNavGroup(string headerKey)
    {
        var group = headerKey[HeaderPrefix.Length..];
        var open = !GroupClosed(group) || group == _forcedOpenGroup;
        SetGroupClosed(group, open);
        if (group == _forcedOpenGroup)
        {
            _forcedOpenGroup = null; // folded again by hand: it stays folded, the page stays on screen
        }

        _switchingView = true;
        BuildNav();
        _switchingView = false;
    }
}
