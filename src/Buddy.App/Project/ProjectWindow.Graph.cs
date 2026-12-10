using Avalonia.Controls;
using Avalonia.Interactivity;
using Buddy.Core.Vault;

namespace Buddy.App.Project;

/// <summary>
/// 🕸 Grafo: the graph of the notes and its options, and a link from one note to another added from its menu.
/// </summary>
public partial class ProjectWindow
{
    private void ApplyGraph()
    {
        if (_graph is null)
        {
            return;
        }

        Graph.SetGraph(_graph, GraphOrphans.IsChecked == true, GraphMissing.IsChecked == true, GraphByTask.IsChecked == true);
        GraphLegend.ItemsSource = Graph.Legend
            .Select(l => new GraphLegendItem(l.Folder, new Avalonia.Media.SolidColorBrush(l.Color)))
            .ToList();
        UpdateSubtitle();
    }

    private void OnGraphOptionChanged(object? sender, RoutedEventArgs e) => ApplyGraph();

    private void OnGraphFitClick(object? sender, RoutedEventArgs e) => Graph.FitToView();

    private void OnGraphRelayoutClick(object? sender, RoutedEventArgs e) => Graph.Relayout();

    private void OnGraphNoteActivated(string relativePath) => OpenInNotesView(relativePath);

    /// <summary>Right click on a note of the graph: open it, or link it to another note.</summary>
    private void OnGraphNoteContext(string relativePath)
    {
        var open = new MenuItem { Header = "📄 Apri la nota" };
        open.Click += (_, _) => OpenInNotesView(relativePath);
        var link = new MenuItem { Header = "🔗 Collega a un'altra nota…" };
        link.Click += async (_, _) => await LinkNoteAsync(relativePath);
        var menu = new ContextMenu { Items = { open, link }, Placement = PlacementMode.Pointer };
        menu.Open(Graph);
    }

    /// <summary>
    /// Asks for the other note and writes "- [[Other]]" under "## Collegamenti" in <paramref name="relativePath"/>;
    /// the graph redraws with the new edge (the vault watcher would too, a moment later).
    /// </summary>
    internal async Task LinkNoteAsync(string relativePath)
    {
        var from = _notes.FirstOrDefault(n => SamePath(n.Note.RelativePath, relativePath));
        if (from is null)
        {
            return;
        }

        var choices = _notes
            .Where(n => n != from)
            .OrderBy(n => n.Title, StringComparer.CurrentCultureIgnoreCase)
            .Select(n => new Settings.Dialogs.Choice(n.Title, n.Folder.Replace('\\', '/'), n.Note.RelativePath))
            .ToList();
        var target = await Settings.Dialogs.PickAsync(this, "Collega a un'altra nota",
            $"Aggiungi in «{from.Title}» un collegamento verso:", choices);
        if (target is null || _notes.FirstOrDefault(n => n.Note.RelativePath == target) is not { } to)
        {
            return;
        }

        // [[Title]] as Obsidian writes it; the path when two notes share the title.
        var link = _notes.Count(n => n.Title.Equals(to.Title, StringComparison.OrdinalIgnoreCase)) > 1
            ? Path.ChangeExtension(to.Note.RelativePath, null).Replace('\\', '/')
            : to.Title;
        var added = false;
        if (await WriteAsync(() => added = VaultWriter.AddLink(FullPath(from.Note.RelativePath), link, to.Title)))
        {
            if (!added)
            {
                await Settings.Dialogs.ShowMessageAsync(this, $"«{from.Title}» è già collegata a «{to.Title}».");
                return;
            }

            AfterEdit();
            Graph.FocusNote(from.Note.RelativePath.Replace('\\', '/'));
        }
    }

    private static bool SamePath(string a, string b) =>
        string.Equals(a.Replace('\\', '/'), b.Replace('\\', '/'), StringComparison.OrdinalIgnoreCase);

    /// <summary>"🕸" in the note viewer: the graph centred on the note being read.</summary>
    private void OnShowNoteInGraphClick(object? sender, RoutedEventArgs e)
    {
        if (NotesList.SelectedItem is NoteView note)
        {
            ShowView("graph");
            Graph.FocusNote(note.Note.RelativePath);
        }
    }
}
