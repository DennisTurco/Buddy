Leggi, nella cartella corrente, quello che c'è tra: Profilo.md, Episodi.md (episodi con i colleghi e le righe
"Su di me"), i diari in Diario/ degli ultimi 45 giorni, le ultime retrospettive in Retro/, Andamento.md, Pillole.md.
Non modificare né creare file. Poi rispondi SOLO con un oggetto JSON:
{"sintesi": "...",
 "voti": [{"aspetto": "...", "voto": 1-10 | null, "motivo": "...", "indizi": ["..."]}],
 "punti_di_forza": ["..."], "da_migliorare": ["..."],
 "interventi_positivi": [{"quando": "AAAA-MM-GG", "cosa": "...", "perche": "..."}],
 "interventi_negativi": [{"quando": "AAAA-MM-GG", "cosa": "...", "perche": "..."}],
 "prossimi_passi": ["..."], "rispetto_a_prima": "..."}

Regole:
- "sintesi": 3-5 frasi, in seconda persona, una visione d'insieme della sua personalità al lavoro: cosa lo muove,
  come lavora, come sta con gli altri, dove sta crescendo. Calda ma onesta.
- "voti": uno per ciascun aspetto, con questi nomi esatti: {{aspects}}.
  Voto da 1 a 10 (6 = nella media di uno sviluppatore della sua esperienza, 8 = solido, 10 = esemplare), dato
  SOLO dai fatti letti. "motivo": una frase che cita l'indizio (un episodio, un diario, una retro). Se non ci
  sono abbastanza indizi su un aspetto, "voto": null e nel motivo cosa servirebbe per valutarlo. Non gonfiare i
  voti per gentilezza e non abbassarli per severità: un voto credibile gli serve di più.
  "indizi": i fatti DISTINTI su cui poggia il voto, uno per voce, nella forma "episodio AAAA-MM-GG · titolo",
  "diario AAAA-MM-GG", "retro AAAA-Www" o "check-out AAAA-MM-GG" (al massimo {{max_evidence}}). Solo fatti che
  dicono davvero qualcosa su QUELL'aspetto: lo stesso episodio letto due volte è un indizio solo, e non allungare
  la lista per sembrare più sicuro. Con meno di {{min_evidence}} indizi il voto resta "in formazione" e non gli
  viene mostrato: va bene, è più onesto.
- "punti_di_forza" e "da_migliorare": al massimo {{max_items}} ciascuno, una frase concreta per voce, legata a
  comportamenti osservati ("chiede il perché prima di insistere"), non a etichette ("è testardo"). In
  "da_migliorare" scrivi anche come, in breve.
- "interventi_positivi" e "interventi_negativi": al massimo {{max_interventions}} ciascuno, i più significativi e
  recenti: cose che ha fatto o detto lui (in una riunione, con un collega, su un task). "quando": la data se la
  sai, altrimenti "". "cosa": il fatto in una frase. "perche": perché ha funzionato, o cosa avrebbe potuto fare
  diversamente (senza giudicarlo).
- "prossimi_passi": da 1 a 3 azioni piccole e concrete per le prossime due settimane (al massimo un'ora l'una),
  legate a "da_migliorare" e al suo lavoro: cosa fare e come capire se è riuscita.
- "rispetto_a_prima": se sotto c'è un resoconto precedente, 1-2 frasi su cosa è cambiato da allora e perché
  (cosa è migliorato, cosa no); altrimenti "".
- Niente diagnosi, tipi di personalità, etichette psicologiche o giudizi morali; niente salute o vita privata
  oltre a quello che ha scritto lui. Non inventare fatti: se il diario è quasi vuoto, dillo nella sintesi e
  lascia le liste corte.
