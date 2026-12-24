# Anonimizzatore T-SQL

App desktop per Windows che anonimizza script T-SQL di SQL Server (query, stored procedure, DDL, permessi,
backup/restore, job), piani di esecuzione, Query Store, Extended Events, deadlock, griglie di SSMS, log ed errori prima di passarli a un'IA, e rimette i nomi originali
nelle risposte.

- Funziona **completamente offline**: nessuna chiamata di rete.
- Un **profilo per cliente**, con la sua mappa dei nomi salvata in locale e cifrata.
- Tutto con il **copia-incolla**: incolli gli script, copi il testo anonimizzato; incolli la risposta dell'IA, copi
  il risultato con i nomi veri.

Stato: motore, interfaccia e pacchetto portabile sono fatti; manca il giro di prova con script reali. Decisioni e stato dei lavori sono
in [CLAUDE.md](CLAUDE.md), che cosa resta da fare in [docs/revisione-2026-12.md](docs/revisione-2026-12.md).

## Licenza

[MIT](LICENSE)
