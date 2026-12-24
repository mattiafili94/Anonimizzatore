# Revisione del codice — 24/12/2026

Rilettura di tutto il codice con Opus 5.6, prove con oltre 100 script inventati fatti apposta per far uscire nomi e password, controllo
dell'interfaccia nei tre temi. Questo documento dice che cosa si è trovato e che cosa resta da fare, in ordine di importanza.

## Giudizio in breve

La struttura è solida: motore separato dall'interfaccia, sostituzione sui token (la formattazione non cambia), nomi stabili. Regge anche sui
tempi: 8.000 righe si anonimizzano in circa un secondo e mezzo, quindi non c'era nulla da velocizzare.

Il punto debole era un altro: **quello che l'app non riconosceva restava in chiaro senza dirlo**. Su 95 istruzioni di prova, 63 lasciavano
uscire almeno un nome o una password e quasi sempre il controllo finale diceva "tutto in ordine". Ora queste fughe sono chiuse, tranne
due casi voluti (vedi "Limiti"), e un nome che l'app non sa classificare produce sempre un avviso.

## Corretto in questa revisione

| Problema | Esempio | Ora |
|---|---|---|
| Nomi scritti solo in una stringa | `OBJECT_ID('dbo.Ordini')`, `sp_rename`, `WHERE name = 'Vendite'` | anonimizzati |
| Oggetti meno comuni | certificati, filegroup, partizioni, sequenze, tipi, sessioni di eventi | `obj_001` |
| Password | `OPENROWSET`, `net use`, `sp_setapprole`, `PWDCOMPARE`, `Invoke-Sqlcmd -Password` | `<password>` |
| Password dopo un finto commento | `SELECT '/* x'` seguito da `:setvar Password ...` | `<password>` |
| Script con errori di sintassi | `sp_addlogin 'mario', '...'`, `SECRET = '...'` | `<password>` |
| Commenti nel SQL dinamico | `/* l'ordine */` tornava con un apice solo e rompeva lo script | torna identico |
| Avviso "l'IA ha tolto N commenti" | contava i commenti di tutti gli script passati | solo quelli dell'ultimo testo |
| Errori imprevisti | l'app si chiudeva e si perdevano gli script negli editor | messaggio, l'app resta aperta |
| Libreria con vulnerabilità nota | pacchetti Microsoft 10.0.14 | 10.0.16 |

## Che cosa manca

1. **Prova con script reali (tappa 14).** È la cosa più importante: gli esempi inventati trovano solo i problemi a cui si pensa. Gli script vanno
   in `prove-locali/` sul PC di Mattia, mai nella repo.
2. **Query di import dello schema su un SQL Server vero.** Finora si è controllato solo che sia T-SQL valido.
3. **Backup dei profili.** I profili sono cifrati con la chiave dell'utente Windows (DPAPI): cambiando PC, o reinstallando Windows, i file non si
   aprono più e le risposte dell'IA non si possono più ripristinare. Serve un'esportazione protetta da password.
4. **Prova del pacchetto su un PC senza .NET e senza WebView2**, prima di darlo ai colleghi.
5. **Test automatici a ogni modifica** (GitHub Actions): oggi i test partono solo a mano.
6. **Test dei componenti dell'interfaccia** (bUnit), ultimo pezzo della tappa 2F.

## Che cosa si può migliorare

- **Script negli editor persi alla chiusura.** Salvarli, cifrati come i profili, eviterebbe di rifare il lavoro.
- **Incollare uno script già anonimizzato** gli dà nomi nuovi (`tbl_001` diventa `tbl_007`): meglio riconoscerlo e avvisare.
- **Percorsi, file, IP ed email** si anonimizzano sempre: la scelta per profilo non c'è.
- **Dati nelle stringhe** (codici fiscali, nomi di persona, importi): fuori dalla v1 per scelta. Alcuni si segnalano (email, CF, IBAN, carte), gli
  altri no.
- **Avvisi**: con script lunghi diventano molti; raggruppare quelli uguali aiuterebbe a vedere quelli importanti.
- **Tasti rapidi globali** per anonimizzare e ripristinare direttamente gli appunti (idea già prevista per dopo).

## Limiti che restano

- Il percorso di un URL (`https://.../nomecontenitore`) resta in chiaro, con un avviso.
- I nomi di indici e statistiche restano in chiaro se non contengono un nome anonimizzato, come deciso per la matrice.
- Un pezzo di nome cercato con `LIKE 'Ord%'` resta in chiaro, con un avviso.
- Un nome con l'apostrofo (`[L'Ordine]`) dentro il SQL dinamico torna con un solo apice: va raddoppiato a mano.
