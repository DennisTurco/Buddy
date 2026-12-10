using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Buddy.Core.Vault;

namespace Buddy.App.Project;

/// <summary>
/// 🧪 Test manuali: the tasks' checklists, ticked here and written back to their note, with their screenshots,
/// export and update by Claude.
/// </summary>
public partial class ProjectWindow
{
    private void RenderTests(string filter)
    {
        var titles = (_board?.Columns ?? []).SelectMany(c => c.Items).Where(i => i.Id is not null)
            .GroupBy(i => i.Id!).ToDictionary(g => g.Key, g => g.First().Title.Replace("`", ""));

        // Manual tests
        _manualDocs = _vault.IsAvailable
            ? _allManualTests
                .Select(d => new ManualDocView(d, d.TaskId is { } id ? titles.GetValueOrDefault(id) : null))
                .Where(d => filter.Length == 0 || d.Title.Contains(filter, StringComparison.CurrentCultureIgnoreCase)
                            || d.Doc.Sections.SelectMany(s => s.Lines).Any(l => l.Text.Contains(filter, StringComparison.CurrentCultureIgnoreCase)))
                .ToList()
            : [];
        var selectedPath = (ManualDocsList.SelectedItem as ManualDocView)?.Doc.RelativePath ?? _shownManual?.Doc.RelativePath;

        // Replacing the list clears the selection for a moment: those selection changes must not rebuild the
        // checklist (it would jump back to the top after every tick); it is shown once, below.
        _refillingManualDocs = true;
        try
        {
            ManualDocsList.ItemsSource = _manualDocs;
            ManualDocsList.SelectedItem = _manualDocs.FirstOrDefault(d => d.Doc.RelativePath == selectedPath) ?? _manualDocs.FirstOrDefault();
        }
        finally
        {
            _refillingManualDocs = false;
        }
        NoManualTests.IsVisible = _manualDocs.Count == 0;
        ((Control)ManualDocsList.Parent!).IsVisible = _manualDocs.Count > 0;
        ManualDocPanel.IsVisible = _manualDocs.Count > 0;
        ShowManualDoc(ManualDocsList.SelectedItem as ManualDocView);

        // Web tests
        var scripts = _vault.IsAvailable ? TestNotes.Scripts(_vault).Select(sc => new ScriptView(sc))
            .Where(sc => filter.Length == 0 || sc.Name.Contains(filter, StringComparison.CurrentCultureIgnoreCase)
                         || sc.Covers?.Contains(filter, StringComparison.CurrentCultureIgnoreCase) == true).ToList() : [];
        ScriptsList.ItemsSource = scripts;
        NoScripts.IsVisible = scripts.Count == 0;

        var shots = TestNotes.Screenshots(_settings.ProjectPath)
            .Where(sh => filter.Length == 0 || sh.Caption.Contains(filter, StringComparison.CurrentCultureIgnoreCase)
                         || sh.TaskId?.Contains(filter, StringComparison.OrdinalIgnoreCase) == true)
            .ToList();
        ShotGroups.ItemsSource = shots
            .GroupBy(sh => sh.TaskId)
            .Select(g => new ShotGroupView(
                g.Key is { } id ? (titles.GetValueOrDefault(id) is { } title ? $"{id} · {title}" : id) : "Altre immagini",
                g.OrderBy(sh => sh.Step ?? int.MaxValue).ThenBy(sh => sh.Caption).Select(sh => new ShotView(sh, Thumbnail(sh.FullPath))).ToList()))
            .ToList();
        NoShots.IsVisible = shots.Count == 0;
    }

    /// <summary>A small copy of a screenshot, decoded once per file version.</summary>
    private Avalonia.Media.Imaging.Bitmap? Thumbnail(string path)
    {
        var stamp = File.GetLastWriteTimeUtc(path);
        if (_thumbnails.TryGetValue(path, out var cached) && cached.Stamp == stamp)
        {
            return cached.Image;
        }

        Avalonia.Media.Imaging.Bitmap? image = null;
        try
        {
            using var stream = File.OpenRead(path);
            image = Avalonia.Media.Imaging.Bitmap.DecodeToWidth(stream, 460);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            // Not an image Avalonia can read: the caption still shows.
        }

        _thumbnails[path] = (stamp, image);
        return image;
    }

    private void ShowManualDoc(ManualDocView? doc)
    {
        // Same note, same lines (e.g. the reload after ticking a box): keep the view and its scroll position.
        var key = doc is null ? "" : doc.Doc.RelativePath + "\n" + string.Join('\n', doc.Doc.Sections.SelectMany(s => s.Lines).Select(l => l.Raw));
        var shownKey = _shownManual is null ? "" : _shownManual.Doc.RelativePath + "\n" + string.Join('\n', ShownRawLines());
        if (doc is not null && key == shownKey)
        {
            _shownManual = doc;
            return;
        }

        // The same checklist changed (e.g. edited in Obsidian or by Claude): rebuilt, but the reader stays where they were.
        var samePage = doc is not null && _shownManual?.Doc.RelativePath == doc.Doc.RelativePath;
        var offset = ManualScroller.Offset;
        _shownManual = doc;
        if (doc is null)
        {
            return;
        }

        ManualTitle.Text = doc.Title;
        ManualIntro.Markdown = NoteLinks.ToMarkdown(doc.Doc.Intro);
        ManualIntro.IsVisible = doc.Doc.Intro.Length > 0;
        ManualUpdateButton.IsVisible = doc.TaskId is not null && _skills.Contains("test-manuali");
        _shownChecks = [];
        _shownLines = doc.Doc.Sections.SelectMany(s => s.Lines).ToList();
        ManualSections.ItemsSource = doc.Doc.Sections.Select(section =>
        {
            var items = new List<object>();
            var text = new List<string>();
            void Flush()
            {
                if (text.Count > 0 && string.Join('\n', text).Trim() is { Length: > 0 } markdown)
                {
                    items.Add(new ManualTextView(NoteLinks.ToMarkdown(markdown)));
                }

                text.Clear();
            }

            foreach (var line in section.Lines)
            {
                if (line.IsCheck)
                {
                    Flush();
                    var check = new CheckView(line, (c, done) => Tick(doc, c, done));
                    _shownChecks.Add(check);
                    items.Add(check);
                }
                else
                {
                    text.Add(line.Raw);
                }
            }

            Flush();
            var cases = section.Lines.Where(l => l.IsCheck && !l.IsStruck).ToList();
            return new ManualSectionView(section.Title, cases.Count == 0 ? "" : $"{cases.Count(l => l.Checked)}/{cases.Count}", items);
        }).ToList();
        UpdateManualProgress();
        if (samePage)
        {
            // After the new items are laid out, or the offset would be clamped to the still-empty content.
            Dispatcher.UIThread.Post(() => ManualScroller.Offset = offset, DispatcherPriority.Loaded);
        }
        else
        {
            ManualScroller.Offset = new Vector(0, 0);
        }

        RefreshPageFind();
    }

    private bool _refillingManualDocs;

    /// <summary>The raw lines of the shown checklist as they are now (ticks applied).</summary>
    private IEnumerable<string> ShownRawLines() =>
        _shownLines.Select(l => _shownChecks.FirstOrDefault(c => c.Line.Index == l.Index)?.Line.Raw ?? l.Raw);

    private bool Tick(ManualDocView doc, CheckView check, bool done)
    {
        try
        {
            VaultWriter.SetCheckbox(FullPath(doc.Doc.RelativePath), check.Line.Index, check.Line.Raw, done);
            Dispatcher.UIThread.Post(UpdateManualProgress);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _ = Settings.Dialogs.ShowMessageAsync(this, ex.Message);
            Reload();
            return false;
        }
    }

    private void UpdateManualProgress()
    {
        var cases = _shownChecks.Where(c => !c.IsStruck).ToList();
        var done = cases.Count(c => c.IsChecked);
        var redo = cases.Count(c => c.IsRedo && !c.IsChecked);
        ManualBar.Value = cases.Count == 0 ? 0 : done * 100.0 / cases.Count;
        ManualBar.Classes.Set("done", cases.Count > 0 && done == cases.Count);
        ManualProgress.Text = cases.Count == 0 ? "nessun caso"
            : $"{done}/{cases.Count} casi" + (redo > 0 ? $" · 🔁 {redo} da rifare" : "") + (done == cases.Count ? " · ✅ completato" : "");
    }

    private void OnManualUpdateClick(object? sender, RoutedEventArgs e)
    {
        if (_shownManual?.TaskId is { } id)
        {
            ClaudeRequested?.Invoke($"/test-manuali {id}");
        }
    }

    /// <summary>
    /// "📄 Esporta in Word": the ticked cases of the checklist in a .docx, saved where the user chooses (Downloads by
    /// default), then shown in its folder, ready to attach to the card.
    /// </summary>
    private async void OnManualExportClick(object? sender, RoutedEventArgs e)
    {
        if (_shownManual is not { } shown)
        {
            return;
        }

        // The checklist as it is now on disk (ticks made here included).
        var doc = TestNotes.ManualTests(_vault, _settings.TaskIdPattern).FirstOrDefault(d => d.RelativePath == shown.Doc.RelativePath) ?? shown.Doc;
        if (ManualTestReport.DoneCases(doc).Count == 0
            && !await Settings.Dialogs.ConfirmAsync(this, "Nessun caso è ancora spuntato: esporto comunque il documento (vuoto)?"))
        {
            return;
        }

        var downloads = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        var file = await StorageProvider.SaveFilePickerAsync(new Avalonia.Platform.Storage.FilePickerSaveOptions
        {
            Title = "Salva i test fatti in Word",
            SuggestedFileName = ManualTestReport.FileName(doc),
            DefaultExtension = "docx",
            SuggestedStartLocation = Directory.Exists(downloads) ? await StorageProvider.TryGetFolderFromPathAsync(new Uri(downloads)) : null,
            FileTypeChoices = [new Avalonia.Platform.Storage.FilePickerFileType("Documento Word") { Patterns = ["*.docx"] }],
        });
        if (file is null || Avalonia.Platform.Storage.StorageProviderExtensions.TryGetLocalPath(file) is not { } path)
        {
            return;
        }

        try
        {
            var title = doc.TaskId is { } id && (_board?.Columns ?? []).SelectMany(c => c.Items).FirstOrDefault(i => i.Id == id) is { } item
                ? item.Title.Replace("`", "")
                : null;
            ManualTestReport.Write(doc, title, path);
            Shell.Open(Path.GetDirectoryName(path)!);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await Settings.Dialogs.ShowMessageAsync(this, $"Non riesco a salvare il documento: {ex.Message}");
        }
    }

    private void OnManualEditClick(object? sender, RoutedEventArgs e)
    {
        if (_shownManual is { } doc && OpenInNotesView(doc.Doc.RelativePath))
        {
            OnEditNoteClick(sender, e);
        }
    }

    private void OnManualObsidianClick(object? sender, RoutedEventArgs e)
    {
        if (_shownManual is { } doc)
        {
            OpenInObsidian(doc.Doc.RelativePath);
        }
    }

    private void OnCardManualTestsClick(object? sender, RoutedEventArgs e)
    {
        if (_selected?.Id is { } id && _manualDocs.FirstOrDefault(d => d.TaskId == id) is { } doc)
        {
            ShowView("manualtests");
            ManualDocsList.SelectedItem = doc;
        }
    }
}
