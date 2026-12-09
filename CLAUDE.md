# Buddy — note per Claude

Desk companion pixel-art (Windows + Linux, Avalonia, .NET 10) e mentore. Chat con due modelli: locale (Ollama,
grounding sulle note di un vault Obsidian) e Claude (Claude Code CLI). Panoramica utente: `README.md`.

## Struttura

- `src/Buddy.Core` — logica senza UI, testabile.
  - `Chat/` conversazione (`Conversation.cs` invio/instradamento, `Conversation.LocalAi.cs` router e riassunti), comandi, allegati (`Attachment.cs`).
  - `Claude/` sessione CLI (`ClaudeSession.cs`), one-shot `claude -p` (`ClaudeOneShot.cs`), system prompt aggiuntivo (`Behaviors.cs`).
  - `Llm/` modello locale (`LocalAi.cs`: router, condense, titoli; `LocalAssistant.cs`: risposte con contesto).
  - `Context/` contesto per il modello locale (`ContextBuilder.cs`, ricerca per parole e per significato).
  - `Vault/` lettura/scrittura delle note (`VaultIndex`, `VaultWriter`, `Memory.cs` = memoria delle conversazioni (Decisioni, Contesto, Glossario, Appreso, idee negli appunti) e riassunto dato a Claude a inizio sessione, `Said.cs` = Registro, `AiChanges` = undo).
  - `Mentor/` check-in, pillole, ripasso, retro, memoria delle conversazioni (`MentorService.Memory.cs`).
  - `Prompts/**.md` testi dei prompt, risorse embedded, letti con `PromptLibrary.Render("Area/nome", ("chiave", valore))`; `{{chiave}}` nel testo.
  - `FlowTemplate/**.md` modello del vault di progetto (note del flusso e skill).
- `src/Buddy.App` — UI Avalonia; ciò che cambia per sistema operativo sta in `Platform/`.
- `tests/Buddy.Core.Tests` (NUnit), `tests/Buddy.App.Tests` (UI headless), `tests/Buddy.Evals` (casi dei prompt).

## Comandi

```bash
dotnet build Buddy.sln
dotnet test tests/Buddy.Core.Tests
dotnet run --project tests/Buddy.Evals -- --dry-run
```

## Convenzioni

- Codice, nomi e commenti `///` in inglese; testi mostrati all'utente e prompt in italiano.
- Commenti `<summary>` brevi che dicono il perché e il comportamento, non il come.
- Un prompt nuovo va in `Prompts/<Area>/<nome>.md`, mai come stringa nel codice; l'utente può sovrascriverlo in `<data>/prompts`.
- Niente scritto nel vault senza un clic dell'utente: le proposte (es. `/ricorda`) passano da pulsanti, le scritture da `AiChanges.Write` (annullabili).
- Impostazioni in `BuddySettings.cs` (default lì) e modificabili da `Settings/SettingsWindow`.
- Su Linux/X11 i drop-down dei pulsanti usano `ContextMenu`, non `MenuFlyout`.
- Non fare commit finché l'utente non ha provato le modifiche.
