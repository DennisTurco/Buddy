namespace Buddy.Core;

public sealed class PhraseSettings
{
    /// <summary>Shown once when the app starts; empty for none.</summary>
    public string Greeting { get; set; } = "Ciao! Chiedimi qualcosa sul progetto, o scrivi /c per passare a Claude.";
    public string SwitchedToClaude { get; set; } = "Ora parli con Claude.";
    public string SwitchedToLocal { get; set; } = "Ora parli con il modello locale.";
    public string NewConversation { get; set; } = "Nuova conversazione.";
    public string ClaudeBusy { get; set; } = "Claude sta ancora rispondendo: aspetta o scrivi /stop.";
}
