using System.ComponentModel;
using System.Globalization;
using System.Text.RegularExpressions;
using Avalonia.Media;
using Buddy.Core.Vault;

namespace Buddy.App.Project;

/// <summary>
/// What each step of the flow looks like and which Claude Code skills act on it. A skill's button appears only when
/// the skill is installed (see <see cref="Buddy.Core.Claude.ClaudeSkills"/>).
/// </summary>
public static class Flow
{
    private static readonly Dictionary<string, string> Accents = new()
    {
        ["appunti"] = "#A29DB8",
        ["valutare"] = "#F2B544",
        ["todo"] = "#7FD1AE",
        ["attesa"] = "#8AB4F8",
        ["corso"] = "#FF8A65",
        ["controllare"] = "#B99BF5",
        ["fatti"] = "#5FBF77",
        ["rifiutati"] = "#E57373",
    };

    /// <summary>Steps of the open flow; Fatti and Rifiutati go to the archive.</summary>
    public static readonly string[] Active = ["appunti", "valutare", "todo", "attesa", "corso", "controllare"];

    /// <summary>The board's columns: In attesa has none, its cards sit in Da fare with a "⏸ In attesa" band.</summary>
    public static readonly string[] Board = ["appunti", "valutare", "todo", "corso", "controllare"];

    /// <summary><see cref="FlowAction.Skill"/> of the buttons that only change the task's state (⏸/▶), without Claude.</summary>
    public const string StateSkill = "@stato";

    /// <summary>Buttons that move a task between Da fare, In attesa and In corso; the command is the target column.</summary>
    public static IReadOnlyList<FlowAction> StateActions(string key) => key switch
    {
        "todo" =>
        [
            new FlowAction("▶ Inizia", StateSkill, "corso", "Lo sposta in «In corso» (▶ nella voce)"),
            new FlowAction("⏸ Metti in attesa", StateSkill, "attesa", "Resta in Da fare con la fascia «In attesa» (⏸ nella voce); cosa aspetta lo scrivi con ✏ Modifica"),
        ],
        "attesa" => [new FlowAction("▶ Non aspetta più", StateSkill, "todo", "Toglie ⏸: torna un task normale di Da fare")],
        "corso" =>
        [
            new FlowAction("⏸ Metti in attesa", StateSkill, "attesa", "Si è bloccato: torna in Da fare con la fascia «In attesa»"),
            new FlowAction("↩ Rimetti in Da fare", StateSkill, "todo", "Non ci stai più lavorando"),
        ],
        "fatti" =>
        [
            new FlowAction("↩ Riapri in corso", StateSkill, "corso",
                "Torna in «In corso» (▶): toglie la spunta e il costo, la PR resta. Lo richiudi con /chiudi"),
        ],
        _ => [],
    };

    /// <summary>The step's colour as "#RRGGBB" (page cards take it as a string).</summary>
    public static string AccentHex(string key) => Accents.GetValueOrDefault(key, "#A29DB8");

    public static IBrush Accent(string key) => new SolidColorBrush(Color.Parse(Accents.GetValueOrDefault(key, "#A29DB8")));

    internal const string RejectAsk = "Motivo del rifiuto (e, se vuoi, «Riconsiderare se: …»):";

    /// <summary>Buttons on a whole column (no task id).</summary>
    public static IReadOnlyList<FlowAction> ColumnActions(string key, IReadOnlySet<string> skills) => Filter(skills, key switch
    {
        "appunti" =>
        [
            new FlowAction("👁 Anteprima", "", "/suggerisci", "Il modello locale propone dove va ogni appunto, senza spostare niente (gratis)"),
            new FlowAction("🗂 Smista", "smista", "/smista", "Claude porta ogni appunto in To-Do, Da valutare o In attesa"),
        ],
        "valutare" => [new FlowAction("🤔 Valuta", "valuta", "/valuta", "Claude te le propone una alla volta: approva, rimanda o rifiuta")],
        _ => [],
    });

    /// <summary>Buttons on one item, by the step it is in. Commands use {id} and, when there is a question, {input}.</summary>
    public static IReadOnlyList<FlowAction> CardActions(string key, IReadOnlySet<string> skills) => Filter(skills, key switch
    {
        "todo" =>
        [
            new FlowAction("🛠 Lavora", "lavora", "/lavora {id}", "Claude implementa il task e lo porta in Da controllare"),
            new FlowAction("🧭 Guidami", "guidami", "/guidami {id}", "Lo fai tu, con Claude che ti guida passo passo"),
            new FlowAction("📄 Analisi", "analisi", "/analisi {id}", "Claude scrive l'analisi di implementazione nel vault"),
            new FlowAction("🧪 Test manuali", "test-manuali", "/test-manuali {id}", "Claude scrive o aggiorna il documento dei test manuali (Test manuali/Test manuali ID)"),
            new FlowAction("🚫 Rifiuta…", "rifiuta", "/rifiuta {id} {input}", "Lo sposta in To-Do Rifiutati con il motivo", RejectAsk),
        ],
        "attesa" =>
        [
            new FlowAction("🛠 Lavora", "lavora", "/lavora {id}", "Non aspetta più: Claude lo implementa"),
            new FlowAction("🚫 Rifiuta…", "rifiuta", "/rifiuta {id} {input}", "Lo sposta in To-Do Rifiutati con il motivo", RejectAsk),
        ],
        "corso" =>
        [
            new FlowAction("🛠 Lavora", "lavora", "/lavora {id}", "Claude riprende il task e lo porta in Da controllare"),
            new FlowAction("🧭 Guidami", "guidami", "/guidami {id}", "Lo fai tu, con Claude che ti guida passo passo"),
            new FlowAction("🧪 Test manuali", "test-manuali", "/test-manuali {id}", "Claude scrive o aggiorna il documento dei test manuali (Test manuali/Test manuali ID)"),
            new FlowAction("🚫 Rifiuta…", "rifiuta", "/rifiuta {id} {input}", "Lo sposta in To-Do Rifiutati con il motivo", RejectAsk),
        ],
        "valutare" =>
        [
            new FlowAction("🤔 Valuta", "valuta", "/valuta {id}", "Claude te la ripropone: approva, rimanda o rifiuta"),
            new FlowAction("🚫 Rifiuta…", "rifiuta", "/rifiuta {id} {input}", "La sposta in To-Do Rifiutati con il motivo", RejectAsk),
        ],
        "controllare" =>
        [
            new FlowAction("✅ Chiudi…", "chiudi", "/chiudi {id} {input}", "Approvato: va in To-Do Fatti con il link alla PR", "Link o numero della PR:"),
            new FlowAction("🧪 Test manuali", "test-manuali", "/test-manuali {id}", "Claude scrive o aggiorna il documento dei test manuali (Test manuali/Test manuali ID)"),
            new FlowAction("🌐 Verifica web", "verifica-web", "/verifica-web {id}", "Claude prova la modifica nel browser seguendo «Come testare»"),
            new FlowAction("🔁 Rifai", "lavora", "/lavora {id}", "Non va: Claude lo rifà (scrivigli cosa non va)"),
        ],
        _ => [],
    });

    private static List<FlowAction> Filter(IReadOnlySet<string> skills, FlowAction[] actions) =>
        actions.Where(a => a.Skill.Length == 0 || skills.Contains(a.Skill)).ToList(); // no skill: the buddy's own command
}

/// <param name="Command">Sent to Claude: {id} is the task id, {input} the answer to <paramref name="Ask"/>.</param>
/// <param name="Ask">A question to ask first (e.g. the PR link), or null.</param>
public sealed record FlowAction(string Label, string Skill, string Command, string Tip, string? Ask = null);
