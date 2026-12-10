using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Buddy.Core.Vault;

namespace Buddy.App.Project;

/// <summary>
/// 🌐 Test web: runs a saved Playwright script and shows its output, result and screenshots.
/// </summary>
public partial class ProjectWindow
{
    private CancellationTokenSource? _run;
    private WebTestResult? _lastRun;
    private WebTestScript? _lastScript;
    private DispatcherTimer? _runClock;

    private async void OnRunScriptClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: ScriptView view })
        {
            await RunScriptAsync(view);
        }
    }

    /// <summary>Runs a saved script and records the outcome in the "Test web" note (also used by the snapshot tool).</summary>
    internal async Task RunScriptAsync(ScriptView view)
    {

        if (_run is not null)
        {
            await Settings.Dialogs.ShowMessageAsync(this, "C'è già un test in corso: aspetta che finisca o fermalo.");
            return;
        }

        var folder = WebTestRun.ScriptsFolder(_vault, _settings.Repo.Path, _settings.Claude.WorkingDirectory);
        if (folder is null)
        {
            await Settings.Dialogs.ShowMessageAsync(this,
                "Non trovo la cartella degli script: nella Scheda progetto o nella nota Test web serve la riga "
                + "«Cartella degli script di test: `percorso`» (assoluto, con ~, o relativo al repo).");
            return;
        }

        if (!Directory.Exists(folder))
        {
            await Settings.Dialogs.ShowMessageAsync(this,
                $"La cartella degli script indicata nel vault non esiste:\n{folder}\n\n"
                + "Se è nel repo, forse il branch attuale non la contiene ancora (aggiorna il repo) oppure il percorso va corretto.");
            return;
        }

        var script = view.Script;
        var command = WebTestRun.CommandOf(script);
        _lastScript = script;
        _lastRun = null;
        RunPanel.IsVisible = true;
        RunPanel.BorderBrush = Flow.Accent("attesa");
        RunTitle.Text = $"▶ {script.Name}";
        RunOutput.Text = $"$ {command}   (in {folder})\n";
        RunStopButton.IsVisible = true;
        RunAskButton.IsVisible = false;
        RunCloseButton.IsVisible = false;
        WebTestsView.Offset = new Vector(0, 0);

        var started = DateTime.Now;
        _runClock = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _runClock.Tick += (_, _) => RunStatus.Text = $"in corso… {(DateTime.Now - started):mm\\:ss}";
        _runClock.Start();
        RunStatus.Text = "in corso…";

        _run = new CancellationTokenSource();
        WebTestResult result;
        try
        {
            result = await WebTestRun.RunAsync(command, folder,
                line => Dispatcher.UIThread.Post(() => AppendRunOutput(line)), _run.Token);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            result = new WebTestResult(WebTestOutcome.Failed, null, null, DateTime.Now - started, [ex.Message]);
            AppendRunOutput(ex.Message);
        }
        finally
        {
            _run.Dispose();
            _run = null;
            _runClock.Stop();
        }

        _lastRun = result;
        ShowRunResult(result);
        if (result.Outcome != WebTestOutcome.Stopped && script.Raw.Length > 0)
        {
            // Record the run in the "Test web" note, as /verifica-web does.
            await WriteAsync(() => VaultWriter.ReplaceBlock(FullPath(script.NotePath), script.Raw,
                WebTestRun.WithLastRun(script.Raw, result, DateOnly.FromDateTime(DateTime.Today))));
            AfterEdit();
        }
    }

    private void AppendRunOutput(string line)
    {
        var text = (RunOutput.Text ?? "") + line + "\n";
        if (text.Length > 200_000)
        {
            text = text[^150_000..]; // keep the end: the summary is what matters
        }

        RunOutput.Text = text;
        RunOutput.CaretIndex = text.Length; // follow the output
    }

    private void ShowRunResult(WebTestResult result)
    {
        var seconds = $"{result.Elapsed.TotalSeconds:0} s";
        (RunStatus.Text, RunPanel.BorderBrush) = result.Outcome switch
        {
            WebTestOutcome.Passed => ($"✅ superato{(result.Passed is { } p ? $" · {p} test" : "")} in {seconds}", Flow.Accent("fatti")),
            WebTestOutcome.Failed => ($"❌ fallito{(result.Failed is > 0 ? $" · {result.Failed} su {(result.Passed ?? 0) + result.Failed}" : "")} in {seconds}", Flow.Accent("rifiutati")),
            _ => ($"■ fermato dopo {seconds}", Flow.Accent("appunti")),
        };
        RunTitle.Text = $"{(result.Outcome == WebTestOutcome.Passed ? "✅" : result.Outcome == WebTestOutcome.Failed ? "❌" : "■")} {_lastScript?.Name}";
        RunStopButton.IsVisible = false;
        RunCloseButton.IsVisible = true;
        RunAskButton.IsVisible = result.Outcome == WebTestOutcome.Failed;
    }

    private void OnStopRunClick(object? sender, RoutedEventArgs e) => _run?.Cancel();

    private void OnCloseRunClick(object? sender, RoutedEventArgs e) => RunPanel.IsVisible = false;

    /// <summary>A failed run goes to Claude with the end of its output (the errors and the summary).</summary>
    private void OnAskAboutRunClick(object? sender, RoutedEventArgs e)
    {
        if (_lastRun is not { } run || _lastScript is not { } script)
        {
            return;
        }

        var tail = string.Join("\n", run.Output.TakeLast(120));
        ClaudeRequested?.Invoke(
            $"Il test web «{script.Name}» ({WebTestRun.CommandOf(script)}) è fallito. Dimmi la causa probabile e se è un problema "
            + $"dell'app o dello script; non modificare niente senza chiedere. Fine dell'output:\n```\n{tail}\n```");
    }

    private void OnWebNoteClick(object? sender, RoutedEventArgs e) => OpenInNotesView("Test web");

    private void OnShotClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: ShotView shot })
        {
            Shell.Open(shot.Shot.FullPath);
        }
    }
}
