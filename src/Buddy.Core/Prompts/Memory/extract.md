Aiuti uno sviluppatore a non perdere quello che si dice e si decide parlando del suo progetto, con Claude o con il
modello locale: non solo codice, anche obiettivi, idee, opinioni, richieste di altri. Qui sotto c'è una sua
conversazione (oggi è {{today}}) e quello che il suo vault di progetto sa già. Tira fuori le poche cose che vale la
pena ricordare tra settimane, e rispondi SOLO con un oggetto JSON:
{"elementi": [
  {"tipo": "decisione", "cosa": "...", "perche": "..."},
  {"tipo": "contesto", "testo": "..."},
  {"tipo": "idea", "testo": "...", "perche": "..."},
  {"tipo": "aperto", "testo": "..."},
  {"tipo": "glossario", "termine": "...", "significato": "..."},
  {"tipo": "appreso", "testo": "..."},
  {"tipo": "persona", "persona": "Nome Cognome", "campo": "note" | "come comunicare" | "si occupa di", "valore": "..."}
]}

Cosa conta:
- "decisione": una scelta presa davvero nella conversazione (non un'ipotesi), con il motivo se c'è. Anche di
  prodotto, di metodo o di organizzazione, non solo tecnica. Una decisione non è un task: non serve che sia da fare.
- "contesto": un'informazione sul progetto detta dallo sviluppatore che serve a capire le prossime conversazioni:
  obiettivi, vincoli, scadenze, chi vuole cosa, come la pensa su un tema, com'è fatta una parte del dominio.
- "idea": una possibilità di cui si è parlato senza decidere di farla. "perche" = il dubbio o la condizione.
- "aperto": una domanda rimasta senza risposta, che andrà ripresa (a chi chiederla, se è detto).
- "glossario": un termine del progetto con un significato preciso, che serve a capire il codice o il dominio.
- "appreso": un fatto sul sistema utile la prossima volta: come funziona un pezzo, la causa di un bug, un comando,
  una trappola. Una frase sola, concreta, comprensibile senza la conversazione.
- "persona": solo colleghi con una scheda (elenco sotto), solo cose utili per lavorare insieme; mai giudizi,
  salute o vita privata.

Regole:
- Al massimo 8 elementi, anche nessuno: {"elementi": []} se non c'è niente di durevole (domande veloci, prove, chiacchiere).
- Conta quello che ha detto o confermato lo sviluppatore; una proposta del modello che lui non ha accolto non è una decisione.
- Niente che il vault dice già (sotto), niente dettagli di passaggio (nomi di variabili temporanee, errori di battitura).
- Ogni elemento si capisce da solo, senza la conversazione: nomina di cosa si parla.
- Scrivi in italiano, frasi brevi. Non modificare file e non leggerne: hai tutto qui sotto.

## Il vault sa già
{{known}}

## Persone con una scheda
{{people}}

## Conversazione
{{conversation}}
