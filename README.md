<p align="center"><img src="docs/icon.png" width="128" alt="Buddy" /></p>

# Buddy

A small pixel-art desk companion for Windows and Linux, and a mentor. Click it to open a chat bubble:

- **local model** (Ollama) for quick answers grounded on the notes of one Obsidian project folder (read-only);
- **Claude** (Claude Code CLI) for real tasks, in the same thread, with permission prompts answered from the bubble;
- **mentor**: its main goal is to help you grow as a developer and as a person, not just to make work easier.

## Requirements

- Windows 10/11 or Linux (developed on Ubuntu with GNOME), .NET 10 SDK
- [Ollama](https://ollama.com) running locally, with the configured model pulled (`ollama pull llama3.2:3b`)
- Claude Code CLI logged in (`claude` then `/login` in a terminal)
- For dictation: a Whisper ggml model, e.g. `ggml-small.bin` from `huggingface.co/ggerganov/whisper.cpp`, in
  `<data>/models/` (or set its path in the settings)
- Optional, to attach PDFs to the local model: `pdftotext` (poppler-utils on Linux; on Windows from poppler). Word
  (.docx) and OpenDocument (.odt) files are read without it; Claude opens PDFs by itself.

`<data>` below is the per-user folder: `%APPDATA%\Buddy` on Windows, `~/.config/Buddy` on Linux.

The UI is [Avalonia](https://avaloniaui.net), the same on both systems. What differs per OS lives in
`src/Buddy.App/Platform/`:

| | Windows | Linux |
|---|---|---|
| Tray icon and notifications | WinForms `NotifyIcon` (balloons/toasts) | Avalonia tray icon (StatusNotifierItem; on GNOME it needs the AppIndicator extension, enabled by default on Ubuntu) and `notify-send` |
| Global shortcut | Registered by the app (`Assistente → Scorciatoia globale`) | Set in the desktop: bind a shortcut to `Buddy.App --hotkey` (see below) |
| Idle time | `GetLastInputInfo` | GNOME idle monitor over D-Bus (`gdbus`); X11 screensaver extension on X11 sessions |
| "Do not disturb" | Microphone in use by another app, full-screen app or presentation, Windows focus assist | Microphone in use by another app (PipeWire, `pw-dump`), GNOME "do not disturb". Full-screen apps are not detected |
| Microphone | WinMM (NAudio) | `pw-record` (PipeWire) or `arecord` |
| Start at login | Registry `Run` key | `~/.config/autostart/buddy.desktop` |

On Linux the windows run through X11 (XWayland on a Wayland session), which lets the pet place itself and stay on
top like on Windows.

**Global shortcut on Linux.** Wayland does not let apps grab keys, so the desktop does it: in GNOME, Settings →
Keyboard → Keyboard Shortcuts → Custom Shortcuts → add one with command `/path/to/Buddy.App --hotkey` and the keys
you like (e.g. Ctrl+Alt+B). Only one buddy runs at a time: a second launch hands its request to the running one, so
`--hotkey` opens the chat with the clipboard attached, and launching the app again just opens the chat.

## First run

A short wizard asks your name, the buddy's name and **personality** (calm mentor, motivating coach, ironic friend,
direct and challenging, old sage, or your own description), your **interests** outside work (music, films, chess…,
used for off-topic chats that keep you company) and the journal folder. It can be repeated from
Impostazioni → Mentore e voce.

## Mentor

| | |
|---|---|
| Check-in / check-out | Morning: priorities from the vault and one question to plan with intention. Evening: what went well, what blocked you, what you'd change, mood 1-5. |
| Before delegating | When you press a task button (e.g. `/lavora ID`), it first asks how *you* would approach it; Claude then reviews your approach before starting. |
| Pills | Knowledge pills (e.g. TCP vs UDP), method tips, "explain it to me" questions, everyday-approach ideas, chosen from your profile and, about 2 times out of 3, from what is behind the task you are on (branch and changed files); never repeated (`Pillole.md`). |
| Spaced review | A quick recall question on a pill seen days ago (after 2, 7, 21, 60 days; a wrong or partial answer brings it back after 2). Claude grades the answer (✓ / ~ / ✗), explains what was missing and logs the result in `Pillole.md`. Nothing is asked when no pill is due. |
| Chats | Growth questions (books, what you are learning), off-topic questions on your interests just for company, and questions to get to know you better. When a task moves to *Da controllare* the mentor asks one question to learn from it while it is fresh. Under an open question, **🤔 Spiegamelo tu** gets an explanation instead of another question. |
| Memory | When you start a new conversation (with Claude or the local model, after a few messages), or with `/ricorda`, the mentor proposes what is worth keeping: decisions (`Decisioni.md`), project context and open questions (`Contesto.md`), ideas not decided yet (an appunto, never a task), terms, things learned, notes on colleagues. Nothing is written without a click, and each save can be undone. Each new Claude session gets the latest decisions, context and open questions, so it does not ask again what was already settled. |
| Profile | `Profilo.md` keeps goals, reading, learning, interests, strengths, things to improve and a **personal profile** (motivation, work and learning style, how you handle stress and feedback). Written from your answers as dated hypotheses with the evidence, never diagnoses — yours to read and correct. |
| Check-out and goals | The evening check-out comes with a **draft of the day** already filled in (tasks closed or in review, commits, the pill, hours at the PC, chats) to correct. `/obiettivi` keeps 2-3 **quarter goals** in Profilo.md; the weekly retro measures the week against them. |
| Results and direction | `/risultati` keeps `Risultati.md` in the journal: per quarter, one line per result with its impact and the proof (task, PR, decision), from the diary, the retros and the project; the weekly retro adds the week's on its own. `/risultati anno` writes the year's story for the annual review. `/direzione` writes where you want to be in one or two years (`## Direzione` in Profilo.md): the quarter's goals and the retro are measured against it. Also from 🪞 Profilo. |
| 1:1 | `/colloquio [persona]` (or the manager set in Impostazioni → Mentore) prepares the 1:1 in `Colloqui/<day>.md`: what you did with its impact, where you need help, what to ask (also about your direction) and whether last time's commitments were kept. After it, *📝 Com'è andato* (or `/colloquio esito`) writes the feedback and the commitments in the note and the feedback in Profilo.md. |
| Breaks and focus | A break suggestion after long continuous activity at the PC; `/focus [min]` silences the mentor and asks how it went. |
| Weekly retro | On the chosen day Claude writes `Retro/<year>-W<week>.md` from the diary, the vault and your commits, with one strength and one habit to work on. |
| Trends | The buddy counts, per week, active hours at the PC, focus blocks, check-ins, pills, reviews, chats, approaches and tasks delegated (/lavora) or done with a guide (/guidami): after three delegated in a week it suggests doing the next with /guidami (`/andamento` shows the last 4 weeks and the skills map from the pills and their reviews). The retro also proposes a **weekly challenge**, a small practical exercise on your code, and checks the next week whether you did it. The retro adds a row to `Andamento.md` (average mood, hours, focus, reviews, whether last week's habit was kept) and compares the week with the previous ones. |
| Do not disturb | The mentor stays quiet while another app uses the microphone (a call), an app is full screen or presenting, or "do not disturb" is on (see the table above for what each system detects); due messages wait until you are free. Pills, reviews and friendly chats also wait until the chat has been quiet for a while after you worked with Claude or the local model (20 minutes by default, Impostazioni → Mentore). |
| Daily limit and 👍/👎 | Besides check-in, check-out and the retro, the mentor writes on its own at most 4 times a day (pills, reviews, chats, breaks, task retros, tips; Impostazioni → Mentore, 0 = no limit): the rest waits for tomorrow. Its unasked messages carry 👍/👎; a kind with clearly more 👎 comes half as often. `/andamento` and `/mentore funzioni` show the votes. |
| Tip of the day | Once a working day, after the check-in, a feature of the buddy you never used, with **Prova**. `/mentore funzioni` lists what you use (commands, skills, project window pages: counts only, in `<data>/feature-usage.json`), what you have not used for 60 days and what you never tried. |
| Old episodes | Once a month the mentor proposes removing the episodes older than 12 months (Impostazioni → Mentore; with ↶ Annulla): notes about colleagues should not be kept forever. |
| Pause and backup | `/mentore pausa [giorni]` silences the mentor for a few days (3 by default, at most 60; `/mentore riprendi` to come back), for holidays or busy weeks. `/mentore backup` zips the journal folder (and the episodes, if they sit in the project) into `<data>/backups`, keeping the last 10: these notes are outside the shared vault, so nothing else keeps a copy. |

Your answers are written by Claude (one-shot `claude -p` with a cheap model) into the journal folder only: writing
elsewhere is denied by the CLI. Commands: `/checkin`, `/checkout`, `/pillola [ripasso]`, `/chiacchiera`, `/retro`,
`/focus`, `/andamento [profilo]`, `/obiettivi`, `/direzione`, `/risultati [anno]`, `/colloquio [persona | esito]`, `/episodio`, `/prepara`, `/ricorda [controlla]`, `/salute`, `/salta`,
`/mentore [pausa | riprendi | funzioni | backup]`. The older names (`/ripasso`, `/resoconto`, `/competenze`,
`/controlla-fatti`, `/rifletti`, `/funzioni`, `/backup`) still work when typed, but are no longer suggested.

**Health check.** At startup the buddy checks Ollama and its model, the Claude CLI, the vault, the repository, the
journal folder, Whisper, `pdftotext`, `gh`, whether you are logged in to Claude and where the private notes are; problems are said once (again only when
they change), `/salute` shows the whole list with how to fix each one.

**Private notes.** Episodi, Profilo, Pillole, Andamento, Risultati, Colloqui, Persone, Persone (privato), Registro, Trascrizioni and the Diario are never meant
for a commit: `/commit` warns when one of them is among the changes (whatever the *File da non committare* list says)
and tells Claude to leave it out; their changes are also taken out of the diff sent to the models. The health check also warns when the episodes sit in the project folder for lack of
a journal, when the vault or the journal is inside the repository, or when the journal is in a synced folder
(OneDrive, Dropbox…).

**Simple mode** (first-run wizard, or Impostazioni, next to *Risposte rapide*): hides the advanced pages of the project window
(Persone, Episodi, Conversazioni, Grafo, Flusso, Costi, Test web, Modifiche dell'AI) and leaves the
people commands out of the suggestions (they still work when typed); the mentor does not bring up people.

**🧭 Funzioni** (project window, under Andamento): every feature with how often you used it and **▶ Prova** for the
never-tried ones, and every page with **🙈 Nascondi** to take the ones you never open out of the side bar (they stay
in Ctrl+K).

**Example project.** Without a project yet, the first-run wizard offers to create *Progetto di esempio* next to your
projects: the flow template with a few invented tasks, notes, a decision, a term and two people, to look around the
board and the pages. Delete its folder when you no longer need it.

## Voice

🎤 in the bubble: click to talk, click again to stop; the text is transcribed **locally** with Whisper and put in the
input box to check before sending. Nothing leaves the PC.

## Configuration

Right click on the pet → **Impostazioni…** edits everything below and restarts the buddy to apply it:
appearance (name, font, bubble colours with light/dark presets, the logo: the speech bubble or the pixel-art face), the character (colours, size, animation speed,
always on top, remembered position, start at login, custom pixel art), models and paths, the local model's
personality (system prompt), Claude tools allowed without asking, and the chat phrases.

**Custom pixel art**: a folder with one PNG per state (`idle`, `think`, `work`, `alert`, `error`), each a horizontal
strip of square frames; `claude-<state>.png` applies only in Claude mode; missing files fall back to the built-in
character. "Esporta modello" writes the built-in frames there as a starting point.

**Prompts**: the wording of what the buddy asks the models (mentor, local model, calls, people, episodes…) lives in
`src/Buddy.Core/Prompts/<area>/<name>.md`, built into the app; `{{name}}` marks a value filled in by the code. To change
one without rebuilding, copy it to `<data>/prompts/<area>/<name>.md` and edit it: that copy wins over the built-in one
(a placeholder you leave out is simply not used).

Defaults are in `src/Buddy.App/appsettings.json`. Personal values go in `<data>/appsettings.json` (written by
the settings window), which overrides them. Window position is kept in `<data>/state.json`. Minimal example:

```json
{
  "Buddy": {
    "ProjectPath": "C:\\path\\to\\vault\\project",
    "Claude": { "WorkingDirectory": "C:\\path\\to\\repo" }
  }
}
```

| Setting | Meaning |
|---|---|
| `ProjectPath` | Vault folder the local model reads (never written). Also passed to Claude with `--add-dir`. |
| `AlwaysIncludedNotes` | Notes always added to the local context (default none). |
| `TaskIdPattern` | Regex for task ids; blocks mentioning an id found in the question are added to the context. |
| `MaxContextChars` | Vault text budget for the local model. Bigger = slower first token. |
| `Ollama.Model` / `KeepAlive` | Model and how long it stays loaded. The app preloads it at startup. |
| `Claude.WorkingDirectory` | Folder Claude Code runs in (its CLAUDE.md, skills and settings apply). |
| `Claude.Model` | Optional model alias. |

## Usage

- Click the pet: open/close the bubble. Drag it to move. Right click: menu (chat, project board, new conversation,
  open the project vault in Obsidian, settings, exit).
- In the chat: ↑/↓ recall the messages sent before (kept across restarts); typing `/` suggests the commands and
  skills (↑/↓ to choose, Tab or Enter to complete; a mistyped command is caught instead of going to Claude); while a
  model answers, a strip shows how long it has been working with **■ Ferma**; scrolled up, new text does not pull
  the chat down (**↓ ultimi messaggi**); answers have a copy button and their time; code blocks are highlighted
  per language, with **⧉ Copia**; ↺ starts a new conversation.
  More: **Ctrl+F** searches the conversation; under an answer, *Più semplice / Un esempio / Riassumi* ask the same
  model again; the model button (or `/modello`) picks Claude's or the local model, and the input says what a turn
  usually costs with it (average of your own turns); files of the repo dropped on the chat become `@path` references
  for Claude (Shift while dropping attaches them); **🕘** lists the saved conversations (`<data>/conversations`) and
  reopens one, Claude resuming its session. Running from the sources, a newer build is announced and `/aggiorna`
  rebuilds and restarts on it.
  Also: buttons under some messages run their command (e.g. *Passa a Sonnet*, *Crea la checklist*); `/riprendi` (offered
  at start) tells where you left off: the task of the branch, the last conversation on it (reopen it), changes not
  committed, manual tests to do; `/appunto testo` or **Shift+🎤** puts a line in *To-do Appunti*; `/commit` warns about
  the files you never commit (Impostazioni → *File da non committare*); past the **daily budget** (5 $ by default) the
  buddy offers a lighter model; the model menu has *Scelta automatica* (Haiku for short questions, Opus for /lavora and
  /analisi); `/log` (not suggested) shows the latest warnings and errors; `/segnala [cosa è successo]` prepares the text of a bug
  report (version, system, what is configured, the latest errors) with paths, names, emails and keys taken out, to
  read and paste in an issue: nothing is sent.
  And: **Ctrl+ / Ctrl- / Ctrl+0** (or Ctrl+wheel) change the size of the messages; **📌** pins a message in a strip at
  the top; **💾** saves an answer as a note in one of your pages (Pagine/Da Claude by default); **request templates**:
  `/scorciatoie nome = testo` (with `{testo}` for what follows), then `/nome …`; `/scorciatoie` lists them (`/modelli` still works).
- **Bacheca del progetto** (pet or tray menu) — the project window, read from the vault's flow notes:
  - *Panoramica*, the home: **Da guardare oggi**, one line per thing grouped by why — to review (Da controllare),
    commitments late or due by tomorrow, the company's and the project's goals at risk or past their date, browser
    scripts whose last run failed, manual tests to finish on the tasks in review, people a waiting card depends on and
    not heard for 3 days, tasks past or within 3 days of their *Scadenza*, tasks in progress or waiting unchanged for
    5 days (*ferma da N giorni*), decisions whose review day has come, overdue evaluations, items no longer waiting,
    P1, appunti to sort — the first five of each with *+ altri N*; a click opens the card or the page. Some lines settle
    there: *✓ Fatto* ticks a commitment, *⏰ +7 giorni* postpones an evaluation, *👤 Sentita* marks a person as heard.
    Above them, the day in one line («Oggi: 2 scadenze, 1 impegno, …»), and the project's **health**: green, yellow or
    red with the reasons and the colour of the last weeks (kept in Buddy's data folder, `health-history.json`). It
    comes from management signals, grouped under their own headings: *⚠ Rischi da guardare* (happened, high with no
    mitigation, due for review), *❓ Decisioni da prendere* (due within 3 days or late), *🤝 Deleghe da verificare*
    (a colleague's commitment due within 2 days, someone with 4+ open commitments) and *⚖ Carico di lavoro* (the
    estimates promised for the next 3 weeks against *Ore a settimana per questo progetto* in Impostazioni, the tasks in
    progress over the limit). A signal can become a risk with *⚠ Rischio*. **📄 Report di stato** writes the report
    for who follows the project (Word or markdown): status and trend, done in the last 2 weeks, in progress, main
    risks, decisions needed, where help is needed, next steps. **📅 Punto della settimana** (`/punto`, and proposed by
    the mentor after the weekly retro) is the Friday ritual in the chat: the colour and its trend, last week's
    priorities, risks to look at, choices due within a week, colleagues' commitments to check, decisions to review and
    the workload; your reply (three lines) is saved as the week's priorities in `Priorità.md` (undoable) and shown
    under the colour. In the first week of a quarter it also offers the **🔍 Retro di gestione** (`/retro-gestione`):
    Claude rereads the quarter's decision outcomes, risks that happened and delegations, names your recurring patterns
    with examples and proposes one habit to train. **🚦 Grafici** opens the *Stato* tab (*Decisioni e rischi*): the
    colour week by week, the hours promised against the time there is, the open risks' 3×3 matrix, how the decisions
    turned out and colleagues' open commitments, then today's signals. *☀ Pianifica la giornata* picks three tasks
    (in progress, then the nearest deadlines, then P1): they get *🎯 oggi* on the board and their own group (kept for
    the day in Buddy's data folder). *🔓 Sbloccati* lists the tasks whose `[dopo:: …]` were closed in the last week,
    *🔁 Da ripetere* the closed tasks with `[ripeti:: settimana]` (also `2 settimane`, `mese`, `trimestre`, `anno`)
    not written again yet: *＋ Ricrea* writes the new one with the next ID and deadline. Hovering a task's line shows
    its card (column, priority, estimate, deadline, Fatto quando). *📄 Esporta* saves the project's state in Word or
    markdown (in progress, to review, due, blocked or stalled, closed in the last two weeks, next).
    Then *Stato attuale*, the last closed tasks and the vault's health. The counts per step are on the board and the
    weekly new/closed chart in *Andamento → Flusso*;
  - *Bacheca*: Appunti, Da valutare, Da fare (sorted by priority), In attesa, Da controllare; In corso warns when it
    holds more than 2 tasks at once. A card's side panel has its buttons (✏ Modifica — also Ctrl+E —, Obsidian,
    Ricordamelo, Chi) right under the title, then details, what is left, history, tags, Claude's actions, 🗑 Elimina.
    The card form starts with what a card needs (title, priority P1/P2/P3 and estimate with one click, Fatto quando,
    context, goal, tags) and folds the rest under *Altri campi* (ID, where, assigned by, type; for a review: files,
    commit); closing it with something typed asks first. In the panel: P1/P2/P3 in one click, a double click on the
    title renames the card, a *Fatto quando* of several lines is a list to tick (written in the card as `✓ …`), ↑/↓
    go to the card above or below, and *Collegati* lists its goal, its person and the decisions, calls and
    commitments that name its ID (a click opens them). While typing in a form, the people of *Persone* are suggested
    where a name goes (Assegnato da, Chi, the people of an episode) and the notes' titles after `[[`; an empty
    *Fatto quando* is pointed out; *Tipo* suggests the types already used. A new task can start from a template
    (*Bug*, *Funzionalità*, *Analisi*: Fatto quando, context, estimate and tag to fill in) and have a *Scadenza*
    (`[scadenza:: 2026-12-20]`, a chip on the card, red when due). A task in progress or waiting that has not changed
    for 5 days gets *⏳ ferma da N giorni* (since when each card is unchanged is kept in Buddy's data folder,
    `card-activity.json`, not in the vault). Every quick change (priority, rename, a *Fatto quando* tick, tags,
    reminder, the form) can be taken back like a move: *↶ Annulla* at the bottom or Ctrl+Z. **Ctrl+click** marks
    several cards: a bar gives them a priority or a tag, or moves them to a column, all at once (one Annulla);
    Esc clears it. **?** or F1 lists the window's shortcuts. The panel also has *🔒 Dopo…* (`[dopo:: T-004]`: the
    card says *🔒 dopo T-004* until that task is closed), *⏱ Avvia timer* / *⏹ Ferma timer* (the time is added to
    `[tempo:: 1h20]` and shown against the estimate, amber when over; *Andamento → Flusso* compares the closed tasks'
    hours with their estimates) and *⧉ Duplica* (the same task with a new ID). Its *Cronologia* also lists the columns
    the task went through. The board's filter reads `#tag`, `p1` and `@persona` too, and *⛃ Salva filtro* keeps it as
    a chip (right click removes it). An appunto dragged onto Da fare or Da valutare opens the task form filled from it.
    *＋ Sottotask* writes a task that is a part of this one (`[parte:: T-004]`): the parent shows *☑ 2/5 sottotask*,
    lists them in *Collegati*, and is not closed while one is open. *Aggiungi una nota…* under the buttons writes a dated
    line under the card (`- 2026-12-15: sentito Gino`). With a card open: **1/2/3** priority, **T** timer, **D**
    duplicate, **M** move to another column, **N** a note; a double click on a card's title renames it on the board.
    Each column can have a limit (*Impostazioni → Modelli e percorsi*: In corso 2, Da controllare 3, Da fare none by
    default): past it the column's edge turns amber and its head says so. The **Calendario** tab shows the open cards'
    deadlines, reminders and review or waiting days on a month: a click opens the card, dragging an entry to another day
    moves that date (with Annulla). The mentor says once a day which tasks are due tomorrow or late and which were just
    unblocked. *🌙 Chiudi la giornata* in the Panoramica sums the day up (tasks closed and moved, time measured) and moves
    the planned tasks left to tomorrow's plan. *Settimana* shows the time measured per day and per tag, *Archivio* the
    last months as chips (tasks closed, hours, Claude cost in the tooltip) to see one month only. *Nuovo appunto* in the side bar reads `#tag`, `p1`…`p3`
    and `@nome`: «Export lento #bug p1 @Gino» becomes the appunto with its tag, priority and person;
  - *Archivio*: Fatti (total Claude cost, reworks) and Rifiutati, narrowed by period (last week, month, 3 months, year);
  - *Test manuali*: the checklists in `Test manuali/` (one `.md` per task, `- [ ]` cases), with progress and cases to
    redo; tick a case and it is written to the file as `- [x]` (refused if the note changed meanwhile). *Aggiorna con
    Claude* sends `/test-manuali ID`; a task's side panel links to its checklist; **📄 Esporta in Word** writes a
    .docx with only the cases ticked (by section, with task, date and count) to attach to the card in Jira;
  - *Test web*: the saved browser scripts of the `Test web` note (what they cover, last run ✅/❌, command) and the
    screenshots of the `Test web` folder grouped by task (click to open);
    **▶ Esegui** on a script runs its command (or `npx playwright test <file>`) in the scripts folder named in the
    Scheda progetto or in the Test web note (*Cartella degli script di test*; a relative path is taken from the repo),
    without Claude: live output, ■ stop, the outcome from
    Playwright's summary, and "Ultima esecuzione: <date> ✅ (2/2)" written back in the note. A failed run can be sent
    to Claude (🧠 *Chiedi a Claude*) with the end of its output;
  - *Note*: the vault like a code editor's explorer — every folder (empty ones too, folders first) and every file, the
    notes and the others (images, PDFs, exports…, muted with their type); folders fold and unfold, a file that is not a
    note shows its details and is read in place — an image shown, code and text (SQL, JSON, scripts, logs…) highlighted, CSV as a table, Word with its headings, lists, bold and tables, OpenDocument and PDF as text — and opens with its own program on a double click. A click on an image in a note (or in a chat answer) opens it bigger in its own window: the wheel zooms, dragging moves it, a double click switches between fitted and 100%, Esc closes. Every note has
    `[[links]]` between them and is editable as a whole (Ctrl+S). **Images**: Ctrl+V a
    screenshot (or image files copied in Explorer), or drop image files, in the note or card editor: they are saved in
    the project's `Allegati/` folder (files already in the vault are only linked) and embedded at the cursor as
    `![[Pasted image 20261116143005.png]]`, the way Obsidian does; the preview shows them.
  - *Grafo*: the notes and their links as a graph, like Obsidian's (colour = top folder, size = links; wheel zooms,
    drag pans or moves a note, hover lights up its links, click opens it; options for unlinked notes and links to
    notes not yet created; *Colori per task* groups the notes of each task). *🕸 Grafo* in a note shows it there.
  - **Your pages**: every sub-folder of `Pagine/` in the project folder is a page in the side bar (*＋ Nuova pagina…* creates
    one); its notes are cards, *＋ Nuova nota* writes one by hand (title and markdown), and chat answers can be saved there.
  - More pages: **Settimana** (day by day: commits, tasks closed, commitments done — the day they were ticked — and taken, calls, agreements and decisions, episodes, people heard, Claude spending, mood from the journal; ‹ ›; *🧠 Recap della settimana* has Claude write the recap from all of it, with what is still open),
    **Costi** (spending per week and per model, tasks by cost), **Decisioni** and **Glossario** (the notes as searchable
    cards, with *Registra decisione* / *Nuovo termine* and *✏ Modifica* on each card; for a term, the notes that use
    it). A decision taken "for now" can have a date to look at it again (`[rivedere:: 2027-01-10]`, *Da rivedere il*
    in the form): from that day it comes first on the page and in the Panoramica. *Cosa ti aspetti* (`[atteso:: …]`)
    says what the decision should bring; *⚖ Com'è andata* on its card records the verdict (giusta, in parte,
    sbagliata) and what happened (`[esito:: 2027-01-12 · in parte — …]`), optionally with a new date to look again. A
    decision with an expectation and no review date is asked about after a month, and the page counts the verdicts:
    the track record of your choices. *🧠 Pre-mortem* on a decision, and *🧠 Aiutami a decidere…* (`/decidi`), have
    Claude reason on it: what it proposes to record (a risk, a decision, a choice to make) comes back as buttons.
    **Rischi** (`Rischi.md`): each risk with probability, impact, who follows it, the signal that it is coming, the
    mitigation, a review date and a task, in a 3×3 matrix; *✓ Mitigato*, *⚠ È successo*, *✕ Chiudi* on its card,
    *🧠 Pre-mortem…* (`/premortem`) to find new ones. **Da decidere** (`Da decidere.md`): the open choices with who
    decides, by when and what not deciding costs; *⚖ Decidi* writes the decision in Decisioni and removes it.
    **🧹 Da riordinare** (*Conoscenza*): the notes you wrote and the files Claude made that nobody changed for 3 months,
    one card each — *🗑 Elimina* moves it to the vault's `.trash`, *✓ Tienila* asks again in 3 months (kept in
    `stale-notes.json`). Transcripts, the flow's notes and templates, the notes the buddy keeps (Decisioni, Rischi,
    Persone, Registro…) and files a note embeds are never offered. **🚫 Non facciamo** (`Non facciamo.md`): what was
    decided not to do, why, who said no and when to look at it again; Claude gets it in its session memory and in
    /decidi and /premortem, and does not propose it again (its answers can add one: *🚫 Non facciamo: …*).
    *📣 Escalation* on a risk that happened or is high, and on a choice past its date (or `/escalation problema`), has
    Claude write the draft for whoever can unblock it (Impostazioni → Mentore → *Il tuo responsabile*): the problem
    and what is needed, the impact, 2-3 options with a recommendation, what was already tried, by when; only a draft,
    nothing is sent. The Rischi tab and the Decisioni tab show the risk matrix and the decisions' outcomes as charts.
    *Trascrizioni* lists first the calls
    still to clean up and those with actions left. The forms of these pages say which required field is missing,
    confirm with Ctrl+Enter and ask before closing with something typed. Dates are picked from a calendar (a person's last contact, a
    goal's *Entro il*, an episode's day); a person's *Rapporto*, *Come comunicare* and *Note* are folded under *Come
    lavorarci* until one is filled in. A card of Decisioni, Glossario, Obiettivi, Persone or Trascrizioni opens on the
    side with all its text, its buttons, *Apri il task* and *Apri la nota*. A person's panel also has *✏ Modifica*,
    *👤 Sentita oggi* and *🗣 Prepara una conversazione*; a call's has its whole summary, decisions and open points, and
    its actions as boxes to tick (written in the call's note).
  - **Pages with tabs**: related pages share one entry of the side bar, with their tabs under the title — *Obiettivi* (Obiettivi, Azienda), *Bacheca*
    (Attivi, Archivio), *Test* (Test manuali, Test web), *Andamento* (Settimana, Flusso, Costi, Il mio profilo),
    *Persone* (Persone, Episodi), *Conversazioni* (Trascrizioni, Registro, Impegni), *Decisioni e rischi* (Decisioni, Da decidere, Rischi, Glossario). Each opens
    on the tab shown last; a tab left out by simple mode or the work mode is not offered. Ctrl+K opens a tab directly,
    Ctrl+1…9 the side bar's pages top to bottom.
  - **Altro** (the side bar's last group, folded every time the window opens): *Grafo*, *Modifiche dell'AI*, *Funzioni*.
  - **Episodi** (`Episodi.md` in the journal, or in the project folder without one; private): what happened at work with
    someone, the facts kept apart from how you reacted and how it ended. *＋ Nuovo episodio* on the page, or
    `/episodio testo` in the chat. Screenshots (a chat, an email) can be pasted with Ctrl+V or dropped in the form's
    fields: saved in the `Allegati/` folder next to `Episodi.md`, shown on the episode's card and read by Claude. A click
    on an episode opens the same form to edit it (*📄 Apri il file* shows the file); changed facts are analysed again. Claude reads it with the cards of the people involved: for a macroscopic event (open
    conflict, escalation, trust broken or rebuilt, change of role) it updates their *Rapporto*, *Come comunicare* or
    *Note* at once, each change with a *↩ Annulla* button and written in the episode; smaller ones come as proposals
    with a button. A line on how you communicated goes in the episode («Su di me»), and the Friday retro turns the
    week's episodes into the «Come comunico» section of Profilo.md (behaviours, not labels). The person's card shows
    their episodes, and the buddy uses the last ones when advising how to approach them.
    **Da ricordare**: the analysis also writes one practical line for next time («mandarle i dati prima»), from what
    you would do differently; it comes back when that person does — under them in the mentor's daily list, in the
    `/sentita` reply («ti eri ripromesso… com'è andata?»), on their card, in the buddy's context and in `/prepara`
    (also *🗣 Prepara conversazione…* on the Persone page).
    **Missing people are added**: someone named in an episode (in *Persone coinvolte*, or found by the analysis in the
    text or the screenshots) or in a card's `[chi:: …]` who has no card in Persone gets one, with the role if known and
    a note on where they came from, to complete later; Claude does the same for the people it meets in the tasks.
  - **Trascrizioni** (`Trascrizioni/` in the project folder, one note per call, `2026-11-24 Titolo.md`): *＋ Nuova
    trascrizione* takes the text of a call (a WebVTT export of Teams/Meet/Zoom loses its timings and becomes
    «Nome: testo» lines), with optional title, date, people and task. It is saved at once as pasted, then Claude
    (one-shot `claude -p`, in the background, up to 20 minutes) cleans it with the names of Persone and the terms of
    Glossario and writes *Riassunto*, *Decisioni*, *Azioni* (a `- [ ]` checklist), *Punti aperti* and the cleaned
    *Trascrizione*; the original stays at the bottom. Cards show the summary, people, task and actions done; an empty
    title becomes Claude's (the file is renamed). Then the people of the call get a card when missing and «Sentita» on its day, and Claude reads the call for their cards like for an episode (role, what they take care of, notes, how to communicate: important things written at once with ↩ Annulla, the rest proposed in the chat; `/trascrizione-persone Trascrizioni/…md` does it again). Each card has a button per action still to do (🛠) and per open point (🤔): Claude works on it in the chat with the call, the code and the vault, and answers with what it found, the steps and, when someone must be asked, a draft of the message (an analysis: nothing changed or committed). A note edited while Claude works is not overwritten; *🧹 Sistema in
    sospeso* tries again.
  - **Registro** and **Impegni** (group *Persone e accordi*): what is said between colleagues, for the organisational side.
    `Registro.md` in the project folder holds one line per entry: information (`/registro detto Domenico: i test in PROD li decide lui #CleanEnergy`),
    agreements (`/registro accordo …`), commitments (`/registro impegno Tony: mandarmi i sinonimi entro venerdì`, `io:` when it is yours) and decisions;
    the calls in `Trascrizioni/` add theirs (Decisioni, Azioni, Da ricordare) without copying them. *📒 Registro* shows them day by
    day; *✅ Impegni* groups who has to do what (yours first, late ones marked) and ✅ ticks one where it is written (the registry or
    the call's note). Each person's card shows what they owe you and what they said last, with *🧠 Cosa ci siamo detti*.
    With a shared notes folder, its `Registro.md` holds what belongs to no project (the form's *Vale per → Tutta l'azienda*),
    shown in Registro with the project's; *✅ Impegni*, the person's card and `/registro` also read the registries and
    calls of the other saved projects using the same shared folder, each entry labelled with its project and ticked in its note.
    **`/registro` followed by a question** (or *🧠 Chiedi…*): «cosa ci siamo detti con Domenico sui test in PROD?», «cosa è ancora aperto su CleanEnergy?» —
    Claude answers from the entries, the calls and the cards picked for the question, citing the source of each thing; `/registro` alone
    (or `/registro impegni [nome]`) lists the open commitments in the chat. The old `/detto`, `/accordo`, `/impegno`,
    `/impegni` and `/chiedi` still work when typed, but are no longer suggested.
  - **Persone** (the `Persone` note, one `## Nome` section each): nickname, role, what they take care of and notes on
    when and how to reach them, as cards with the notes citing them and the cards that depend on them; *＋ Nuova persona*
    adds one, and a click on a person (or choosing them in Ctrl+K) opens the same form filled in to edit them
    (*📄 Apri la nota* shows the note as written). The `Persone` note of the shared notes folder (the company's people,
    common to its projects) is read too: its people show with a «comune» chip, everywhere the project's do (chat context,
    mentor, board), and each change goes to the note the person is written in; a new person goes to the project's note,
    or to the shared one when the project has none. Two more
    fields describe how to work together: **Rapporto** (ottimo, buono, da costruire, delicato, critico: what is needed, not a
    judgement) and **Come comunicare** (what works with them), kept apart in `Persone (privato).md` in the journal
    folder, not in the shared vault (the mentor offers, once, to move the existing ones there with one click). The buddy and Claude use them to suggest how to prepare a
    conversation and to adapt drafts, and never quote them outside the vault; the evening check-out asks how it went
    with whoever you heard today when the relationship needs care. Ask the buddy «con chi parlo dei permessi?» or name someone (also by nickname) and the local model gets
    their cards, to suggest who to contact and when. **👤 Chi…** in a card's panel sets `[chi:: Chicca]` (the person the
    card waits on, or to hear): a chip on the card, and once a day, on weekdays, the mentor lists those cards, waiting
    ones first, with each person's role and notes. **Last contact**: `/sentita Chicca` in the chat (or *✅ Ho sentito…*
    on the page, or the *✅ Sentita* buttons under the mentor's list) writes `- **Sentita:** date` in their section;
    each person shows «sentita 3 giorni fa», a card waiting on someone not heard for 3 days or more gets a ⚠, and
    *Settimana* shows who you heard each day. **Ctrl+K** finds people by name or nickname, with the cards that depend
    on them.
  - On the board, **drag a card** to another column (Da valutare, Da fare, In attesa, Da controllare: written to the vault;
    appunti, closing and refusing stay with /smista, /chiudi, /rifiuta). **🔔 Ricordamelo…** in a card's panel sets
    `[promemoria:: date]` (also «lunedì», «domani», «+3»): that day the chat brings it back. The panel shows the estimate
    against the real duration and cost.
  - In a note or a checklist **Ctrl+F** finds in the page (↑/↓, Esc); Ctrl+Shift+F is the lists filter. A task's side
    panel shows its **🕒 Cronologia** (board steps, PR, notes and checklists, screenshots, journal days, commits with
    its id). In *Salute del vault* a broken link can be fixed with *Crea la nota* or *Collega a «nota simile»*; images in
    `Allegati/` that no note uses any more are listed there too.
- **💡 Nuove idee** (project window side bar, Ctrl+I): describe what you would like to add; Claude (one-off
  `claude -p` in the vault) or the local model proposes 3/5/8 ideas, given the Scheda, Stato attuale and the items
  already planned, done or rejected. Each comes with a tick box (all ticked): *Aggiungi le scelte* writes only the
  ticked ones into To-do Appunti as `- <date> · 💡 idea`; *Togli queste idee* takes them back, *Smista ora* sends
  `/smista`.

  **Tags**: each item can have one, written in the note as `[tag:: bug]` (separate from the project's `[tipo:: …]`
  categories). It shows as a coloured label next to the ID; pick it in the side panel (ticket, feature, bug, analisi,
  miglioria, refactoring, documentazione, supporto, or any other name) and filter the board by tag from the bar above
  the columns.

  Cards show ID, date, title, the "—" remark and chips for Dataview fields (`priorita`, `stima`, `consiglio`,
  `tipo`, `fino`/`rivedere` dates, red when past), 🔁 reworks, PR and cost. Click one for the side panel: details,
  **Claude skill buttons** for its step — 🛠 `/lavora`, 🧭 `/guidami`, 📄 `/analisi`, 🚫 `/rifiuta` (asks the reason),
  🤔 `/valuta`, ✅ `/chiudi` (asks the PR), 🧪 `/test-manuali`, 🌐 `/verifica-web` — sent to Claude in the chat, *Chiedi in chat*, and
  *Modifica* / *Elimina* of the item's markdown. A skill button only appears when the skill is installed
  (`~/.claude/skills` or the project's `.claude/skills`); the flow's skills ship with Buddy (the template's `Skill/` notes)
  and the missing ones are installed in `~/.claude/skills` at startup, never overwriting one already there. The side bar adds an appunto (Ctrl+N, Enter); 🗂 Smista sends
  `/smista`. Shortcuts: Ctrl+1…9 views, the mouse's **side buttons** (or Alt+← / Alt+→) go back and forward between the pages and notes you opened, **Ctrl+K** finds anything (notes, tasks, pages, saved conversations, chat commands), Ctrl+F search, Esc closes edit → panel → window. It refreshes by itself when
  a note changes; an edit never overwrites a note changed meanwhile (it asks to reload instead).
- **Hide/show**: pet menu → *Nascondi Buddy*; the tray icon (*Mostra/Nascondi Buddy*, or a click), the shortcut and
  notifications bring it back.
- **Projects**: pet menu → *Progetto* (or the name at the top of the project window) lists your projects; *Nuovo
  progetto…* asks name, vault and repository (conventions copied from the current one, flow notes detected) and
  restarts Buddy on it. Switching always saves the project you leave first. *Impostazioni → Progetti* also duplicates,
  renames and deletes.
- **Claude usage**: `/uso` in the chat, the header of the chat and *Andamento → Costi* show today's cost
  (with a Pro/Max plan it is the equivalent API price) and the plan limits Claude Code reports (5-hour and weekly
  windows, reset time). The per-turn cost in the chat is now the turn's own (the CLI reports a running total).
  `/uso` also splits the month by feature (/lavora, chat, mentore, trascrizioni, idee…): the one-shot calls (`claude -p`)
  are counted too, in today's total and in the daily budget.
- **Accents on Linux** with a US International keyboard: Buddy composes the dead keys itself (' + e = é, ` + a = à,
  ' + space = '), since X11 apps under Wayland do not reach IBus.
- **Images and files in the chat**: paste a screenshot with Ctrl+V in the input (text pastes as usual), drag images
  or files onto the chat or the pet, or use 📎. Several can be attached to one message; thumbnails show in the
  attachment and in the sent message (click to open). Only Claude sees images: the local model does not.
- Type and press Enter (Shift+Enter for a new line).
- ⛶ in the bubble title (or F11, or a double click on the title): full screen on the pet's monitor, with wider
  messages for long answers; again to go back next to the pet.

| Command | Effect |
|---|---|
| `/c [text]` | Switch to Claude (and send the text) |
| `/l [text]` | Switch back to the local model |
| `/stop` | Interrupt Claude's current answer |
| `/nuova` | Close the Claude conversation and start a new one |
| `/sentita nome` | Note that you talked to that person today (Persone); without a name, who you have not heard for longest |
| `/prepara persona [argomento]` | How to set up a conversation with that person (goal, order, what to bring, what to avoid) and a draft of the first message, from their card, the last episodes and the cards waiting on them |
| `/decidi domanda` | Claude reasons on a choice (options, criteria, risks, what is reversible) with the project's decisions, risks and open choices; what it proposes to record comes back as buttons |
| `/punto` | The Friday ritual: health, risks, choices, colleagues, workload, then next week's 3 priorities (saved in Priorità.md) |
| `/escalation problema` | A calm draft for whoever can unblock it: impact, options, what is needed, by when (never sent) |
| `/retro-gestione` | The quarter's management retro: decision outcomes, risks, delegations, your patterns and one habit to train |
| `/premortem piano` | Imagine the plan failed six months from now and find why: the risks found are saved with a click |
| `/episodio testo` | Tell what happened with a colleague: saved in Episodi.md, and the people's cards updated (important events) or changes proposed |
| `/aiuto` | Command list |

Local answers end with **Fonti**: links to the vault notes (open in Obsidian) and guideline sections they were
built from. **Chiedi a Claude ↗** under a local answer sends the same question (and attachment) to Claude.

The pet is green when talking to the local model and purple with Claude. States: idle, thinking (local model),
working (Claude), alert (permission request), error.

## Developer assistant

| Feature | How |
|---|---|
| Current task | Read from the git branch name of the repo (e.g. `NUSR-2367-…`); shown in the pet tooltip and the bubble, and used as context when a question names no task. |
| Task buttons | `Assistente → Pulsanti del task` templates (`/lavora {id}`…) shown in the bubble, sent to Claude. |
| Instant commands | `/riprendi [ID]` (where you left off, with buttons for the task's card, the changes by area and today's notes; with an ID, that task's card), `/cerca parole` — no model, answered from the vault and git in milliseconds. Links open the note in Obsidian. `/stato`, `/oggi` and `/modifiche` still work when typed. |
| Drafts | `/commit`, `/pr` — Claude gets the diff (and the PR template) and returns text to copy; it is told not to commit or run git. |
| Guidelines | Questions are also matched (keyword search weighted by rarity) against `Repo.KnowledgePaths` (e.g. `docs/guidelines`, `AGENTS.md`). |
| Attachments | Global shortcut (default Ctrl+Alt+B) opens the chat with the clipboard (text, image or files) attached; files, text or images can also be dropped on the pet. Images go only to Claude. |
| Notifications | When a Claude answer takes longer than `NotifyAfterSeconds` and the bubble is not focused, a desktop notification appears (tray icon); clicking it opens the chat. |
| Walking | When idle and the chat is closed, the pet strolls left/right along its screen row (`Personaggio` tab: on/off, speed, pause). Custom art: `walk.png`. |
| Project image | Right click on the buddy at the top of the project window's side bar (or the project menu) → *Immagine del progetto…*: the project's logo (png, jpg, ico…) takes the buddy's place there and as the window's icon. It is copied into Buddy's data folder (`project-icons/`) and saved with the project; *Torna al buddy* puts the buddy back. |
| Project presets | Right click → Progetto: switch between saved project setups (vault, repo, Claude folders, docs, groups, conventions, task buttons, shared notes folder) or save the current one. Also in `Impostazioni → Progetti`. Several projects of one company can live in one vault: one subfolder each (`Shard/GestioPro`, `Shard/SupportTool`) and a shared notes folder (`Shard/Comune`: people, glossary, company decisions) set on each of them. Claude in chat can read that folder and gets the company's decisions in its session summary; the Glossario and Decisioni pages show the shared ones with a «comune» chip, a new term or decision (and one proposed by the conversation memory) can be saved *for the whole company*, and cleaning a call uses the company's glossary too. The Obiettivi page shows the company's goals first (the shared folder's `Obiettivi` note, or the latest `Obiettivi 2027`; its `## Obiettivi` section, as a list or a table with Obiettivo, Chi, Traguardi), each with its progress on the tasks of all the company's projects that name it with `[obiettivo:: Nome]`. A call can be the company's (*Vale per → Tutta l'azienda* in *＋ Nuova trascrizione*): it is kept in the shared folder's `Trascrizioni/`, shown with a «comune» chip, its new terms go to the shared glossary and the people met there to the shared Persone, and its actions are commitments of every company project. The 🏢 Azienda tab of Obiettivi (shown for a project with shared notes) sums the company up: its projects with their open tasks, which of its goals are at risk (a click opens the Obiettivi tab with the details), the commitments still open in any project and its latest calls (a click opens them in Conversazioni), its people and decisions. A project's decision, term or person goes to the company's notes with *↗ Sposta in comune* on its card. The mentor's morning greeting and evening draft recall your commitments late or due by tomorrow in any company project, and on Mondays the company's goals no project has open tasks for. A goal's date is read from how it is written ("entro il 15/01/2027", "entro fine marzo 2027", "nel 2027"): its card says *a rischio* when the date is within 45 days and less than three quarters of its tasks are closed (or within 90 days with no task), *scaduto* past it; the mentor recalls those too. The company goals' progress is saved week by week in Buddy's data folder (`goal-history.json`, not in the vault), so a card shows *+15% in 4 settimane* or *fermo da 3 settimane*. On the Azienda page a click on another project opens it, and *🧠 Prepara la riunione* has Claude write the agenda of the company's meeting. Ctrl+K also finds the tasks of the company's other projects: opening one switches to its project and selects it. |

## How it works

- `Buddy.Core` — vault index (`Vault/`), deterministic context builder (`Context/`), Ollama client (`Llm/`),
  Claude Code bridge (`Claude/`), chat thread and routing (`Chat/Conversation.cs`).
- Claude runs as `claude -p --input-format stream-json --output-format stream-json --permission-prompt-tool stdio`:
  one long-lived process per conversation; permission prompts arrive as `can_use_tool` control requests and are
  answered with a `control_response`. The session id is kept so the conversation resumes with `--resume`.
- `Buddy.App` — Avalonia: `Pet/` (sprite drawn from character grids in `PetSprites.cs`), `Chat/` (bubble),
  `Settings/`, `Platform/` (per-OS services), `Theme.axaml` (colours and styles shared by every window).
- **The local brain.** A plain message is routed in three steps: fixed rules (`Llm/RouteShortcuts.cs`: "segnami…",
  "a che punto è T-12", code or a stack trace → Claude) decide at once; then the message is compared by meaning with
  example messages and with the user's corrections (`Llm/RouteMemory.cs`, `<data>/routes.jsonl`: "Non era questo",
  "Prova tu", "No, mandalo a Claude"), in milliseconds; only unclear messages wait for the local model, whose prompt
  shows the latest corrections. The answer carries a badge (⚡ /stato, 🏠 note locali, ✨ per Claude) whose tooltip
  says what decided. Small jobs ask Ollama for a JSON Schema (structured outputs); every request uses the same
  `num_ctx` (`Ollama.ContextTokens`), and longer texts are cut by the buddy (oldest history first, long attachments
  condensed in pieces) instead of silently by Ollama. The search (`Context/SemanticIndex.cs`) fuses words and meaning,
  keeps at most two pieces per note and drops near-copies; a short follow-up ("e chi l'ha deciso?") is also searched
  with the question before it. After a local answer, ids, dates and file names it cites that are not in the notes it
  was given are listed under it (`Context/Grounding.cs`). The sources show as chips: ✕ on one votes only that note
  down. `BrainTests` measures recall@3 on a small fixed vault.
- **Backup.** `Impostazioni → Esporta backup…` (bottom left) saves a zip with the data folder (settings, saved
  conversations, chat history, mentor state, router corrections, votes, drafts) under `dati/` and the mentor's journal
  under `diario/`. The Jira and Azure DevOps tokens, the Whisper models, the search cache and the logs are left out;
  the project vaults stay in their Obsidian folders. With a **password** the backup is a `.buddybackup` file
  (AES-GCM, key from the password with PBKDF2): the journal and the notes about colleagues travel in it, so this is
  the one to take off the PC; a lost password cannot be recovered. **Ripristina…** (next to it) takes a zip or a
  `.buddybackup`, restarts the buddy and puts the files back before anything reads them; the data it replaces stays in
  `<data>/prima-del-ripristino-<date>.zip`. By hand: close Buddy, copy `dati/` back into `<data>` (and the journal into
  its folder), start it again (the steps are also in `LEGGIMI.txt`).
- **Accessibility.** Buttons made of an icon or an emoji are named for screen readers (their tooltip, or their text
  without the emoji). `Impostazioni → Aspetto` has an **Alto contrasto** theme (white on black, every text above 7:1).
- **Theme.** `Impostazioni → Aspetto → Segui il tema del sistema` switches every open window to the chosen dark
  theme while the desktop is dark, and back.

## Logs

`<data>/logs/buddy-<date>.log` (kept 14 days; tray icon → **Apri i log**): start-up, Claude turns and
errors, `claude -p` calls of the mentor, Ollama failures, when the mentor goes quiet. Unexpected UI errors are logged
and shown in the chat instead of closing the app.

## Development

```bash
dotnet build Buddy.sln
dotnet test Buddy.sln            # ClaudeProcessTests needs node on PATH (fake CLI)
dotnet run --project src/Buddy.App
dotnet run --project src/Buddy.App -- --snapshot <folder>   # renders sprites, chat, settings and wizard to PNG
```

The target framework follows the OS that builds it: `net10.0-windows` on Windows (adds WinForms for the tray icon),
`net10.0` elsewhere. `dotnet build src/Buddy.App -p:BuddyWindows=true` compiles the Windows flavour from Linux, as a
check (it does not run there).

**Use an installed copy while you develop.** A Buddy started from `bin/Debug` holds its files there, so `dotnet build`
and the UI tests fail while it runs. Install it instead (close the running one first):

```bash
pwsh scripts/install.ps1     # Windows: publishes to %LOCALAPPDATA%\Buddy\app and starts it
bash scripts/install.sh      # Linux: ~/.local/share/Buddy/app
```

The copy remembers its sources (`buddy-source.txt`): build as usual, the buddy announces the newer build and
`/aggiorna` publishes it over the installed copy and restarts. Settings, logs and conversations are unchanged (they
live in the user's settings folder), and *Avvia con Windows* follows the installed copy.

**Releases.** Pushing a tag `v*` (e.g. `git tag v1.0.0 && git push origin v1.0.0`) runs
`.github/workflows/release.yml`: tests, then self-contained builds for `win-x64` and `linux-x64` attached to a GitHub
release as zips, a **Windows installer** (`packaging/windows/buddy.iss`, Inno Setup, per-user: no administrator rights,
`%LOCALAPPDATA%\Programs\Buddy`) and a **Linux AppImage** (`packaging/linux/appimage.sh`). With the secrets
`WINDOWS_CERT_PFX` (the certificate, base64) and `WINDOWS_CERT_PASSWORD` the exe and the installer are signed. A copy
installed from a release asks GitHub once a day whether a newer one is out and says so in the chat, once per version
(Impostazioni → *Avvisami quando esce una versione nuova*); copies built from the sources use `/aggiorna` instead.

**CI.** `.github/workflows/ci.yml` builds and runs every test on Windows and Linux for each push to `master` and each
pull request. Line endings are LF everywhere (`.gitattributes`, `.cmd` files excepted), so tests on multi-line text do
not depend on `core.autocrlf`.

**Verificare i prompt.** `tests/Buddy.Evals` ha dei casi di prova per i prompt (`Cases/<area>/<nome>.json`: dati
inventati, il prompt da usare e i controlli sulla risposta, letta con i parser dell'app). Si lanciano quando si cambia un
prompt o un modello:

```bash
dotnet run --project tests/Buddy.Evals -- --dry-run            # controlla i casi e scrive i prompt, senza modelli (anche in CI)
dotnet run --project tests/Buddy.Evals                         # ogni caso al suo modello (Claude haiku o il modello Ollama configurato)
dotnet run --project tests/Buddy.Evals -- --filter people/ --model sonnet   # solo alcuni casi, con un altro modello
```

Prima di un rilascio, o dopo aver cambiato un prompt, `pwsh scripts/evals.ps1` (Linux: `sh scripts/evals.sh`) controlla
che Ollama risponda ed esegue solo i casi del modello locale (`--local-only`, gratis); `-All` / `EVALS_ALL=1` anche quelli
per Claude.

Prompt, risposte e la tabella dei risultati finiscono in `tests/Buddy.Evals/results/<data-ora>/` (ignorata da git): due
esecuzioni si confrontano file per file, e alla fine si legge cosa è cambiato rispetto al giro prima (un caso passato da
OK a FALLITO è un prompt peggiorato). Esce con 1 se un caso non è valido o fallisce. Di norma usa i prompt dell'app;
`--user-prompts` usa anche le copie personali in `<data>/prompts`.

In GitHub il workflow **Evals** (`.github/workflows/evals.yml`) li esegue con i modelli veri ogni lunedì e a mano
(*Run workflow*, con un filtro facoltativo): installa Claude Code e Ollama sul runner e allega le risposte. Serve il secret
`ANTHROPIC_API_KEY` del repository.

**Changing the look.** Colours, fonts and form styles are in `src/Buddy.App/Theme.axaml`; each window has its
`.axaml`. With the *Avalonia for VS Code* extension (or JetBrains Rider) the `.axaml` files have a live preview,
filled with sample messages from `DesignData.cs`; build the project once first. The pet's look needs no code: see
*Custom pixel art* above.
