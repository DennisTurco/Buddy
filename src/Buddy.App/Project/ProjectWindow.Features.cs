using Buddy.Core.Chat;

namespace Buddy.App.Project;

/// <summary>
/// 🧭 Funzioni: what of the buddy you use and what you never tried (from <see cref="FeatureUsage"/>), with **Prova**
/// for the commands, and the project window's pages with how often you open them and a button to hide the ones you
/// never use from the side bar (they stay reachable with Ctrl+K).
/// </summary>
public partial class ProjectWindow
{
    private const string FeatureTryAction = "feature:try:";
    private const string PageHideAction = "feature:hide:";
    private const string PageShowAction = "feature:show:";

    /// <summary>Days without use after which a feature or a page counts as forgotten.</summary>
    private const int StaleDays = 60;

    /// <summary>Set by the app: the usage counts (null in the designer and in tests).</summary>
    internal FeatureUsage? Usage { get; set; }

    private PageContent FeaturesPage(string filter)
    {
        if (Usage is not { } usage)
        {
            return new PageContent("", null, [], [], "L'uso delle funzioni non è disponibile qui.");
        }

        var today = DateOnly.FromDateTime(DateTime.Now);
        bool Matches(string text) => filter.Length == 0 || text.Contains(filter, StringComparison.CurrentCultureIgnoreCase);

        var cards = new List<PageCard>();
        foreach (var feature in FeatureCatalog.All.Where(f => Matches(f.Title + " " + f.HowTo)))
        {
            var count = usage.Count(feature);
            var last = usage.LastUsed(feature);
            var (chip, accent) = Status(count, last, today);
            cards.Add(new PageCard(feature.Title, UseLine(count, last), [chip], feature.HowTo, null, accent)
            {
                Actions = feature.Try is { } command
                    ? [new PageCardAction("▶ Prova", $"Manda {command} nella chat", "") { Local = FeatureTryAction + command }]
                    : [],
            });
        }

        foreach (var (key, label, title) in Views.Where(v => v.Key is not ("overview" or "work" or "features") && !IsTab(v.Key) && Matches(v.Title)))
        {
            var use = usage.Get("page:" + key);
            var (chip, accent) = Status(use?.Count ?? 0, use?.Last, today);
            var hidden = SettingsStore.PageHidden(key);
            var chips = new List<Chip> { new("pagina", ChipKind.Plain), chip };
            if (hidden)
            {
                chips.Add(new Chip("nascosta", ChipKind.Plain));
            }

            cards.Add(new PageCard(label.Replace("  ", " "), UseLine(use?.Count ?? 0, use?.Last), chips,
                hidden ? "Non è nella barra laterale: la trovi con Ctrl+K." : null, null, accent)
            {
                Actions =
                [
                    hidden
                        ? new PageCardAction("👁 Mostra", "Rimettila nella barra laterale", "") { Local = PageShowAction + key }
                        : new PageCardAction("🙈 Nascondi", "Toglila dalla barra laterale (resta in Ctrl+K)", "") { Local = PageHideAction + key },
                ],
            });
        }

        var never = FeatureCatalog.All.Count(f => !usage.Used(f));
        return new PageContent(
            $"Cosa usi del buddy · {never} {(never == 1 ? "funzione mai provata" : "funzioni mai provate")} · si contano solo i numeri, mai cosa scrivi",
            null, cards, [new PageButton("↻ Aggiorna", "refresh")], "Nessuna funzione corrisponde al filtro.");
    }

    /// <summary>"usata 12 volte, l'ultima il 3 dic", "mai usata".</summary>
    private static string UseLine(int count, DateOnly? last) =>
        count == 0 || last is not { } day
            ? "mai usata"
            : $"usata {count} {(count == 1 ? "volta" : "volte")}, l'ultima il {day.ToString("d MMM", Italian)}";

    private static (Chip Chip, string Accent) Status(int count, DateOnly? last, DateOnly today) =>
        count == 0 || last is not { } day ? (new Chip("mai provata", ChipKind.Warm), "#E8B86A")
        : today.DayNumber - day.DayNumber > StaleDays ? (new Chip($"ferma da {today.DayNumber - day.DayNumber} giorni", ChipKind.Plain), "#9AA5B1")
        : (new Chip("in uso", ChipKind.Good), "#7BC47F");

    /// <summary>The Funzioni page's card buttons; false when <paramref name="local"/> is not one of them.</summary>
    internal async Task<bool> RunFeatureActionAsync(string local)
    {
        if (local.StartsWith(FeatureTryAction, StringComparison.Ordinal))
        {
            await SendInChatAsync(local[FeatureTryAction.Length..]);
            return true;
        }

        var hide = local.StartsWith(PageHideAction, StringComparison.Ordinal);
        if (!hide && !local.StartsWith(PageShowAction, StringComparison.Ordinal))
        {
            return false;
        }

        SettingsStore.SetPageHidden(local[(hide ? PageHideAction : PageShowAction).Length..], hide);
        Reload();
        return true;
    }
}
