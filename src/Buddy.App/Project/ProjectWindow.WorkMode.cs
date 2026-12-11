using Avalonia.Controls;
using Avalonia.Interactivity;
using Buddy.Core;
using Buddy.Core.Vault;

namespace Buddy.App.Project;

/// <summary>
/// The switch at the top of the side bar: everything, 🧭 Strategia or ⚙ Operativa (<see cref="WorkModes"/>). A mode
/// keeps in the side bar only its pages (your own pages always stay; the others are in Ctrl+K) and, in strategy,
/// Claude answers about goals and choices rather than code. The overview follows: in strategy the latest decisions
/// and the open points take the place of the flow's charts.
/// </summary>
public partial class ProjectWindow
{
    /// <summary>Set by the app: tells the chat and saves the mode with the project. Without it the mode lasts this run.</summary>
    internal Action<string>? WorkModeChanged { get; set; }

    /// <summary>Lights the button of the current mode.</summary>
    private void ShowWorkMode()
    {
        var mode = WorkModes.Normalize(_settings.WorkMode);
        foreach (var button in new[] { WorkModeAll, WorkModeStrategy, WorkModeExecution })
        {
            button.Classes.Set("on", (button.Tag as string ?? "") == mode);
        }
    }

    private void OnWorkModeClick(object? sender, RoutedEventArgs e)
    {
        if ((sender as Button)?.Tag is string tag)
        {
            SetWorkMode(tag);
        }
    }

    /// <summary>Switches mode; a page on screen that the mode does not show gives way to the overview.</summary>
    internal void SetWorkMode(string mode)
    {
        mode = WorkModes.Normalize(mode);
        if (mode == WorkModes.Normalize(_settings.WorkMode))
        {
            return;
        }

        WorkModeChanged?.Invoke(mode); // before the change: the chat says it only when the mode is new
        _settings.WorkMode = mode;
        FeatureUsed?.Invoke("mode:" + (mode.Length == 0 ? "all" : mode));
        ShowWorkMode();
        if (!_view.StartsWith(PagePrefix, StringComparison.Ordinal) && !WorkModes.Shows(mode, _view))
        {
            ShowView("overview");
        }

        Reload();
    }

    /// <summary>The overview for the mode: strategy shows decisions and open points and leaves out the flow's charts.</summary>
    private void RenderWorkModeOverview()
    {
        var strategy = WorkModes.Normalize(_settings.WorkMode) == WorkModes.Strategy;
        StrategyPanel.IsVisible = strategy;
        OverviewTop.IsVisible = !strategy;
        ChecksPanel.IsVisible = !strategy;
        if (strategy)
        {
            RecentPanel.IsVisible = false;
        }
        else
        {
            return;
        }

        var note = NoteTitled(Decisions.Note);
        var decisions = (note is null ? [] : Decisions.Parse(note.Content, _settings.TaskIdPattern))
            .Take(5)
            .Select(d => new StrategyLine(PlainTitle(d.What, 160),
                string.Join(" · ", new[] { d.Date?.ToString("d MMM yyyy", Italian), d.Why is null ? null : "perché: " + PlainTitle(d.Why, 140) }.OfType<string>())))
            .ToList();
        StrategyDecisions.ItemsSource = decisions;
        NoDecisions.IsVisible = decisions.Count == 0;

        _openPoints = Memory.OpenPoints(_vault.Notes);
        StrategyOpenPoints.ItemsSource = _openPoints.Select(p => new StrategyLine(PlainTitle(p, 200))).ToList();
        NoOpenPoints.IsVisible = _openPoints.Count == 0;
    }

    private IReadOnlyList<string> _openPoints = [];

    private void OnStrategyDecisionsClick(object? sender, RoutedEventArgs e) => ShowView("decisions");

    /// <summary>Puts in the chat a request to reason on the open points (or on the next choice), to edit before sending.</summary>
    private void OnStrategyAskClick(object? sender, RoutedEventArgs e) =>
        AskRequested?.Invoke(_openPoints.Count == 0
            ? "/c Aiutami a capire qual è la prossima scelta importante per il progetto: opzioni, rischi e cosa mi serve sapere per decidere."
            : "/c Ragioniamo sui punti aperti del progetto: per i più importanti dammi le opzioni, i rischi e una raccomandazione.\n"
              + string.Join("\n", _openPoints.Select(p => "- " + p)));
}
