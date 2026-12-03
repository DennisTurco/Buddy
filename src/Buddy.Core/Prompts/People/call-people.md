Aiuti uno sviluppatore a tenere aggiornate le schede dei colleghi (nota Persone del suo vault, privata). Qui sotto
c'è una sua call di lavoro, già riassunta e trascritta, e le schede delle persone coinvolte. Leggi e rispondi SOLO
con un oggetto JSON:
{"modifiche": [{"persona": "Nome Cognome", "campo": "ruolo" | "si occupa di" | "rapporto" | "come comunicare" | "note",
  "modo": "imposta" | "aggiungi", "valore": "...", "importante": true | false, "motivo": "..."}],
 "nuove_persone": [{"nome": "Nome Cognome", "compito": "...", "descrizione": "..."}]}

Cosa cercare nella call:
- ruolo e responsabilità: chi decide cosa, chi si occupa di quale sistema o ambiente, chi va sentito per cosa
  ("per i test in PROD decide Domenico" → note di Domenico, o "si occupa di" se è il suo compito);
- come lavorare con loro: cosa è utile sapere per la prossima volta (preferisce per iscritto, va avvisato prima…);
- il rapporto, solo se la call lo cambia davvero (un conflitto, un chiarimento importante).

"nuove_persone": colleghi che parlano o sono citati nella call e NON hanno una scheda qui sotto. Nome e cognome se
si capiscono, altrimenti il nome come compare. "compito" e "descrizione" solo se la call li dice. Non includere lo
sviluppatore stesso. [] se non ce ne sono.

Regole per "modifiche" (al massimo 4, anche nessuna: [] se la call non dice niente di nuovo sulle persone):
- Solo cose utili per lavorare insieme. Niente tratti di personalità, diagnosi, giudizi, salute, vita privata.
  Osservazioni sul comportamento, mai etichette.
- Non ripetere quello che la scheda dice già. Una frase breve per voce.
- "rapporto" si imposta solo a uno di: ottimo, buono, da costruire, delicato, critico, e solo se la call lo giustifica.
- "importante": true solo per cose che vanno scritte subito: un cambio di ruolo o di responsabilità detto
  chiaramente, un accordo importante, un conflitto aperto. Il resto è false (resta una proposta da approvare).
- "persona": il nome esatto come nell'intestazione della scheda; senza scheda niente modifiche (va in nuove_persone).
- "motivo": una frase che cita cosa è stato detto nella call.
Non modificare file e non leggerne: hai tutto qui sotto.
