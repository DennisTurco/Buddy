namespace Buddy.Core.Vault;

/// <summary>
/// A project to look around in on the first run: the flow template with a few invented tasks, notes, a decision, a
/// term and two people, so the board, the overview and the pages are not empty. Everything in it is made up; it can
/// be deleted like any other folder.
/// </summary>
public static class ExampleProject
{
    public const string Name = "Progetto di esempio";

    /// <summary>The default folder: next to the user's projects («…/Progetti/Progetto di esempio»).</summary>
    public static string DefaultFolder => FlowTemplate.DefaultProjectFolder(Name);

    /// <summary>
    /// Creates the project in <paramref name="folder"/> (from the flow template) and fills it. Refused when the folder
    /// already has notes, so nothing of the user's is touched. Returns the folder.
    /// </summary>
    public static string Create(string folder, DateOnly today)
    {
        if (Directory.Exists(folder) && Directory.EnumerateFileSystemEntries(folder).Any())
        {
            throw new IOException($"La cartella {folder} non è vuota: il progetto di esempio va in una cartella nuova.");
        }

        FlowTemplate.CreateProject(folder, Name);
        string Day(int back) => today.AddDays(-back).ToString("yyyy-MM-dd");

        Append(folder, "To-Do.md",
            $"- [ ] T-001 · {Day(3)} · Aggiungere l'esportazione CSV degli ordini [priorita:: P1] [stima:: 4h] [tag:: feature]\n"
            + "  - Fatto quando: dal dettaglio ordini un pulsante scarica il CSV con le colonne visibili\n"
            + "  - Chi chiedere: Giulia Verdi (quali colonne servono)\n"
            + $"- [ ] T-002 · ▶ {Day(1)} · Correggere il totale con lo sconto applicato due volte [priorita:: P1] [stima:: 2h] [tag:: bug]\n"
            + $"- [ ] T-003 · ⏸ Aggiornare la libreria dei grafici — In attesa di: rilascio 2.0 [priorita:: P3] [stima:: 3h] [tag:: miglioria]\n");
        Append(folder, "Da controllare.md",
            $"- [ ] T-004 · Messaggio d'errore più chiaro al login [tag:: miglioria]\n"
            + "  - Cambiato: il messaggio dice se è sbagliata la password o se l'utente è bloccato\n"
            + "  - Come testare: 1. apri il login  2. sbaglia la password  3. deve dire «password errata»\n");
        Append(folder, "To-do Appunti.md",
            $"- {Day(0)} · capire perché la pagina ordini è lenta con più di 1000 righe\n"
            + $"- {Day(0)} · forse un filtro per data negli ordini\n");
        Append(folder, "Decisioni.md",
            $"- {Day(10)} · Le date si salvano in UTC e si mostrano nell'ora locale — Perché: utenti in più fusi orari · T-001\n"
            + $"- {Day(40)} · Il riepilogo ordini si calcola di notte invece che a ogni apertura — Perché: la pagina era lenta [atteso:: pagina sotto 1 secondo, nessun reclamo sui totali] [esito:: {Day(5)} · in parte — veloce, ma i totali del giorno arrivano solo l'indomani e due clienti l'hanno segnalato]\n"
            + $"- {Day(35)} · Le notifiche partono solo via email, niente SMS per ora — Perché: costi [atteso:: nessuna richiesta di SMS dai clienti]\n");
        Append(folder, "Glossario.md",
            "- **Ordine evaso** — ordine spedito e fatturato; da lì non si modifica più\n");
        Append(folder, "Persone.md",
            "## Giulia Verdi\n\n- **Compito:** product owner\n- **Descrizione:** decide le priorità e cosa entra nel rilascio\n"
            + "- **Note:** meglio per iscritto, la mattina\n\n"
            + "## Marco Neri\n\n- **Compito:** tester\n- **Descrizione:** prova i rilasci e scrive i casi di test\n");
        return folder;
    }

    /// <summary>Adds the lines at the end of the note (after its «## …» section where the template's entries go).</summary>
    private static void Append(string folder, string note, string lines)
    {
        var path = Directory.EnumerateFiles(folder, note, SearchOption.AllDirectories).FirstOrDefault() ?? Path.Combine(folder, note);
        var text = File.Exists(path) ? File.ReadAllText(path) : "";
        var newline = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        VaultWriter.WriteAtomic(path, (text.TrimEnd() + "\n\n" + lines).Replace("\r\n", "\n").Replace("\n", newline));
    }
}
