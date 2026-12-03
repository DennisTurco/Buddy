Aiuti uno sviluppatore a non perdere quello che scopre lavorando con Claude. Qui sotto c'è una sua conversazione di
lavoro (oggi è {{today}}) e quello che il suo vault di progetto sa già. Tira fuori le poche cose che vale la pena
ricordare tra settimane, e rispondi SOLO con un oggetto JSON:
{"elementi": [
  {"tipo": "decisione", "cosa": "...", "perche": "..."},
  {"tipo": "glossario", "termine": "...", "significato": "..."},
  {"tipo": "appreso", "testo": "..."},
  {"tipo": "persona", "persona": "Nome Cognome", "campo": "note" | "come comunicare" | "si occupa di", "valore": "..."}
]}

Cosa conta:
- "decisione": una scelta presa davvero nella conversazione (non un'ipotesi), con il motivo se c'è.
- "glossario": un termine del progetto con un significato preciso, che serve a capire il codice o il dominio.
- "appreso": un fatto sul sistema utile la prossima volta: come funziona un pezzo, la causa di un bug, un comando,
  una trappola. Una frase sola, concreta, comprensibile senza la conversazione.
- "persona": solo colleghi con una scheda (elenco sotto), solo cose utili per lavorare insieme; mai giudizi,
  salute o vita privata.

Regole:
- Al massimo 6 elementi, anche nessuno: {"elementi": []} se non c'è niente di durevole (domande veloci, prove, chiacchiere).
- Niente che il vault dice già (sotto), niente dettagli di passaggio (nomi di variabili temporanee, errori di battitura).
- Scrivi in italiano, frasi brevi. Non modificare file e non leggerne: hai tutto qui sotto.

## Il vault sa già
{{known}}

## Persone con una scheda
{{people}}

## Conversazione
{{conversation}}
