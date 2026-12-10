namespace Buddy.Core;

public sealed class AssistantSettings
{
    /// <summary>The models propose 2–3 replies at the end of a message that asks something; shown as buttons.</summary>
    public bool QuickReplies { get; set; } = true;

    /// <summary>
    /// Simple mode: the people side (Persone, Episodi, Registro, Trascrizioni…) and the other advanced pages are hidden
    /// from the project window, advanced commands are not suggested (they still work when typed) and the mentor does not
    /// bring up people. For a first look at the buddy; switched off in Impostazioni.
    /// </summary>
    public bool SimpleMode { get; set; }

    /// <summary>
    /// Buttons shown in the bubble when a task is known (from the question or the current branch); {id} is replaced
    /// with the task id. Each is sent to Claude, so skills like /lavora work.
    /// </summary>
    public List<string> TaskActions { get; set; } = [];

    /// <summary>
    /// Your request templates, "nome = testo" (e.g. "stack = Spiegami questo stack trace e la causa probabile: {testo}"):
    /// "/nome …" sends the text with {testo} replaced by what follows (or appended). Managed with /modelli.
    /// </summary>
    public List<string> Templates { get; set; } = [];

    /// <summary>Global shortcut that opens the bubble with the clipboard as attachment, e.g. "Ctrl+Alt+B". Empty disables it.</summary>
    public string Hotkey { get; set; } = "Ctrl+Alt+B";

    /// <summary>A Windows notification is shown when a Claude answer took longer than this and the bubble is not in focus.</summary>
    public int NotifyAfterSeconds { get; set; } = 20;

    /// <summary>Largest attachment text (characters) sent with a question; longer text is truncated.</summary>
    public int MaxAttachmentChars { get; set; } = 20_000;

    /// <summary>
    /// Commands switched off in the settings (e.g. "/pillola", "/lavora"): not suggested, and typing one only says that
    /// it is off. Covers the buddy's commands and Claude's skills alike.
    /// </summary>
    public List<string> DisabledCommands { get; set; } = [];

    public bool IsDisabled(string command) => DisabledCommands.Contains(command, StringComparer.OrdinalIgnoreCase);
}
