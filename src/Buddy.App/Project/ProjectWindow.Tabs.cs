using Avalonia.Controls;
using Buddy.Core;
using Buddy.Core.Vault;

namespace Buddy.App.Project;

/// <summary>
/// Pages made of tabs: related pages under one entry of the side bar (Obiettivi and Azienda, Bacheca and Archivio, the tests, the trends,
/// people and episodes, the talks, decisions and glossary). Each opens on the tab shown last; a tab that simple mode
/// or the work mode leaves out is not offered, and with one tab left the strip is not shown at all.
/// </summary>
public partial class ProjectWindow
{
    private static readonly (string Key, (string Key, string Label)[] Tabs)[] TabbedPages =
    [
        ("objectives", [("goals", "Obiettivi"), ("company", "Azienda")]),
        ("work", [("board", "Attivi"), ("calendar", "Calendario"), ("archive", "Archivio")]),
        ("tests", [("manualtests", "Test manuali"), ("webtests", "Test web")]),
        ("progress", [("week", "Settimana"), ("flow", "Flusso"), ("costs", "Costi"), ("profile", "Il mio profilo")]),
        ("persons", [("people", "Persone"), ("episodes", "Episodi")]),
        ("talks", [("calls", "Trascrizioni"), ("registry", "Registro"), ("commitments", "Impegni")]),
        ("reference", [("health", "Stato"), ("decisions", "Decisioni"), ("pending", "Da decidere"), ("risks", "Rischi"), ("notdoing", "Non facciamo"), ("glossary", "Glossario")]),
    ];

    /// <summary>The tab each page with tabs showed last, in this window.</summary>
    private readonly Dictionary<string, string> _lastTab = [];

    private static (string Key, string Label)[]? TabsOf(string page) =>
        TabbedPages.FirstOrDefault(p => p.Key == page).Tabs;

    private static bool IsTab(string key) => TabbedPages.Any(p => p.Tabs.Any(t => t.Key == key));

    /// <summary>The side bar's entry for a page: its page with tabs for a tab, the page itself otherwise.</summary>
    private static string NavKeyOf(string view) =>
        TabbedPages.FirstOrDefault(p => p.Tabs.Any(t => t.Key == view)).Key ?? view;

    /// <summary>Whether a page (or a page with tabs: any of its tabs) is offered: simple mode, a company's project.</summary>
    private bool PageEnabled(string key) =>
        TabsOf(key) is { } tabs
            ? tabs.Any(t => PageEnabled(t.Key))
            : (!_settings.Assistant.SimpleMode || !SimpleMode.AdvancedPages.Contains(key))
              && (key != "company" || SharedNotes.Has(_settings)); // only for a project of a company

    /// <summary>Enabled and part of the work mode (strategy, execution).</summary>
    private bool PageInMode(string key) =>
        TabsOf(key) is { } tabs
            ? tabs.Any(t => PageInMode(t.Key))
            : PageEnabled(key) && WorkModes.Shows(_settings.WorkMode, key);

    /// <summary>Shown in the side bar: offered, and in the work mode and not hidden unless it is on screen.</summary>
    private bool PageAllowed(string key) => PageEnabled(key) && (key == NavKeyOf(_view) || PageInMode(key));

    /// <summary>The tab to show for <paramref name="key"/>: a page with tabs → the one shown last (or its first one).</summary>
    private string TabToShow(string key)
    {
        if (TabsOf(key) is { } tabs)
        {
            var offered = tabs.Where(t => PageInMode(t.Key)).Select(t => t.Key).DefaultIfEmpty(tabs[0].Key).ToList();
            return _lastTab.TryGetValue(key, out var last) && offered.Contains(last) ? last : offered[0];
        }

        if (IsTab(key))
        {
            _lastTab[NavKeyOf(key)] = key;
        }

        return key;
    }

    /// <summary>The tab strip under the title, for a page with tabs, with the tab on screen highlighted.</summary>
    private void ShowPageTabs()
    {
        PageTabs.Children.Clear();
        var tabs = TabsOf(NavKeyOf(_view))?.Where(t => t.Key == _view || PageInMode(t.Key)).ToList() ?? [];
        PageTabsBar.IsVisible = tabs.Count > 1;
        if (!PageTabsBar.IsVisible)
        {
            return;
        }

        foreach (var (key, label) in tabs)
        {
            var tab = new Button { Content = label, Classes = { "pagetab" } };
            Avalonia.Automation.AutomationProperties.SetName(tab, $"Scheda {label}");
            if (key == _view)
            {
                tab.Classes.Add("on");
            }

            tab.Click += (_, _) => ShowView(key);
            PageTabs.Children.Add(tab);
        }
    }
}
