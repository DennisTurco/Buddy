using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Buddy.Core;
using Buddy.Core.Vault;

using Buddy.App.Chat;

namespace Buddy.App.Project;

/// <summary>Asks the AI for ideas: the prompt and whether to use Claude; returns its answer or why it failed.</summary>
public delegate Task<(bool Ok, string Text)> IdeaSource(string prompt, bool useClaude, CancellationToken cancellationToken);

/// <summary>
/// "💡 Nuove idee": what the user would like to add to the project → a few ideas from Claude or the local model, each
/// with a tick box; only the ticked ones are written into To-do Appunti ("- data · 💡 idea"). Once added they can be
/// taken back, or sorted at once with /smista.
/// </summary>
public sealed class IdeasWindow : Window
{
    private readonly ProjectBoard _board;
    private readonly string? _scheda;
    private readonly string _inboxPath;
    private readonly IdeaSource _source;
    private readonly TextBox _request = new()
    {
        AcceptsReturn = true,
        TextWrapping = TextWrapping.Wrap,
        MinHeight = 90,
        PlaceholderText = "es. «più statistiche per il docente», «rendere più veloce la correzione», «idee per coinvolgere gli studenti»",
    };

    private readonly ComboBox _count = new() { ItemsSource = new[] { 3, 5, 8 }, SelectedIndex = 1, MinWidth = 70 };
    private readonly ComboBox _model = new() { ItemsSource = new[] { "Claude", "Modello locale" }, SelectedIndex = 0, MinWidth = 150 };
    private readonly Button _generate = new() { Content = Icons.Label("💡 Genera"), IsDefault = true };
    private readonly ProgressBar _busy = new() { IsIndeterminate = true, IsVisible = false, Margin = new Thickness(0, 10, 0, 0) };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0) };
    private readonly StackPanel _results = new() { Spacing = 6, Margin = new Thickness(0, 8, 0, 0) };
    private readonly StackPanel _chooseButtons = new() { Orientation = Orientation.Horizontal, Spacing = 6, IsVisible = false, Margin = new Thickness(0, 12, 0, 0) };
    private readonly StackPanel _afterButtons = new() { Orientation = Orientation.Horizontal, Spacing = 6, IsVisible = false, Margin = new Thickness(0, 12, 0, 0) };
    private readonly Button _add = new() { FontWeight = FontWeight.SemiBold };
    private readonly Button _toggleAll = new();
    private readonly List<(string Idea, CheckBox Box)> _choices = [];
    private CancellationTokenSource? _running;
    private List<string> _added = [];

    public IdeasWindow(ProjectBoard board, string? scheda, string inboxPath, BuddySettings settings, IdeaSource source)
    {
        _board = board;
        _scheda = scheda;
        _inboxPath = inboxPath;
        _source = source;

        Title = "Nuove idee";
        Width = 640;
        Height = 600;
        MinWidth = 480;
        MinHeight = 420;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Appearance.Apply(this, settings.Appearance, font: false);
        RequestedThemeVariant = Appearance.Variant(settings.Appearance);
        Appearance.ApplyControls(this, settings.Appearance);
        Background = (IBrush)Resources["Paper"]!;

        var undo = new Button { Content = "Togli queste idee" };
        undo.Click += async (_, _) => await UndoAsync();
        var sort = new Button { Content = Icons.Label("🗂 Smista ora con Claude") };
        sort.Click += (_, _) =>
        {
            SortRequested?.Invoke();
            Close();
        };
        var close = new Button { Content = "Chiudi" };
        close.Click += (_, _) => Close();
        _afterButtons.Children.Add(sort);
        _afterButtons.Children.Add(undo);
        _afterButtons.Children.Add(close);

        _add.Click += (_, _) => AddChosen();
        _toggleAll.Click += (_, _) =>
        {
            var tick = !_choices.All(c => c.Box.IsChecked == true);
            foreach (var (_, box) in _choices)
            {
                box.IsChecked = tick;
            }
        };
        var discard = new Button { Content = "Non aggiungere niente" };
        discard.Click += (_, _) =>
        {
            _choices.Clear();
            _results.Children.Clear();
            _chooseButtons.IsVisible = false;
            _status.Foreground = (IBrush)Resources["Muted"]!;
            _status.Text = "Nessuna idea aggiunta: puoi cambiare la richiesta e generarne altre.";
        };
        _chooseButtons.Children.Add(_add);
        _chooseButtons.Children.Add(_toggleAll);
        _chooseButtons.Children.Add(discard);

        _generate.Click += async (_, _) => await GenerateAsync();

        var options = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 10, 0, 0) };
        options.Children.Add(new TextBlock { Text = "Quante", VerticalAlignment = VerticalAlignment.Center });
        options.Children.Add(_count);
        options.Children.Add(new TextBlock { Text = "con", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) });
        options.Children.Add(_model);

        // Fixed size: the window does not reliably grow on X11 once shown, so the ideas scroll in the middle.
        var top = new StackPanel();
        var panel = new DockPanel { Margin = new Thickness(22, 18) };
        top.Children.Add(new TextBlock { Text = "💡 Cosa vorresti aggiungere o migliorare nel progetto?", FontSize = TextSize.Heading, FontWeight = FontWeight.Bold });
        top.Children.Add(new TextBlock
        {
            Text = "L'AI riceve il progetto (Scheda, Stato attuale, task aperti, fatti e rifiutati) e propone idee nuove: scegli quali "
                   + "aggiungere a «To-do Appunti». Da lì le porta nel flusso /smista.",
            TextWrapping = TextWrapping.Wrap,
            Foreground = (IBrush)Resources["Muted"]!,
            FontSize = TextSize.Body,
            Margin = new Thickness(0, 4, 0, 10),
        });
        top.Children.Add(_request);
        var row = new DockPanel { Margin = new Thickness(0, 0, 0, 0) };
        DockPanel.SetDock(_generate, Dock.Right);
        _generate.VerticalAlignment = VerticalAlignment.Bottom;
        row.Children.Add(_generate);
        row.Children.Add(options);
        top.Children.Add(row);
        top.Children.Add(_busy);
        top.Children.Add(_status);
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(_afterButtons, Dock.Bottom);
        DockPanel.SetDock(_chooseButtons, Dock.Bottom);
        panel.Children.Add(top);
        panel.Children.Add(_afterButtons);
        panel.Children.Add(_chooseButtons);
        panel.Children.Add(new ScrollViewer { Content = _results });
        Content = panel;

        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                Close();
            }
            else if (e.Key == Key.Enter && e.KeyModifiers.HasFlag(KeyModifiers.Control))
            {
                _ = GenerateAsync();
                e.Handled = true;
            }
        };
        Opened += (_, _) => _request.Focus();
        Closed += (_, _) => _running?.Cancel();
    }

    /// <summary>For the snapshot tool: fills the request and generates with the local model.</summary>
    internal Task GenerateForSnapshotAsync(string request)
    {
        _request.Text = request;
        _model.SelectedIndex = 1;
        _count.SelectedIndex = 0;
        return GenerateAsync();
    }

    /// <summary>"Smista ora": the app sends /smista to Claude.</summary>
    public event Action? SortRequested;

    private async Task GenerateAsync()
    {
        var request = _request.Text?.Trim() ?? "";
        if (request.Length < 3 || _running is not null)
        {
            _status.Text = request.Length < 3 ? "Scrivi prima cosa vorresti aggiungere." : _status.Text;
            return;
        }

        var count = _count.SelectedItem is int n ? n : 5;
        var useClaude = _model.SelectedIndex == 0;
        _generate.IsEnabled = false;
        _busy.IsVisible = true;
        _results.Children.Clear();
        _choices.Clear();
        _afterButtons.IsVisible = false;
        _chooseButtons.IsVisible = false;
        _status.Foreground = (IBrush)Resources["Muted"]!;
        _status.Text = useClaude ? "Claude ci sta pensando… (di solito 20-60 secondi)" : "Il modello locale ci sta pensando…";
        _running = new CancellationTokenSource();
        try
        {
            var (ok, text) = await _source(IdeaGenerator.BuildPrompt(_board, _scheda, request, count), useClaude, _running.Token);
            var ideas = ok ? IdeaGenerator.Parse(text, count) : [];
            if (!ok || ideas.Count == 0)
            {
                _status.Foreground = Brushes.IndianRed;
                _status.Text = ok ? "La risposta non conteneva idee in elenco: riprova o cambia la richiesta." : $"Non è andata: {text}";
                return;
            }

            _status.Foreground = (IBrush)Resources["Ink"]!;
            _status.Text = $"Scegli quali aggiungere a «{Path.GetFileNameWithoutExtension(_inboxPath)}» (togli la spunta a quelle che non ti servono):";
            foreach (var idea in ideas)
            {
                var box = new CheckBox
                {
                    IsChecked = true,
                    VerticalAlignment = VerticalAlignment.Top,
                    Content = new TextBlock { Text = idea, TextWrapping = TextWrapping.Wrap },
                };
                box.IsCheckedChanged += (_, _) => RefreshChoice();
                _choices.Add((idea, box));
                _results.Children.Add(new Border
                {
                    Background = (IBrush)Resources["InputBack"]!,
                    BorderBrush = (IBrush)Resources["MentorAccent"]!,
                    BorderThickness = new Thickness(3, 0, 0, 0),
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(10, 6),
                    Child = box,
                });
            }

            RefreshChoice();
            _chooseButtons.IsVisible = true;
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or HttpRequestException)
        {
            _status.Foreground = Brushes.IndianRed;
            _status.Text = $"Non è andata: {ex.Message}";
        }
        finally
        {
            _running?.Dispose();
            _running = null;
            _busy.IsVisible = false;
            _generate.IsEnabled = true;
        }
    }

    /// <summary>The add button counts the ticked ideas; the toggle ticks all or none.</summary>
    private void RefreshChoice()
    {
        var ticked = _choices.Count(c => c.Box.IsChecked == true);
        _add.Content = ticked == _choices.Count ? $"Aggiungi tutte ({ticked})" : $"Aggiungi le scelte ({ticked})";
        _add.IsEnabled = ticked > 0;
        _toggleAll.Content = ticked == _choices.Count ? "Togli tutte le spunte" : "Spunta tutte";
    }

    /// <summary>Writes the ticked ideas into To-do Appunti; the others are dropped.</summary>
    private void AddChosen()
    {
        var day = DateOnly.FromDateTime(DateTime.Today);
        var chosen = _choices.Where(c => c.Box.IsChecked == true).Select(c => c.Idea).ToList();
        var lines = new List<string>();
        try
        {
            foreach (var line in chosen.Select(i => IdeaGenerator.ToAppunto(i, day)))
            {
                VaultWriter.AppendItem(_inboxPath, "Appunti", line);
                lines.Add(line);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _status.Foreground = Brushes.IndianRed;
            _status.Text = $"Non è andata: {ex.Message}" + (lines.Count > 0 ? $" ({lines.Count} idee già aggiunte)" : "");
        }

        _added = lines;
        _choices.Clear();
        _results.Children.Clear();
        _chooseButtons.IsVisible = false;
        if (lines.Count == 0)
        {
            return;
        }

        if (lines.Count == chosen.Count)
        {
            _status.Foreground = (IBrush)Resources["Ink"]!;
            _status.Text = $"✓ {lines.Count} idee aggiunte a «{Path.GetFileNameWithoutExtension(_inboxPath)}»:";
        }

        foreach (var idea in chosen.Take(lines.Count))
        {
            _results.Children.Add(new Border
            {
                Background = (IBrush)Resources["InputBack"]!,
                BorderBrush = (IBrush)Resources["MentorAccent"]!,
                BorderThickness = new Thickness(3, 0, 0, 0),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(10, 6),
                Child = new SelectableTextBlock { Text = idea, TextWrapping = TextWrapping.Wrap },
            });
        }

        _afterButtons.IsVisible = true;
    }

    /// <summary>Takes the ideas just added out of the note again (only those lines, if still there as written).</summary>
    private async Task UndoAsync()
    {
        var removed = 0;
        foreach (var line in _added)
        {
            try
            {
                VaultWriter.ReplaceBlock(_inboxPath, line, "");
                removed++;
            }
            catch (VaultConflictException)
            {
                // Already moved or edited (e.g. by /smista): leave it.
            }
        }

        _added = [];
        _results.Children.Clear();
        _afterButtons.IsVisible = false;
        _status.Foreground = (IBrush)Resources["Muted"]!;
        _status.Text = removed > 0 ? $"Tolte {removed} idee dagli appunti." : "Le idee non erano più negli appunti.";
        await Task.CompletedTask;
    }
}
