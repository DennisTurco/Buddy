using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Buddy.App.Chat;

namespace Buddy.App.Project;

/// <summary>
/// The window's frame around the pages: the project switcher and Claude's usage in the header, the side bar and the
/// notes list that fold away, and the side bar's "⋯" menu (vault folder, reread, report a bug, ask for a feature, donate).
/// </summary>
public partial class ProjectWindow
{
    private void OnProjectSwitcherClick(object? sender, RoutedEventArgs e)
    {
        BuildProjectMenu();
        _projectMenu.Open(ProjectSwitcher);
    }

    private void BuildProjectMenu()
    {
        _projectMenu.Items.Clear();
        foreach (var preset in _settings.Presets.OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            var current = string.Equals(preset.Name, _settings.ActivePreset, StringComparison.OrdinalIgnoreCase);
            var item = new MenuItem
            {
                Header = preset.Name,
                ToggleType = MenuItemToggleType.Radio,
                IsChecked = current,
            };
            ToolTip.SetTip(item, preset.ProjectPath);
            if (!current)
            {
                item.Click += (_, _) => PresetRequested?.Invoke(preset.Name);
            }

            _projectMenu.Items.Add(item);
        }

        if (_settings.Presets.Count > 0)
        {
            _projectMenu.Items.Add(new Separator());
        }

        var create = new MenuItem { Header = "＋ Nuovo progetto…" };
        create.Click += (_, _) => PresetRequested?.Invoke(null);
        _projectMenu.Items.Add(create);
    }

    private void OnUsageChanged() => Dispatcher.UIThread.Post(ShowUsage);

    /// <summary>Redraws the usage card (snapshots, after changing the folded state from outside).</summary>
    internal void RefreshUsage() => ShowUsage();

    private void ShowUsage()
    {
        UsageCard.IsVisible = _usage is not null;
        if (_usage is not { } usage)
        {
            return;
        }

        var today = usage.Day == DateOnly.FromDateTime(DateTime.Today);
        UsageCost.Text = $"{(today ? usage.TodayCost : 0).ToString("0.00", Italian)} $";
        UsageTurns.Text = today && usage.TodayTurns > 0 ? $"{usage.TodayTurns} turni" : "";
        ToolTip.SetTip(UsageCard, usage.Describe().Replace("**", ""));
        var limits = usage.Limits.Select(LimitView.From).ToList();
        UsageLimits.ItemsSource = limits;

        // Why they are missing or old: no login, too many requests… ("not read yet" only before the first answer).
        UsageNoLimits.Text = usage.LimitsProblem is { } problem
            ? problem + (limits.Count > 0 && usage.LimitsReadAt is { } read ? $" Dati delle {read.ToLocalTime():H:mm}." : "")
            : "Limiti non ancora letti.";
        UsageNoLimits.IsVisible = limits.Count == 0 || usage.LimitsProblem is not null;

        // Folded: one line with today's cost and the 5-hour share, instead of the whole card.
        var folded = SettingsStore.UsageFolded;
        UsageDetails.IsVisible = !folded;
        UsageTurns.IsVisible = !folded;
        UsageChevron.Text = folded ? "▸" : "▾";
        var fiveHours = usage.Limits.FirstOrDefault(l => l.Type == "five_hour");
        UsageTitle.Text = folded
            ? $"💳 {UsageCost.Text}" + (fiveHours is null ? "" : $" · 5 ore {fiveHours.PercentText}")
            : "💳 Claude oggi";
    }

    private void OnUsageHeaderPressed(object? sender, Avalonia.Input.PointerPressedEventArgs e)
    {
        SettingsStore.UsageFolded = !SettingsStore.UsageFolded;
        ShowUsage();
        e.Handled = true;
    }

    // ---- Collapsible side bar and notes list ------------------------------------------------------------------

    /// <summary>Hides or shows the side bar and the notes list as remembered: hidden, their columns take no room.</summary>
    private void ApplyPanelsCollapsed()
    {
        var sideBar = SettingsStore.SidebarCollapsed;
        SideBar.IsVisible = !sideBar;
        SideRail.IsVisible = sideBar; // folded to its icons, not gone
        MainGrid.ColumnDefinitions[0].Width = sideBar ? new GridLength(56) : new GridLength(220);
        SideBarToggleIcon.Data = FoldIcon(sideBar);
        ToolTip.SetTip(SideBarToggle, sideBar ? "Mostra la barra laterale (Ctrl+B)" : "Nascondi la barra laterale (Ctrl+B)");

        var list = SettingsStore.NotesListCollapsed;
        NotesListPanel.IsVisible = !list;
        NotesView.ColumnDefinitions[0].Width = list ? new GridLength(0) : new GridLength(250);
        NotesView.ColumnDefinitions[1].Width = list ? new GridLength(0) : new GridLength(14);
        NotesListToggleIcon.Data = FoldIcon(list);
        ToolTip.SetTip(NotesListToggle, list ? "Mostra l'elenco delle note (Ctrl+Shift+B)" : "Nascondi l'elenco delle note (Ctrl+Shift+B)");
    }

    /// <summary>The panel icon with the arrow pointing where the panel goes: in (hidden) or out (shown).</summary>
    private static Avalonia.Media.Geometry? FoldIcon(bool hidden) =>
        Application.Current?.TryFindResource(hidden ? "IconPanelShow" : "IconPanelHide", out var icon) == true
            ? icon as Avalonia.Media.Geometry
            : null;

    private void ToggleSideBar()
    {
        SettingsStore.SidebarCollapsed = !SettingsStore.SidebarCollapsed;
        ApplyPanelsCollapsed();
    }

    private void ToggleNotesList()
    {
        SettingsStore.NotesListCollapsed = !SettingsStore.NotesListCollapsed;
        ApplyPanelsCollapsed();
    }

    private void OnSideBarToggleClick(object? sender, RoutedEventArgs e) => ToggleSideBar();

    private void OnNotesListToggleClick(object? sender, RoutedEventArgs e) => ToggleNotesList();

    private async void OnOpenVaultFolderClick(object? sender, RoutedEventArgs e)
    {
        try
        {
            ObsidianLauncher.OpenFolder(_settings);
        }
        catch (DirectoryNotFoundException ex)
        {
            await Settings.Dialogs.ShowMessageAsync(this, ex.Message);
        }
    }

    private void OnRefreshClick(object? sender, RoutedEventArgs e) => Reload();

    /// <summary>Where a bug report or a feature request can go: Buddy itself or the project's GitHub repository.</summary>
    private async Task<MenuItem[]> IssueTargetsAsync(Buddy.Core.Repo.IssueKind kind)
    {
        _repo ??= new Buddy.Core.Repo.GitRepo(Microsoft.Extensions.Options.Options.Create(_settings), TimeProvider.System);
        var project = _repo.IsAvailable ? Buddy.Core.Repo.GitHubLinks.FromRemote(await _repo.GetRemoteUrlAsync()) : null;

        var onBuddy = new MenuItem { Header = $"Su Buddy ({Buddy.Core.Repo.GitHubLinks.Buddy})" };
        onBuddy.Click += (_, _) => Shell.Open(Buddy.Core.Repo.GitHubLinks.NewIssueUrl(Buddy.Core.Repo.GitHubLinks.Buddy, kind,
            typeof(ProjectWindow).Assembly.GetName().Version?.ToString(3), System.Runtime.InteropServices.RuntimeInformation.OSDescription));
        var onProject = new MenuItem
        {
            Header = project is null ? "Sul progetto (il repository non è su GitHub)" : $"Sul progetto ({project})",
            IsEnabled = project is not null,
        };
        if (project is not null)
        {
            onProject.Click += (_, _) => Shell.Open(Buddy.Core.Repo.GitHubLinks.NewIssueUrl(project, kind));
        }

        return [onBuddy, onProject];
    }

    /// <summary>
    /// The side bar's "⋯": the vault's folder, reread the notes, report a bug, ask for a feature, donate. Kept out of
    /// sight so the side bar's foot holds only the quick note, the ideas and Obsidian.
    /// </summary>
    private async void OnSideMoreClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button button)
        {
            return;
        }

        var folder = new MenuItem { Header = "Apri la cartella del vault", Icon = Icons.Of("IconFolder", size: 13) };
        folder.Click += (s, a) => OnOpenVaultFolderClick(s, a);
        var refresh = new MenuItem { Header = "Rileggi le note", Icon = Icons.Of("IconRefresh", size: 13) };
        ToolTip.SetTip(refresh, "Si aggiorna anche da sola");
        refresh.Click += (_, _) => Reload();
        var bug = new MenuItem
        {
            Header = "Segnala un bug", Icon = Icons.Of("IconBug", size: 13),
            ItemsSource = await IssueTargetsAsync(Buddy.Core.Repo.IssueKind.Bug),
        };
        var feature = new MenuItem
        {
            Header = "Chiedi una funzionalità", Icon = Icons.Of("IconSparkles", size: 13),
            ItemsSource = await IssueTargetsAsync(Buddy.Core.Repo.IssueKind.Feature),
        };
        var donate = new MenuItem { Header = "Sostieni Buddy (PayPal)", Icon = Icons.Of("IconHeart", size: 13) };
        donate.Click += (s, a) => OnDonateClick(s, a);

        // A ContextMenu, not a MenuFlyout: the flyout does not open on X11.
        var menu = new ContextMenu
        {
            Placement = PlacementMode.TopEdgeAlignedRight,
            PlacementTarget = button,
            ItemsSource = new Control[] { folder, refresh, new Separator(), bug, feature, donate },
        };
        button.ContextMenu = menu;
        menu.Open(button);
    }

    private void OnDonateClick(object? sender, RoutedEventArgs e) => Shell.Open(Buddy.Core.Repo.GitHubLinks.DonationUrl);

    private async void OnOpenVaultClick(object? sender, RoutedEventArgs e)
    {
        try
        {
            ObsidianLauncher.OpenProject(_settings);
        }
        catch (DirectoryNotFoundException ex)
        {
            await Settings.Dialogs.ShowMessageAsync(this, ex.Message);
        }
    }
}
