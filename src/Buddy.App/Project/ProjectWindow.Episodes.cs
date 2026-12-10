using System.Text;
using Avalonia.Controls;
using Buddy.Core.Vault;

namespace Buddy.App.Project;

/// <summary>
/// 📓 Episodi: the episodes of the journal as cards, added and edited with their form.
/// </summary>
public partial class ProjectWindow
{
    private PageContent EpisodesPage(string filter)
    {
        var path = Episodes.PathFor(_settings);
        var episodes = Episodes.Read(path);
        var cards = episodes
            .Where(e => filter.Length == 0 || e.Raw.Contains(filter, StringComparison.CurrentCultureIgnoreCase))
            .Select(e =>
            {
                var chips = e.People.Select(p => new Chip($"👤 {p}", ChipKind.Plain)).ToList();
                if (e.Changes.Count > 0)
                {
                    chips.Add(new Chip($"✏ {e.Changes.Count} modific{(e.Changes.Count == 1 ? "a" : "he")} alle schede", ChipKind.Warm));
                }

                var body = new StringBuilder();
                void Section(string label, string value)
                {
                    if (value.Length > 0)
                    {
                        body.AppendLine(People.IsList(value) ? $"**{label}:**\n\n{People.AsList(value)}" : $"**{label}:** {value}").AppendLine();
                    }
                }

                Section("Cosa è successo", e.Facts);
                Section("Come ho reagito", e.Reaction);
                Section("Com'è finita", e.Outcome);
                Section("Su di me", e.AboutMe);
                Section("💡 Da ricordare", e.Lesson);
                if (e.Changes.Count > 0)
                {
                    Section("Modifiche alle schede", string.Join("\n", e.Changes.Select(c => "- " + c)));
                }

                // Screenshots (![[…]]) are found in the episodes' folder, where the form saved them.
                return new PageCard(e.Title, e.Date.ToString("dddd d MMMM yyyy", Italian), chips,
                    NoteLinks.ToMarkdown(body.ToString().TrimEnd(), EpisodesFolder, EpisodesFolder), EpisodeTarget + e.Key, "#C9A86A")
                {
                    // The local model goes back over it with questions, in the chat; nothing leaves the PC.
                    Actions = [new PageCardAction("🧭 Riflettiamo", "Il modello locale ti fa qualche domanda, una alla volta, per capire cosa c'era sotto e come superarlo", "")
                        { Local = ChatCommandAction + "/rifletti " + e.Key }],
                };
            }).ToList();
        var where = string.IsNullOrWhiteSpace(_settings.Mentor.JournalPath) ? "nella cartella del progetto" : "nel tuo diario";
        return new PageContent(
            $"{episodes.Count} episodi · in {Episodes.FileName} {where}, privati · dopo ogni episodio l'AI aggiorna le schede delle Persone (se è importante) o te lo propone",
            null, cards,
            [
                new PageButton("＋ Nuovo episodio", "episode:new", "Cosa è successo, con chi, come hai reagito e com'è finita (anche /episodio testo in chat)"),
                new PageButton("📄 Apri il file", "episode:file", $"{Episodes.FileName} così com'è scritto"),
                new PageButton("🧭 Cosa si ripete?", "episode:reflect", "Il modello locale legge gli ultimi episodi e ti aiuta a capire cosa torna (persone, reazioni, situazioni)"),
            ],
            filter.Length > 0 ? "Nessun episodio corrisponde alla ricerca." : "Ancora nessun episodio: raccontane uno con «＋ Nuovo episodio» o con /episodio in chat.");
    }

    /// <summary>The folder of Episodi.md (the journal, or the project): its images go in its Allegati folder.</summary>
    private string EpisodesFolder => Path.GetDirectoryName(Path.GetFullPath(Episodes.PathFor(_settings)))!;

    /// <summary>The form of an episode, empty for a new one or filled in to edit; null when cancelled (tests set it).</summary>
    internal Func<Episode?, Task<Episode?>>? ShowEpisodeForm { get; set; }

    /// <summary>The target of an episode's card on the Episodi page: a click opens its form, not the file.</summary>
    private const string EpisodeTarget = "episode:";

    private async Task<Episode?> EpisodeFormAsync(Episode? episode)
    {
        if (ShowEpisodeForm is { } stub)
        {
            return await stub(episode);
        }

        var people = NoteTitled(People.Note) is { } note ? People.Parse(note.Content) : [];
        var names = people.Count == 0 ? "" : " — " + string.Join(", ", people.Select(p => p.Nicknames.Count > 0 ? p.Nicknames[0] : p.Name));
        // Screenshots (a chat, an email…) pasted with Ctrl+V or dropped: saved next to Episodi.md, in its Allegati folder.
        var folder = EpisodesFolder;
        void Images(TextBox box) => EnableImages(box, folder);
        var values = await Settings.Dialogs.FormAsync(this, episode is null ? "Nuovo episodio" : $"Episodio «{episode.Title}»",
            new Settings.Dialogs.Field("Quando (AAAA-MM-GG, «oggi», «ieri», «lunedì»…)", episode?.Date.ToString("yyyy-MM-dd") ?? "oggi"),
            new Settings.Dialogs.Field("Titolo (in breve)", episode?.Title ?? "", Required: true),
            new Settings.Dialogs.Field("Persone coinvolte (separate da virgola)" + names, string.Join(", ", episode?.People ?? [])),
            new Settings.Dialogs.Field("Cosa è successo (solo i fatti; Ctrl+V incolla anche uno screenshot)", episode?.Facts ?? "", Multiline: true,
                Required: true, Height: 110, Prepare: Images),
            new Settings.Dialogs.Field("Come ho reagito, come mi sono sentito", episode?.Reaction ?? "", Multiline: true, Height: 80, Prepare: Images),
            new Settings.Dialogs.Field("Com'è finita; cosa rifarei diversamente", episode?.Outcome ?? "", Multiline: true, Height: 80, Prepare: Images));
        if (values is null)
        {
            return null;
        }

        var today = DateOnly.FromDateTime(DateTime.Today);
        var when = values[0].Trim().ToLowerInvariant() switch
        {
            "" or "oggi" => today,
            "ieri" => today.AddDays(-1),
            var text => Reminders.ParseDay(text, today) is { } day ? (day > today ? day.AddDays(-7) : day) : episode?.Date ?? today, // "lunedì": the last one
        };
        var named = values[2].Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(n => People.Find(people, n)?.Name ?? n).Distinct().ToList();

        // Editing keeps what the analysis wrote (Su di me, the changes made to the cards).
        return new Episode(when, values[1].Trim(), named, values[3], values[4], values[5], episode?.AboutMe ?? "", episode?.Changes ?? [],
            Lesson: episode?.Lesson ?? "");
    }

    /// <summary>
    /// "＋ Nuovo episodio": the form, then the episode is saved and the chat analyses it (/episodio-analizza): the cards of
    /// the people involved change at once for a macroscopic event, otherwise the changes are proposed there.
    /// </summary>
    internal async Task NewEpisodeAsync()
    {
        if (await EpisodeFormAsync(null) is not { } episode)
        {
            return;
        }

        Episode? saved = null;
        if (await WriteAsync(() => saved = Episodes.Add(Episodes.PathFor(_settings), episode)) && saved is not null)
        {
            ChatCommandRequested?.Invoke($"/episodio-analizza {saved.Key}");
            Reload();
        }
    }

    /// <summary>
    /// A click on an episode: its form, filled in. Saved in place; when what happened (facts, reaction, outcome) changed,
    /// the chat analyses it again (a change already on a card is not made twice).
    /// </summary>
    internal async Task EditEpisodeAsync(string key)
    {
        var path = Episodes.PathFor(_settings);
        if (Episodes.Read(path).FirstOrDefault(e => e.Key == key) is not { } episode)
        {
            await Settings.Dialogs.ShowMessageAsync(this, $"L'episodio «{key}» non è più in {Episodes.FileName}: la nota è cambiata.");
            return;
        }

        if (await EpisodeFormAsync(episode) is not { } edited)
        {
            return;
        }

        if (edited.Key != episode.Key && Episodes.Read(path).Any(e => e.Key.Equals(edited.Key, StringComparison.CurrentCultureIgnoreCase)))
        {
            await Settings.Dialogs.ShowMessageAsync(this, $"C'è già un episodio «{edited.Key}»: cambia il titolo.");
            return;
        }

        Episode? saved = null;
        if (await WriteAsync(() => saved = Episodes.Update(path, episode.Key, current =>
                // Changed while the form was open (the mentor's analysis or reflection, Obsidian): not overwritten.
                current.Raw.ReplaceLineEndings("\n").Trim() == episode.Raw.ReplaceLineEndings("\n").Trim()
                    ? edited
                    : throw new VaultConflictException(Episodes.FileName))) && saved is not null)
        {
            if (edited.Facts != episode.Facts || edited.Reaction != episode.Reaction || edited.Outcome != episode.Outcome
                || !edited.People.SequenceEqual(episode.People))
            {
                ChatCommandRequested?.Invoke($"/episodio-analizza {saved.Key}");
            }

            Reload();
        }
    }
}
