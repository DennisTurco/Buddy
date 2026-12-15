using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Buddy.Core.Chat;

/// <summary>How many times a feature was used and when last.</summary>
public sealed class FeatureCount
{
    public int Count { get; set; }
    public DateOnly? Last { get; set; }
}

/// <summary>
/// Which features of the buddy are used (commands, skills, project window pages), kept in &lt;data&gt;/feature-usage.json.
/// Feeds /funzioni (what is used, what never is) and the mentor's tip of the day, so unused features can be
/// discovered or dropped. Only counts and dates: never what was written.
/// </summary>
public sealed class FeatureUsage
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    private readonly string? _path;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, FeatureCount> _counts;

    /// <param name="path">The file; null keeps the counts in memory only (tests).</param>
    public FeatureUsage(string? path)
    {
        _path = path;
        _counts = Load(path);
    }

    /// <summary>&lt;data&gt;/feature-usage.json (usage.json holds Claude's costs, which overwrote the counts).</summary>
    public static string DefaultPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Buddy", "feature-usage.json");

    /// <summary>Counts one use of <paramref name="key"/> ("/pillola", "page:people") today.</summary>
    public void Record(string key, DateOnly today)
    {
        key = key.Trim().ToLowerInvariant();
        if (key.Length == 0)
        {
            return;
        }

        lock (_gate)
        {
            if (!_counts.TryGetValue(key, out var count))
            {
                _counts[key] = count = new FeatureCount();
            }

            count.Count++;
            count.Last = today;
            Save();
        }
    }

    public FeatureCount? Get(string key)
    {
        lock (_gate)
        {
            return _counts.TryGetValue(key.Trim().ToLowerInvariant(), out var count) ? count : null;
        }
    }

    /// <summary>True when the feature (any of its keys) was used at least once.</summary>
    public bool Used(Feature feature) => feature.Keys.Any(k => Get(k) is { Count: > 0 });

    /// <summary>The last day any key of the feature was used.</summary>
    public DateOnly? LastUsed(Feature feature) => feature.Keys.Select(Get).Where(c => c?.Last is not null).Max(c => c!.Last);

    public int Count(Feature feature) => feature.Keys.Sum(k => Get(k)?.Count ?? 0);

    /// <summary>
    /// The tip of the day: a feature of the catalog never used, picked by <paramref name="day"/> so it stays the same
    /// all day; the ones in <paramref name="skip"/> (already proposed) are left out. Null when everything was tried.
    /// </summary>
    public Feature? TipFor(DateOnly day, IReadOnlyCollection<string> skip, bool simpleMode)
    {
        var candidates = FeatureCatalog.All
            .Where(f => !Used(f) && !skip.Contains(f.Id) && (!simpleMode || !f.Advanced))
            .ToList();
        return candidates.Count == 0 ? null : candidates[day.DayNumber % candidates.Count];
    }

    /// <summary>/funzioni: the features by use, then the ones never or long not used (candidates to drop or discover).</summary>
    public string Report(DateOnly today, int staleDays = 60)
    {
        var rows = FeatureCatalog.All.Select(f => (Feature: f, Count: Count(f), Last: LastUsed(f))).ToList();
        var used = rows.Where(r => r.Count > 0 && r.Last is { } last && today.DayNumber - last.DayNumber <= staleDays)
            .OrderByDescending(r => r.Count).ToList();
        var stale = rows.Where(r => r.Count > 0 && r.Last is { } last && today.DayNumber - last.DayNumber > staleDays).ToList();
        var never = rows.Where(r => r.Count == 0).ToList();

        var sb = new StringBuilder("**Le funzioni che usi**\n\n");
        if (used.Count == 0)
        {
            sb.AppendLine("Ancora niente contato: l'uso si registra da adesso.");
        }

        foreach (var (feature, count, last) in used)
        {
            sb.AppendLine($"- {feature.Title}: {count} {(count == 1 ? "volta" : "volte")}, l'ultima {last!.Value.ToString("d MMM", CultureInfo.GetCultureInfo("it-IT"))}");
        }

        if (stale.Count > 0)
        {
            sb.AppendLine().AppendLine($"**Non le usi da più di {staleDays} giorni** (servono ancora?)\n");
            foreach (var (feature, _, last) in stale)
            {
                sb.AppendLine($"- {feature.Title} (l'ultima il {last!.Value.ToString("d MMM", CultureInfo.GetCultureInfo("it-IT"))})");
            }
        }

        if (never.Count > 0)
        {
            sb.AppendLine().AppendLine("**Mai provate**\n");
            foreach (var row in never)
            {
                sb.AppendLine($"- {row.Feature.Title}: {row.Feature.HowTo}");
            }
        }

        return sb.ToString().TrimEnd();
    }

    private void Save()
    {
        if (_path is null)
        {
            return;
        }

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            Vault.VaultWriter.WriteAtomic(_path, JsonSerializer.Serialize(_counts, Json));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Counting is best effort: a locked file costs one use, not the command.
        }
    }

    private static Dictionary<string, FeatureCount> Load(string? path)
    {
        try
        {
            if (path is not null && File.Exists(path)
                && JsonSerializer.Deserialize<Dictionary<string, FeatureCount>>(File.ReadAllText(path)) is { } counts)
            {
                return new Dictionary<string, FeatureCount>(counts, StringComparer.OrdinalIgnoreCase);
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            // A damaged file starts the counts again.
        }

        return new Dictionary<string, FeatureCount>(StringComparer.OrdinalIgnoreCase);
    }
}

/// <summary>
/// A feature the user can discover: what it is, how to reach it, the usage keys that mean it was used and, when it
/// is a command, the one the "Prova" button sends. <paramref name="Advanced"/> ones are left out in simple mode.
/// </summary>
public sealed record Feature(string Id, string Title, string HowTo, IReadOnlyList<string> Keys, string? Try = null, bool Advanced = false);

/// <summary>The features the tip of the day and /funzioni know about.</summary>
public static class FeatureCatalog
{
    public static IReadOnlyList<Feature> All { get; } =
    [
        new("riprendi", "↩ Dove ero rimasto", "`/riprendi` ti dice il task del branch, l'ultima conversazione, le modifiche non committate e i test da fare.", ["/riprendi"], "/riprendi"),
        new("focus", "🎯 Blocco di focus", "`/focus 50` zittisce il mentore per 50 minuti e alla fine ti chiede com'è andata.", ["/focus"], "/focus"),
        new("appunto", "📝 Appunto veloce", "`/appunto testo` (o Shift+🎤) mette una riga in To-do Appunti senza lasciare quello che stai facendo.", ["/appunto"]),
        new("ricorda", "🧠 Ricorda la conversazione", "`/ricorda` propone cosa tenere di questa conversazione (decisioni, contesto, termini): niente è scritto senza un clic.", ["/ricorda"], "/ricorda"),
        new("ripasso", "🔁 Ripasso", "`/pillola ripasso` ti fa una domanda su una pillola vista giorni fa: è così che si ricorda davvero.", ["/ripasso"], "/pillola ripasso"),
        new("andamento", "📈 Andamento", "`/andamento` mostra le ultime settimane in numeri, con la mappa delle competenze.", ["/andamento"], "/andamento"),
        new("obiettivi", "🎯 Obiettivi del trimestre", "`/obiettivi` tiene 2-3 obiettivi in Profilo.md; la retro del venerdì misura la settimana su di essi.", ["/obiettivi"], "/obiettivi"),
        new("risultati", "📒 Dossier dei risultati", "`/risultati` raccoglie in Risultati.md cosa hai ottenuto e con quale impatto, con le prove; `/risultati anno` scrive il racconto per la valutazione.", ["/risultati"], "/risultati"),
        new("direzione", "🧭 La tua direzione", "`/direzione` fissa dove vuoi arrivare tra uno o due anni: gli obiettivi del trimestre e la retro la seguono.", ["/direzione"], "/direzione"),
        new("colloquio", "🗣 Colloquio 1:1", "`/colloquio` prepara il colloquio con il tuo responsabile (fatto, aiuto, domande, impegni); dopo, «📝 Com'è andato» salva il feedback.", ["/colloquio"]),
        new("guidami", "🧭 Fallo tu, con una guida", "`/guidami ID` ti accompagna a fare un task da solo, un passo alla volta: impari più che delegando.", ["/guidami"]),
        new("modelli", "🧩 Scorciatoie", "`/scorciatoie nome = testo` salva una richiesta che fai spesso, poi `/nome …` la manda.", ["/scorciatoie", "/modelli"], "/scorciatoie"),
        new("uso", "💰 Costo di Claude", "`/uso` mostra la spesa di oggi e i limiti del piano.", ["/uso"], "/uso"),
        new("salute", "🩺 Salute del buddy", "`/salute` controlla Ollama, Claude, vault, repository e dove stanno le note private.", ["/salute"], "/salute"),
        new("commit", "✍ Messaggio di commit", "`/commit` scrive il messaggio dalle modifiche e avvisa dei file da non committare.", ["/commit"], "/commit"),
        new("strategia", "🧭 Modalità strategia", "In alto nella finestra del progetto, «🧭 Strategia» mostra obiettivi, decisioni, persone e punti aperti e fa ragionare Claude su priorità e rischi; «⚙ Operativa» il flusso dei task.", ["mode:strategy", "mode:execution"]),
        new("decidi", "🧠 Aiutami a decidere", "`/decidi domanda` fa ragionare Claude sulle opzioni, i criteri e i rischi di una scelta; le proposte (rischi, decisioni, punti da decidere) diventano pulsanti.", ["/decidi"]),
        new("premortem", "🧠 Pre-mortem", "`/premortem piano` immagina che tra sei mesi il piano sia fallito e cerca perché: i rischi trovati si registrano con un clic.", ["/premortem"]),
        new("rischi", "⚠ Registro dei rischi", "Nella finestra del progetto, Rischi tiene probabilità, impatto, chi li segue e la mitigazione, con la matrice; Da decidere le scelte in sospeso con chi decide ed entro quando.", ["page:risks", "page:pending"]),
        new("punto", "📅 Punto della settimana", "`/punto` è il rito del venerdì: stato del progetto, rischi, decisioni, deleghe e carico, poi le 3 priorità della settimana dopo (le vedi nella Panoramica).", ["/punto"], "/punto"),
        new("escalation", "📣 Bozza di escalation", "`/escalation problema` (o «📣 Escalation» su un rischio o una decisione scaduta) scrive la bozza per chi può sbloccarlo: impatto, opzioni, cosa serve. Non la manda.", ["/escalation"]),
        new("retrogestione", "🔍 Retro di gestione", "`/retro-gestione` rilegge il trimestre (esiti delle decisioni, rischi, deleghe), trova i tuoi schemi e propone un'abitudine da allenare.", ["/retro-gestione"], "/retro-gestione"),
        new("nonfacciamo", "🚫 Non facciamo", "Nella finestra del progetto, Non facciamo tiene le cose decise di non fare e perché: Claude le legge e non le ripropone.", ["page:notdoing", "/non-facciamo"]),
        new("statografici", "🚦 Stato del progetto in grafici", "Nella finestra del progetto, Stato mostra il colore settimana per settimana, il carico, la matrice dei rischi, gli esiti delle decisioni e gli impegni dei colleghi.", ["page:health"]),
        new("riordina", "🧹 File da riordinare", "Nella finestra del progetto, Da riordinare propone di eliminare le note e i file fermi da tre mesi (non le trascrizioni né le note del flusso).", ["page:cleanup"], Advanced: true),
        new("ctrlk", "🔎 Ctrl+K nella bacheca", "Nella finestra del progetto Ctrl+K trova note, task, pagine, conversazioni e comandi.", ["page:palette"]),
        new("grafo", "🕸 Grafo delle note", "Nella finestra del progetto, la pagina Grafo mostra le note e i loro collegamenti.", ["page:graph"], Advanced: true),
        new("settimana", "📅 La settimana", "Nella finestra del progetto, Settimana mette insieme commit, task, decisioni e persone sentite giorno per giorno.", ["page:week"], Advanced: true),
        new("sentita", "👥 Ultimo contatto", "`/sentita nome` segna che hai sentito qualcuno oggi; senza nome ti dice chi non senti da più tempo.", ["/sentita"], "/sentita", Advanced: true),
        new("prepara", "🗣 Prepara una conversazione", "`/prepara persona argomento` ti dà obiettivo, ordine e una bozza del primo messaggio.", ["/prepara"], Advanced: true),
        new("registro", "📒 Il registro", "`/registro` elenca chi deve fare cosa; `/registro impegno Nome: cosa entro venerdì` lo segna; `/registro domanda` risponde dal Registro e dalle call, citando le fonti.",
            ["/registro", "/chiedi", "/impegni", "/impegno", "/detto", "/accordo"], "/registro", Advanced: true),
    ];
}
