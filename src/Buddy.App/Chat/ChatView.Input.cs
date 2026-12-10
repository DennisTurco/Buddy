using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Buddy.Core.Chat;

namespace Buddy.App.Chat;

/// <summary>
/// The input box: history, "/" command suggestions, dictation with 🎤 and sending.
/// </summary>
public partial class ChatView
{
    // ---- Input: history and command suggestions ---------------------------------------------------------------

    /// <summary>Text put in the box by the buddy (history, completion); the change it raises is not "typing".</summary>
    private string? _setText;

    private void SetInput(string text)
    {
        // Avalonia may raise TextChanged after this returns: the text itself tells it was ours.
        _setText = text;
        Input.Text = text;
        Input.CaretIndex = text.Length;
    }

    private void OnInputTextChanged()
    {
        if ((Input.Text ?? "") != _setText)
        {
            _historyIndex = -1; // typing ends the browsing of the history
            _setText = null;
        }

        var text = Input.Text ?? "";
        SendButton.IsEnabled = text.Trim().Length > 0;
        _skills ??= Buddy.Core.Claude.ClaudeSkills.Installed(_settings);
        var matches = text.StartsWith('/') && !text.Contains(' ') && !text.Contains('\n')
            ? _conversation.Commands.Matching(text, _skills, templates: _conversation.Templates)
            : [];
        _suggestions = matches.Select(c => new SuggestionView(c)).ToList();
        _suggestion = 0;
        ShowSuggestions();
    }

    private void ShowSuggestions()
    {
        for (var i = 0; i < _suggestions.Count; i++)
        {
            _suggestions[i].IsSelected = i == _suggestion;
        }

        SuggestionsList.ItemsSource = _suggestions;
        SuggestionsPanel.IsVisible = _suggestions.Count > 0;
    }

    private void CloseSuggestions()
    {
        _suggestions = [];
        ShowSuggestions();
    }

    private void Complete(ChatCommand command)
    {
        SetInput(command.Name + " ");
        CloseSuggestions();
        Input.Focus();
    }

    private void OnSuggestionClick(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is SuggestionView view)
        {
            Complete(view.Command);
        }
    }

    /// <summary>
    /// ↑/↓ choose a suggestion when the list is open; otherwise ↑ on the first line recalls the messages sent before
    /// (like a terminal) and ↓ goes forward again, back to what was being typed.
    /// </summary>
    private bool HandleNavigationKey(KeyEventArgs e)
    {
        if (_suggestions.Count > 0)
        {
            switch (e.Key)
            {
                case Key.Up:
                    _suggestion = (_suggestion - 1 + _suggestions.Count) % _suggestions.Count;
                    ShowSuggestions();
                    return true;
                case Key.Down:
                    _suggestion = (_suggestion + 1) % _suggestions.Count;
                    ShowSuggestions();
                    return true;
                case Key.Tab:
                case Key.Enter when !e.KeyModifiers.HasFlag(KeyModifiers.Shift):
                    Complete(_suggestions[_suggestion].Command);
                    return true;
            }

            return false;
        }

        if (e.KeyModifiers != KeyModifiers.None || Sent.Count == 0)
        {
            return false;
        }

        var text = Input.Text ?? "";
        if (e.Key == Key.Up && (_historyIndex >= 0 || !text[..Math.Clamp(Input.CaretIndex, 0, text.Length)].Contains('\n')))
        {
            if (_historyIndex < 0)
            {
                _draft = text;
                _historyIndex = Sent.Count;
            }

            if (_historyIndex > 0)
            {
                _historyIndex--;
                SetInput(Sent[_historyIndex]);
            }

            return true;
        }

        if (e.Key == Key.Down && _historyIndex >= 0)
        {
            _historyIndex++;
            if (_historyIndex >= Sent.Count)
            {
                _historyIndex = -1;
                SetInput(_draft);
            }
            else
            {
                SetInput(Sent[_historyIndex]);
            }

            return true;
        }

        return false;
    }

    /// <summary>Set by the app; null when voice input is disabled.</summary>
    public Voice.VoiceInput? Voice { get; set; }

    /// <summary>In Claude mode the box says which model will answer and what a turn usually costs with it.</summary>
    private void UpdatePlaceholder()
    {
        var cost = _conversation.Usage.AverageText(_conversation.ClaudeModel);
        Input.PlaceholderText = _conversation.HasPendingReply
            ? "Rispondi al mentore… (o /salta)"
            : _conversation.ShowingSide
                ? "Chiacchiere col mentore… (/chiacchiera, /pillola, /ripasso)"
            : _conversation.Mode == ChatMode.Claude
                ? $"Scrivi a Claude ({Conversation.ClaudeModelLabel(_conversation.ClaudeModel).ToLowerInvariant()}{(cost.Length > 0 ? $", {cost}" : "")})… (/aiuto)"
                : "Scrivi… (/aiuto per i comandi)";
    }

    private bool _micToNote;
    private string _dictationBase = "";

    /// <summary>What was in the box before dictating, followed by the dictated text.</summary>
    private void ShowDictation(string text)
    {
        Input.Text = text.Length == 0 ? _dictationBase
            : _dictationBase.Length == 0 ? text
            : $"{_dictationBase.TrimEnd()} {text}";
        Input.CaretIndex = Input.Text.Length;
    }
    private bool _shiftOnMic;

    private async void OnMicClick(object? sender, RoutedEventArgs e)
    {
        if (Voice is not { } voice)
        {
            return;
        }

        if (!voice.IsModelAvailable)
        {
            _conversation.Entries.Add(new ChatEntry(Speaker.System, $"Modello Whisper non trovato: {voice.ModelPath}. Scaricalo (circa 470 MB) da "
                + "https://huggingface.co/ggerganov/whisper.cpp/resolve/main/ggml-small.bin e mettilo lì, "
                + "oppure scegli un altro modello in Impostazioni → Mentore e voce."));
            return;
        }

        try
        {
            if (!voice.IsRecording)
            {
                // Shift+click: what is said goes straight to To-do Appunti, without passing through the chat box.
                _micToNote = _shiftOnMic;
                _dictationBase = Input.Text ?? "";
                if (_settings.Voice.Live)
                {
                    // The text appears in the box while speaking; it is replaced by the final one at the end.
                    voice.StartLive(text => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                    {
                        if (voice.IsRecording)
                        {
                            ShowDictation(text);
                        }
                    }));
                }
                else
                {
                    voice.StartRecording();
                }

                MicButton.Content = Icons.Of(_micToNote ? "IconNote" : "IconRecord", size: 15);
                MicButton.Foreground = Brushes.IndianRed;
                ToolTip.SetTip(MicButton, _micToNote ? "Detta l'appunto per To-do Appunti… click per finire" : "Sto ascoltando… click per finire");
                return;
            }

            MicButton.Content = Icons.Of("IconWait", size: 15);
            MicButton.IsEnabled = false;
            var text = await Task.Run(() => _settings.Voice.Live ? voice.StopLiveAsync() : voice.StopAndTranscribeAsync());

            // Punctuation, "ehm" and repeated words tidied up by the local model (the original when it can't).
            if (text.Length > 0 && _conversation.LocalAi is { } localAi && await localAi.CleanDictationAsync(text) is { } cleaned)
            {
                text = cleaned;
            }
            if (_micToNote)
            {
                Input.Text = _dictationBase;
                if (text.Length > 0)
                {
                    await _conversation.SendAsync($"/appunto {text}");
                }
            }
            else
            {
                // The transcription goes into the box, to be checked before sending.
                ShowDictation(text);
                Input.Focus();
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or TimeoutException)
        {
            _conversation.Entries.Add(new ChatEntry(Speaker.System, $"Microfono: {ex.Message}"));
        }
        finally
        {
            if (!voice.IsRecording)
            {
                MicButton.Content = Icons.Of("IconMic", size: 15);
                MicButton.IsEnabled = true;
                MicButton.ClearValue(ForegroundProperty);
                ToolTip.SetTip(MicButton, MicIdleTip);
            }
        }
    }

    private async void OnInputKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.V && e.KeyModifiers.HasFlag(KeyModifiers.Control) && !e.KeyModifiers.HasFlag(KeyModifiers.Alt))
        {
            e.Handled = true;
            await PasteAsync();
            return;
        }

        if (e.Key is Key.Up or Key.Down or Key.Tab or Key.Enter && HandleNavigationKey(e))
        {
            e.Handled = true;
            return;
        }

        if (e.Key != Key.Enter)
        {
            return;
        }

        e.Handled = true;
        if (e.KeyModifiers.HasFlag(KeyModifiers.Shift))
        {
            var text = Input.Text ?? "";
            var caret = Math.Clamp(Input.CaretIndex, 0, text.Length);
            Input.Text = text.Insert(caret, Environment.NewLine);
            Input.CaretIndex = caret + Environment.NewLine.Length;
            return;
        }

        await SendInputAsync();
    }

    private async void OnSendClick(object? sender, RoutedEventArgs e)
    {
        Input.Focus();
        await SendInputAsync();
    }

    /// <summary>Sends what is typed (Enter or the send button): kept in the history, the box emptied.</summary>
    private async Task SendInputAsync()
    {
        var message = Input.Text ?? "";
        if (message.Trim().Length > 0 && (Sent.Count == 0 || Sent[^1] != message.Trim()))
        {
            Sent.Add(message.Trim());
            SaveHistory();
        }

        _historyIndex = -1;
        Input.Clear();
        ScrollToEnd(force: true); // sending brings the chat back to the latest messages
        await _conversation.SendAsync(message);
    }
}
