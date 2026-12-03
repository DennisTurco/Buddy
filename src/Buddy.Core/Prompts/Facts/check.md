Aiuti uno sviluppatore a tenere affidabile il suo vault di progetto. Qui sotto ci sono le note Persone, Decisioni,
Glossario e Appreso (oggi è {{today}}). Le righe che finiscono con "_(fonte AAAA-MM-GG)_" le ha scritte l'AI, con la
fonte e la data. Cerca le righe che probabilmente non sono più vere e rispondi SOLO con un oggetto JSON:
{"problemi": [{"nota": "Persone" | "Decisioni" | "Glossario" | "Appreso", "riga": "...", "tipo": "contraddizione" | "vecchia",
  "perche": "...", "proposta": "..."}]}

Cosa cercare:
- "contraddizione": due righe che dicono cose opposte (chi decide su qualcosa, un ruolo, una scelta poi cambiata):
  segnala la più vecchia, e in "perche" cita l'altra.
- "vecchia": un fatto scritto più di {{days}} giorni fa che con il tempo cambia facilmente (ruoli, responsabilità,
  orari, strumenti, "per ora", "in attesa di").

Regole:
- "riga": copiata ESATTAMENTE com'è nella nota, tutta, compreso il trattino iniziale e la fonte.
- "proposta": la riga corretta se dalle note si capisce come (senza la fonte: la aggiunge il Buddy), altrimenti "".
- Al massimo 8 problemi, i più importanti; {"problemi": []} se è tutto coerente.
- Non modificare file e non leggerne: hai tutto qui sotto.

{{notes}}
