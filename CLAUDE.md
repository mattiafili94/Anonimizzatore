# Anonimizzatore T-SQL — istruzioni per Claude

App desktop Windows, locale e offline, che anonimizza script T-SQL (SQL Server) da passare all'IA e de-anonimizza le risposte.
Proprietario: Mattia (repo pubblica `mattiafili94/Anonimizzatore`, licenza MIT).
Lingua di lavoro: **italiano** (testi dell'app, commenti, messaggi di commit). Mattia è un DBA SQL Server, ma è alle
prime armi con Claude Code: spiegare le cose in modo semplice.

## Stato attuale (24/12/2026)

- Brainstorming concluso: le decisioni sono qui sotto.
- Repo GitHub: https://github.com/mattiafili94/Anonimizzatore. La cartella locale
  `C:\Users\matti\Progetti_Claude\Anonimizzatore` (accanto ad Arco) è collegata a git sul ramo `main`.
- Piano della fase 1 **approvato** il 10/11/2026: [docs/piano-fase-1.md](docs/piano-fase-1.md) (decisioni nella
  sezione 7).
- Si sviluppa in locale sul PC Windows di Mattia (.NET SDK 10.0.403). Test: `dotnet test` dalla cartella principale.
- Il PC non ha sorgenti NuGet globali: le indica il `nuget.config` della repo (nuget.org). Python non è installato.
- **Tappa 1 fatta** (10/11/2026): soluzione `Anonimizzatore.slnx`, `src/Anonimizzatore.Motore` (ScriptDom 180.140.0,
  `LettoreScript`), `tests/Anonimizzatore.Motore.Test` (xUnit, esempi inventati in `Esempi/`), 4 test verdi.
- **Tappa 2 fatta** (10/11/2026): `Mappa/` (`Ruolo`, `CodiceTipo`, `GeneratoreNomi`, `MappaCliente`) e `Profili/`
  (`Profilo`, `ArchivioProfili`, `ProtezioneDpapi`), 63 test verdi. Scelte di dettaglio:
  - ruoli della stessa "famiglia" condividono contatore e nomi: server + linked server (`srv_`), login + utente
    (`usr_`), variabile + parametro;
  - un solo file cifrato per profilo, `{Id}.anonprofile` (profilo + mappa insieme): il nome del cliente non compare
    nel nome del file;
  - i nomi generati saltano i nomi reali già in mappa e i "nomi riservati" (es. dallo schema importato).
- **Tappa 3 fatta** (10/11/2026): `Classificazione/` (`ListeBase`, `Conoscenza`, `PreAnalisi`, `Classificatore`) e
  `Anonimizzazione/AnonimizzatoreScript` (punto d'ingresso: `Anonimizza(script, profilo, mappa)`), 99 test verdi.
  Livello 1 completo: server, database, schema, tabelle, viste, procedure, funzioni, trigger, temporanee, nomi in più
  parti, parentesi, prefissi di colonna (`Ordini.Id`), alias/CTE in chiaro. Scelte di dettaglio:
  - la classe si chiama `AnonimizzatoreScript` (non `Anonimizzatore`: sarebbe uguale al namespace e darebbe ambiguità);
  - script con errori di sintassi: `Testo = null` + avviso, mai testo non anonimizzato (la modalità di riserva è la
    tappa 10);
  - tipi definiti dall'utente (`dbo.CodiceCliente`): dalla revisione del 24/12/2026 si anonimizzano (`obj_001`);
  - i nomi veri presenti negli script sono "riservati" nella mappa: un nome generato non li copia mai;
  - limite noto: la mappa tiene la **prima scrittura** di un nome (`ORDINI` vs `Ordini`): l'andata e ritorno è
    identica solo se il maiuscolo/minuscolo è coerente, altrimenti coincide a meno delle maiuscole.
  - non ancora coperti (tappe successive): colonne/variabili/constraint (4), liste (5), commenti (6), sicurezza (7),
    stringhe e SQL dinamico (8-9). Per ora, per esempio, `PK_Ordini` e il testo dei commenti restano in chiaro.
- **Pezzi sviluppati in parallelo e riuniti in `main`** (10/11/2026, 277 test verdi in tutto). Sono classi autonome,
  **non ancora collegate** a `AnonimizzatoreScript` (si agganciano nelle tappe indicate):
  - `Commenti/GestoreCommenti` (tappa 6): commenti ↔ segnaposto `/* c001 */`, con elenco dei segnaposto persi;
  - `Deanonimizzazione/DeAnonimizzatore` (tappa 12): rimette i nomi nel testo libero dell'IA, con report;
  - `Infrastruttura/AnalizzatoreInfrastruttura` (parte testo della tappa 8): percorsi, IP, host, email, URL, stringhe
    di connessione, con metodo inverso `Ripristina`. Ha aggiunto i ruoli `Cartella`, `File`, `Ip`, `Email` in
    `Ruolo` (famiglie `dir`, `file`, `ip`, `mail`).
  Agganciati tutti e tre: `DeAnonimizzatore` (tappa 4), `GestoreCommenti` (tappa 6), `AnalizzatoreInfrastruttura` (tappa 8).
- **Tappa 4 fatta** (10/11/2026): colonne, variabili, parametri, alias, indici e constraint, 331 test verdi. Novità:
  - tipi ricavati dallo script (`Conoscenza.DichiaraTipo`): CREATE/ALTER TABLE, parametri, DECLARE (dichiarati) e
    CAST/CONVERT (dedotti, valgono solo se manca il dichiarato) → `col_vc20_001`, `@p_vc20_001`, altrimenti `col_x_`;
  - nuovo ruolo `Alias` (famiglia `al_`) per alias di tabella e nomi di CTE; gli alias di **colonna** (`AS Totale`) sono
    `Colonna`, perché poi si usano come colonne (`ORDER BY Totale`);
  - `Blacklist` (per parole: `Acme` coincide con `AcmeOrdini`, `@CodiceAcme`, `acme_srl`; non con `Acmeria`) e
    `Parole.Dividi` (underscore/CamelCase/cifre). La blacklist **non** tocca gli oggetti di sistema;
  - i parametri con nome di procedure di sistema (`@job_name`) e `@@variabili` non si toccano mai;
  - nomi composti di indici/constraint (fase B, dopo che tutti gli oggetti hanno il nome anonimo): si sostituiscono le
    parti pulite (`FK_Righe_Ordini` → `FK_tbl_002_tbl_001`); se una parte è attaccata ad altro (`IXOrdini`,
    `IX_Ordini2`) o c'è una parola in blacklist o la matrice lo chiede → nome intero (`ix_001`, `pk_001`...);
  - `AnonimizzatoreScript` lavora a fasi: A = oggetti/colonne/variabili/alias, B = indici e constraint;
  - le prove di andata e ritorno usano il vero `DeAnonimizzatore` (aggiunto il prefisso `al_`).
  - Scelta: una colonna che ha per caso lo stesso nome di una tabella (`... AS Righe`) resta in chiaro, come tutte le
    colonne.
- **Tappa 5 fatta** (10/11/2026): whitelist, 356 test verdi. `Whitelist` (per nome intero e per parole) e lista base
  `ListeBase.ParoleGeneriche` (sigle tecniche, verbi, preposizioni, nomi generici IT/EN: `Data`, `Id`, `Codice`,
  `Log`, `Storico`, `Get`...; **niente parole di dominio**: ordini, clienti, fatture...). Regole di decisione, in
  quest'ordine (`AnonimizzatoreScript.Liste`): sistema → in chiaro; **blacklist → anonimizzato (vince su tutto)**;
  matrice in chiaro → in chiaro; whitelist → in chiaro; altrimenti anonimizzato. Scelte di dettaglio:
  - un nome resta in chiaro se **tutte** le sue parole sono generiche (`usp_GetData`); basta una parola di dominio
    (`usp_GetOrdini`) per anonimizzarlo; le cifre contano come generiche;
  - una voce del cliente a **una parola** vale come nome intero e come parola generica; una voce di **più parole**
    (`OrdiniAperti`) vale solo come nome intero: le sue parole non diventano generiche;
  - un nome che ha già un nome anonimo in mappa **resta anonimizzato** anche se poi entra in whitelist (nomi stabili);
    si cambia solo con "rigenera nomi" (`MappaCliente.Contiene(ruolo, nome)`);
  - vale per tutti i ruoli, anche con la matrice che anonimizza colonne/indici: `Id`, `Nome` restano in chiaro.
  - Ancora da fare per la blacklist: applicarla alle **stringhe** e ai commenti (tappe 6 e 9).
- **Tappa 6 fatta** (10/11/2026): commenti (livello 5), 368 test verdi. `GestoreCommenti` agganciato:
  - `MappaCliente.Commenti` tiene i testi originali (finiscono nel file cifrato del profilo: `DatiMappa.Commenti`,
    opzionale, i profili vecchi si caricano lo stesso); `Rigenera()` li azzera;
  - `AnonimizzatoreScript` sostituisce i commenti come **ultimo passo** di ogni script; la numerazione prosegue tra
    script diversi e tra una chiamata e l'altra;
  - **lo stesso testo di commento riceve sempre lo stesso segnaposto** (modifica mia a `GestoreCommenti`): rianonimizzare
    lo stesso script non cambia i numeri e la mappa non cresce con i duplicati;
  - `DeAnonimizzatore` ripristina i commenti **dopo** i nomi (un commento che contiene `tbl_001` non viene riscritto) e
    li riporta in `RisultatoDeAnonimizzazione.Commenti` (`Persi`, `Sconosciuti`, `Spostati`);
  - un commento su più righe diventa un segnaposto su una riga: i numeri di riga dello script anonimizzato non
    coincidono più con l'originale (limite noto, da tenere presente se l'IA cita "riga 42");
  - script con errori di sintassi: nessun numero di commento consumato.
  - Non ancora fatto: commenti dentro il SQL dinamico (tappa 9).
- **Tappa 7 fatta** (10/11/2026): sicurezza (livello 2), 402 test verdi. Novità:
  - login, utenti, ruoli (`CREATE/ALTER/DROP LOGIN|USER|ROLE`, ruoli di server e applicativi, `ALTER ROLE ... ADD
    MEMBER`, `WITH NAME/DEFAULT_SCHEMA/DEFAULT_DATABASE`), `GRANT/DENY/REVOKE` (principali, `AS`, oggetto, schema,
    database, colonne), `ALTER AUTHORIZATION`, `CREATE SCHEMA ... AUTHORIZATION`;
  - `DOMINIO\utente` si spezza: `[ACMEDOM\mario]` → `[dom_01\usr_001]` (il dominio segue la matrice `Dominio`, la blacklist
    vince; l'utente è `usr_` come i login/utenti con lo stesso nome). `utente@dominio.com` → un solo `usr_`;
  - restano in chiaro login/utenti/ruoli di sistema (`sa`, `public`, `dbo`, `guest`, `db_*`, ruoli fissi di server,
    `##MS_...##`) e gli account `NT AUTHORITY\`, `NT SERVICE\`, `BUILTIN\` (`ListeBase.PrincipaleDiSistema`);
  - nome che può essere utente o ruolo (`GRANT ... TO nome`): è `rol_` se è un ruolo dichiarato negli script o già nella
    mappa (`Conoscenza.RuoloPrincipale`), altrimenti `usr_`. Un `GRANT` su un nome mai visto che dà `EXECUTE` è una
    procedura (`usp_`), non una tabella;
  - **password, hash di password e SID vengono sempre cancellati** e non passano mai dalla mappa (nemmeno se il profilo
    lascia tutto in chiaro): `'<password>'` (o `N'<password>'`), `0x00` per un hash, `0x0000…` (16 byte) per un SID.
    Coperti: `CREATE/ALTER LOGIN`, `CREATE USER ... WITH PASSWORD`, ruoli applicativi, chiave master, certificati, chiavi
    simmetriche, `CREATE CREDENTIAL ... SECRET`, le `sp_` di sicurezza (`sp_addlogin`, `sp_password`,
    `sp_change_users_login`, `sp_addlinkedsrvlogin`...). I segreti **non tornano** nel ripristino: l'IA vede il segnaposto;
  - nomi dentro stringhe: `EXECUTE AS USER|LOGIN = '...'`, `WITH EXECUTE AS '...'`, `SETUSER`, `IDENTITY` delle
    credenziali e gli argomenti delle `sp_` di sicurezza (`sp_addrolemember`, `sp_adduser`, ...: tabella in
    `ProcedureSicurezza`), anche con parametri con nome. Il prefisso `N` e gli apici raddoppiati si conservano
    (`NomeTrovato.DaStringa`);
  - **`LettoreScript` non solleva più eccezioni**: il parser di Microsoft va in errore interno (NullReference) su certe
    combinazioni (per esempio `CREATE SCHEMA ... AUTHORIZATION` seguito da altri statement senza `GO`); ora lo script
    risulta "con errori" e non viene restituito.
  - Non ancora coperti: nomi di certificati/chiavi/credenziali, proprietario di certificati, job di SQL Agent
    (`sp_add_job @owner_login_name`), `datasrc`/`provstr` di `sp_addlinkedserver` (tappa 9).
- **Tappa 8 fatta** (10/11/2026): infrastruttura (livello 3), 424 test verdi. Novità:
  - **fase C** di `AnonimizzatoreScript`: ogni letterale stringa non già trattato come nome/segreto passa da
    `AnalizzatoreInfrastruttura` (percorsi UNC/locali, IP, host, email, URL, stringhe di connessione). Dopo le fasi A e B,
    così `Vendite.bak` diventa `db_01.bak` se `Vendite` è già `db_01`; altrimenti `file_NNN`. Avvisi con il numero di riga;
  - nomi di **database** in `BACKUP/RESTORE DATABASE`, `ALTER DATABASE` (anche `MODIFY NAME`), `DROP DATABASE`,
    `DBCC CHECKDB/CHECKALLOC/CHECKCATALOG/CHECKFILEGROUP/SHRINKDATABASE/UPDATEUSAGE` (con o senza apici): prima restavano
    in chiaro. Nomi **logici di file** (`RESTORE ... MOVE`, `CREATE DATABASE ... NAME =`, `DBCC SHRINKFILE`) e dispositivi di
    backup → `Ruolo.File` (`file_001`);
  - `sp_addlinkedserver`: `@datasrc`/`@location` sono un server (`AnonimizzaServer`: stesso risultato di una stringa di
    connessione, `SRVSQL02\ISTANZA1` → `srv_02\srv_03` ovunque), `@catalog` un database, `@provstr` va al passo stringhe;
  - **credenziali nelle stringhe di connessione** (modifica a `AnalizzatoreInfrastruttura`, prima le lasciava e avvisava):
    `Password=`/`Pwd=` → `<password>` (mai in mappa), `User ID=`/`UID=` → `usr_NNN` (`DOM\x` → `dom_NN\usr_NN`; `sa` e
    account di sistema restano);
  - **ripristino per contesto** (`RipristinaNeiContesti`, usato dal `DeAnonimizzatore` per primo, poi nomi, poi commenti):
    `dir_`, `file_`, `ip_`, `mail_` si ripristinano ovunque; `srv_`, `db_`, `dom_` solo dentro percorsi, URL, stringhe di
    connessione e host (`srv_01.dom_01.local`), altrimenti nel codice ci pensa il ripristino dei nomi, che aggiunge le
    parentesi quadre (`[SRV-REMOTO].[Vendite-Nuove]`). Il riconoscimento degli host anonimi accetta dopo il primo pezzo solo
    `dom_NN` o un suffisso noto (`local`, `com`...), così non scambia `srv_01.db_01.dbo` per un host;
  - non più eseguiti (non provabili con il parser 170): le opzioni `PASSWORD`/`MEDIAPASSWORD` di `BACKUP`/`RESTORE`. Uno
    script che le usa dà errore di sintassi e non viene restituito.
  - **Limiti noti**: i testi liberi nelle stringhe (`BACKUP ... NAME = N'Vendite full'`, il percorso di un URL
    `/report/vendite`, messaggi di `PRINT/RAISERROR`) restano in chiaro (livello 4, v1 fuori; li segnalerà l'anti-fuga della
    tappa 13); le voci della matrice per `Cartella`/`File`/`Ip`/`Email` non sono ancora rispettate (l'analizzatore
    anonimizza sempre); la blacklist non entra ancora nelle stringhe.
- **Tappa 9 fatta** (10/11/2026): SQL dinamico e job di SQL Agent, 445 test verdi. `AnonimizzatoreScript` ora lavora su
  **unità** (`Unita`): uno script, oppure una stringa che contiene T-SQL (`SqlDinamico.TrovaFigli`). Novità:
  - **ricorsione**: una stringa la cui prima parola è un inizio di istruzione e che ScriptDom legge senza errori (con gli apici
    raddoppiati tolti) è una unità figlia, trattata come uno script a sé con la stessa mappa (nomi, tipi, commenti,
    stringhe); fino a 8 livelli. Alla fine torna nella stringa della madre con gli apici raddoppiati. Funziona per
    `EXEC('...')`, `sp_executesql`, stringhe in variabili, `@command` di `sp_add_jobstep`;
  - `sp_executesql`: la dichiarazione dei parametri (`N'@c varchar(20), @n int OUTPUT'`) è una unità (letta dentro un
    `CREATE PROCEDURE sys.__anonimizzatore__ ... AS SELECT 1` aggiunto e poi tolto), e gli argomenti (`@c = ...`) sono
    variabili del cliente: stessi nomi nella stringa, nella dichiarazione e negli argomenti (solo `@stmt`/`@params` sono di
    sistema);
  - una stringa riconosciuta come nome o segreto (`EXECUTE AS USER = 'Select Mario'`) non è SQL: l'unità figlia è scartata;
  - **SQL a pezzi o con errori** (la stringa inizia come SQL ma non è valida: `' FROM '`, `N'SELECT * FROM ' + @t`):
    sostituzione per dizionario dei nomi già in mappa (`SqlDinamico.Dizionario`: parole intere, anche tra `[ ]`, mai una
    variabile al posto di un oggetto) + avviso con la riga. Una stringa che è **solo un nome di oggetto**
    (`OBJECT_ID(N'dbo.Ordini')`, `@tabella = N'Ordini'`, `COL_LENGTH('dbo.Ordini','Col')`) si sostituisce per dizionario
    senza avviso;
  - **job**: `sp_add_job`, `sp_update_job`, `sp_delete_job`, `sp_start_job`, `sp_stop_job`, `sp_add_jobstep`,
    `sp_update_jobstep`, `sp_add_jobserver`... (tabella in `ProcedureSicurezza`): `@job_name` → `Ruolo.Job` (`job_001`),
    `@owner_login_name`, `@database_name`, `@server`/`@server_name`. `(local)`, `.`, `localhost` restano. `@step_name` e le
    descrizioni sono testo libero (non sostituiti);
  - **righe di comando** (`xp_cmdshell`, passo di job non TSQL): lette come testo libero (`RisultatoClassificazione.Comandi`),
    così `/E` non diventa una cartella;
  - nel ripristino un nome intero dentro una stringa (`N'job_001'`) non prende le parentesi quadre;
  - `sysname` non dà più l'avviso "tipo definito dall'utente".
  - **Limiti noti**: un commento `--` che chiude una stringa (`N'SELECT 1 -- nota'`) torna con un a capo prima dell'apice
    (il ripristino non può sapere che dopo c'è la fine della stringa); i pezzi di SQL che non iniziano con una parola
    chiave (`'.dbo.'`, `'[dbo].['`) e i nomi che arrivano da variabili non si riconoscono (avviso); i numeri dei
    segnaposto dei commenti seguono prima il SQL dinamico poi gli script.
- **Tappa 10 fatta** (10/11/2026): SQLCMD e modalità di riserva, 494 test verdi. Novità:
  - **SQLCMD** (`Sqlcmd.Dividi`, `AnonimizzatoreScript.Sqlcmd.cs`): le righe `:setvar`, `:connect`, `:r`, `:out`, `:error`, `:ed`,
    `:on`, `:quit`, `:exit`, `!!` e `GO n` si separano dal T-SQL (non dentro un commento `/* */`); ogni blocco di T-SQL tra
    due righe SQLCMD è una unità a sé (un blocco rotto non rovina gli altri; le righe degli avvisi si riportano allo script).
    Le righe SQLCMD si elaborano **dopo** i blocchi di T-SQL (così i nomi già noti si riconoscono):
    - `:setvar NOME valore`: il **nome della variabile** dice cosa contiene: `pass|pwd|secret` → `<password>`;
      `path|dir|folder|cartella|percorso|file` → percorso; `database|dbname|db|catalog` → `Database`;
      `server|srv|instance|istanza|host|node` → `Server`; `schema`; `user|login|utente|account|owner` → `Login`
      (`DOM\x` si spezza); `job`; altrimenti percorsi/IP/email e poi nomi già noti. Sistema, matrice, blacklist e whitelist
      valgono come per gli script. Un valore con `$(...)` non si tocca;
    - `:connect server -U utente -P password`, `:r|:out|:error|:ed file` (percorso, oppure solo nome di file → `file_NNN`
      con la sua estensione), `!!comando`;
    - **opzioni di `sqlcmd`/`osql`/`bcp`** (`-S` server, `-U` utente, `-P` password cancellata, `-d` database, `-Q` query, `-i/-o`
      file) anche dentro `xp_cmdshell`, passi di job CmdExec e `:connect`/`!!`;
    - le variabili `$(Db)` nei nomi (`[$(Db)].dbo.Ordini`, anche senza parentesi) non si toccano: il valore sta nel `:setvar`;
  - **modalità di riserva** (`ModalitaRiserva`): un blocco con errori di sintassi non si scarta più, si leggono i token. Si
    sostituiscono: il nome dopo `FROM/JOIN/INTO/UPDATE/TABLE/MERGE/REFERENCES` (tabella), `VIEW`, `PROCEDURE/PROC/EXEC/EXECUTE`,
    `FUNCTION`, `TRIGGER`, `SCHEMA`, `DATABASE/USE` (con schema, database e server davanti), i nomi già in mappa (da altri
    blocchi o da sessioni precedenti), le parole della blacklist (colonne/variabili) e `PASSWORD = '...'` / `SID = 0x...`.
    Il resto (colonne mai viste, alias) resta in chiaro. Stesse regole di decisione, commenti e stringhe degli script validi.
    Avviso sempre presente, con la riga e il messaggio dell'errore. Classificati **dopo** i blocchi validi (serve la mappa);
  - uno script resta `null` solo se non si legge nemmeno un token. `LettoreScript` garantisce sempre la lista dei token
    (prima, con un errore del lessico come in `:r D:\x.sql`, restava `null`).
  - **Limiti noti**: in modalità di riserva un'espressione come `Ordini.Id` si riconosce solo se `Ordini` è già in mappa; le
    righe SQLCMD dentro una stringa su più righe o un commento non `/* */` (es. `--`) sono lette come SQLCMD solo se
    iniziano la riga; `:setvar` con nome non riconoscibile e valore sconosciuto resta in chiaro (si vede dal dizionario solo
    dopo che il nome è comparso altrove).
- **Tappa 11 fatta** (10/11/2026): legenda, testo unico e schema allegato, 536 test verdi. Novità:
  - **`TestoPerIA.Componi(risultato, mappa, schema?, profilo?)`** → `TestoUnico(Testo, ScriptEsclusi)`: legenda, poi (se c'è lo
    schema) lo schema anonimizzato, poi gli script con `-- Script N` (solo se sono più di uno; il numero è quello originale).
    Uno script non anonimizzabile (`Testo = null`) resta fuori e lo dice `ScriptEsclusi`: mai copiare nomi in chiaro;
  - **`GeneratoreLegenda.Genera(testo)`**: spiega **solo le convenzioni presenti nel testo** (tbl_, vw_, usp_..., `col_<tipo>_NNN`
    con i tipi usati: `vc50 = varchar(50)`, `x = tipo non noto`, `@v_/@p_`, nomi composti di constraint, `/* c001 */`,
    `<password>`, SID). Parte fissa: usa questi nomi tali e quali, non indovinare quelli veri, i nomi senza prefisso sono veri.
    Tutte le righe sono commenti `--`. `CodiceTipo.Descrivi` è l'inverso di `CodiceTipo.Da`;
  - **schema "in memoria"** (`SchemaDb`: `SchemaDatabase`, `TabellaSchema`, `ColonnaSchema`, chiave primaria, chiavi esterne,
    indici, `EVista`): la query di import e la schermata sono della fase 2. `AnonimizzatoreScript.Anonimizza(..., schema?)` lo
    usa per i **tipi delle colonne** (`col_vc20_001` invece di `col_x_001`), per riconoscere le **viste** senza il loro
    `CREATE` e per i **nomi riservati**; un `CREATE` nello script ha la precedenza;
  - **`SchemaAnonimizzato.Genera(schema, testi, profilo, mappa)`**: DDL (`CREATE TABLE`, `ALTER TABLE ... FOREIGN KEY`,
    `CREATE INDEX`; le viste come commento con le colonne) delle tabelle **citate** negli script (per nome anonimo, o vero se
    resta in chiaro) più quelle a cui puntano le loro chiavi esterne; stessi nomi degli script (`DecisoreNomi`: sistema,
    blacklist, matrice, whitelist; indici/constraint con le parti sostituite); è T-SQL valido e si de-anonimizza.
  - **Limiti noti**: la legenda e lo schema sono in italiano; con lo schema un nome nuovo (tabella non citata ma referenziata) crea
    voci in mappa; le viste dello schema non hanno la definizione (solo le colonne).
- **Tappa 12 fatta** (10/11/2026): report di ripristino, 548 test verdi. `RisultatoDeAnonimizzazione.Avvisi` (lista di `Avviso`
  con la riga nella risposta dell'IA, 0 se non c'è), vuoto se è tornato tutto:
  - nomi con la forma di un nome anonimo ma **non in mappa** (`tbl_099`: l'IA può averli inventati), raggruppati con il conteggio e la
    prima riga; stessa cosa per `dir_`, `file_`, `ip_`, `mail_`;
  - **commenti persi**: se ne parla solo quando la risposta contiene almeno un segnaposto (altrimenti è un pezzo di codice, non
    un commento perso); anche commenti `--` spostati su una riga a sé e segnaposto sconosciuti; elenco di al massimo 8;
  - `<password>` e SID azzerati ancora presenti nel testo ripristinato (vanno riempiti a mano), con la riga;
  - un numero scritto senza gli zeri (`tbl_1`, `usp_1`, `TBL_01`) si riconosce lo stesso (`DeAnonimizzatore.Cerca`).
  - Verificati i formati reali delle risposte: markdown (grassetto, apici inversi, blocchi ```sql), `"TBL_001"`, `(tbl_001)`, nomi
    composti inventati (`tbl_001_archivio`), tipo sbagliato nel nome di colonna, `[dom_01\usr_001]`.
- **Tappa 13 fatta** (10/11/2026): controllo anti-fuga, 577 test verdi. `ControlloAntiFuga.Verifica(originali, risultato, mappa,
  profilo, schemaAnonimizzato?)` → `EsitoControllo(Fughe)` con `Pulito` e `RichiedeConferma` (c'è una fuga `Bloccante`: la copia resta
  bloccata finché l'utente non conferma). Ogni `Fuga` ha tipo, gravità, valore, **script** (-1 = schema allegato), **riga** e messaggio.
  Rilegge il **risultato** (lessico ScriptDom, righe SQLCMD a parte):
  - **nome originale** di un oggetto anonimizzato (dalla mappa): in una **stringa**, in una riga SQLCMD o in un commento → `Bloccante`
    (testi liberi, `NAME = N'Vendite full'` di un backup, il percorso di un URL); come **identificatore** → solo `Avviso` (di solito
    una colonna o un alias lasciati in chiaro per scelta, es. `... AS Righe`), `Bloccante` se lo script era in modalità di riserva;
  - **parole della blacklist** (anche voci di più parole, `Acme Srl`) ovunque, anche in colonne e variabili: sempre `Bloccante`;
    i nomi anonimi (`tbl_001`, `col_vc50_001`, `dom_01\usr_001`...) non si segnalano mai;
  - **password** rimaste (`PASSWORD = '...'`, `Pwd=...`, `SECRET =`, `-P ...`): `Bloccante`, e **il valore non si ripete mai** nel messaggio;
    `<password>`, `0x00` e le variabili non contano;
  - **commento** che non è un segnaposto `/* c001 */`: `Bloccante`;
  - **validità**: se lo script originale era T-SQL valido (ignorando le righe SQLCMD) e quello anonimizzato no → `Bloccante`
    (errore del motore); se l'originale non lo era non si pretende;
  - **dati personali** nelle stringhe → solo `Avviso`: email, codice fiscale, IBAN (controllo mod 97), carta (Luhn), IPv4, URL.
  Sugli esempi del progetto: tutti puliti tranne `backup-restore-acme.sql` (i due testi liberi noti, righe 4 e 31).
- **Basket di esempi** (10/11/2026, 619 test verdi): 12 script SQL Server tipici con nomi inventati in
  `tests/Anonimizzatore.Motore.Test/Esempi/basket/` (query, procedure, backup/restore, sicurezza, chiavi, DML, gruppi di
  disponibilità, job, linked server), provati con `BasketTest` (anonimizza, ritorno uguale, nessuna parola chiave scambiata per
  nome). Difetti trovati e corretti: `msdb..backupset` (schema vuoto) dava "Il nome è vuoto"; gli oggetti di `master`/`msdb`/`model`
  e le tabelle di msdb (`sysjobs`, `backupset`...) restano in chiaro; in modalità di riserva `FROM DISK/URL/WINDOWS` non sono
  tabelle; nuovo ruolo `GruppoDisponibilita` (`ag_01`) per `CREATE/ALTER/DROP AVAILABILITY GROUP` e `SET HADR AVAILABILITY GROUP`,
  repliche e listener come `srv_`, endpoint `TCP://...`; le etichette cloud (`blob.core.windows.net`) restano in chiaro.
- **Blacklist e nomi nelle stringhe** (10/11/2026, 631 test verdi): `TerminiNelleStringhe` (ultimo passo di ogni stringa che non è
  nome/segreto/SQL, dopo percorsi/IP/host). In quest'ordine: `DOMINIO\utente` con dominio in blacklist o già noto → `dom_01\usr_001`;
  voci della blacklist di più parole → un `txt_NNN`; nomi già in mappa (dizionario, parole intere); poi parola per parola (l'underscore
  separa: `Vendite_FULL` → `db_01_FULL`): un nome in mappa prende il suo nome anonimo, una parola che contiene un termine della
  blacklist diventa `txt_NNN` (nuovo ruolo `Termine`, ripristinabile, mai tra parentesi quadre). Il resto del testo (dati, numeri,
  parole comuni) non si tocca; i nomi già anonimi non si ritoccano; `@variabile` e `#temp` mai. Interruttore per profilo
  `Profilo.NomiNelleStringhe` (acceso di default; si cambia in Profili → "Nomi dentro le stringhe"); spento = come prima (l'anti-fuga
  segnala). Legenda: `txt_001`. Con lo stato attuale gli esempi `backup-restore-acme` e tutto il basket non hanno fughe bloccanti.
  **Limiti**: dentro un testo il nome torna con le maiuscole della prima scrittura (`/report/vendite` → `/report/Vendite`); le righe
  SQLCMD (`:setvar`) non passano da qui; parole spezzate su più stringhe concatenate non si riconoscono; un nome noto uguale a una parola
  comune cambia anche nei messaggi (si ripristina al ritorno).
- **Nomi parlanti per le variabili** (10/11/2026, 656 test verdi): `NomiParlanti.Da(nome)` (stesso criterio dei `:setvar`): il nome di una
  variabile dice cosa contiene la stringa che le si assegna. `DECLARE @DBName nvarchar(128) = 'Vendite'` → `'db_01'`; `@Server`/`@Host` →
  server, `@SchemaName` → schema, `@UserName`/`@Owner` → login, `@JobName` → job, `@Pwd`/`@Password` → `<password>` (mai in mappa). Vale per
  `DECLARE`, `SET`, `SELECT @x = ...`, parametri con valore predefinito e argomenti con nome di `EXEC`. Inoltre `DB_ID('x')`,
  `DATABASEPROPERTYEX('x', ...)` e `colonna_database = 'x'` (es. `database_name` di msdb). Nomi che parlano di percorsi, file o testi
  (`@BackupPath`, `@DatabaseNote`) sono esclusi; i database di sistema restano in chiaro. Una volta in mappa, il nome si sostituisce anche
  nelle altre stringhe. **Limite**: un nome che arriva solo da una variabile con un nome non parlante (`@X = 'Vendite'`) non si riconosce.

- **Revisione completa con Opus 5.6** (24/12/2026): analisi e cose da fare in [docs/revisione-2026-12.md](docs/revisione-2026-12.md). Corretti
  (test in `FugheTest`: ogni riga di `Esempi/fughe.txt` è uno script; per provare un caso nuovo basta aggiungere una riga con nomi `Zq…`):
  - nuovo ruolo `Oggetto` (`obj_001`, in fondo all'enum): certificati, chiavi, credenziali, filegroup, partizioni, sequenze, tipi, code,
    sessioni di eventi, audit, endpoint, operatori, pianificazioni... (`Classificatore.Altri.cs`). **Cambia una decisione della tappa 3**: i tipi
    definiti dall'utente ora si anonimizzano (prima `CREATE TYPE` diventava `tbl_001` e l'uso restava in chiaro: script incoerente);
  - **rete di sicurezza**: un identificatore che nessuna regola riconosce dà l'avviso "Nomi che non so classificare" (dalla 0.3.1 diventa anche `obj_NNN`);
  - nomi nelle stringhe mai visti altrove (`Classificatore.Stringhe.cs`, `NomeInStringa`): `OBJECT_ID`, `COL_LENGTH`, `sp_rename`, `sp_help*`, `DBCC
    CHECKIDENT`..., proprietà estese, `WHERE name = '...'` sulle viste di sistema e `INFORMATION_SCHEMA`; un `LIKE` su un nome dà un avviso;
  - password: `OPENROWSET(...;'utente';'password')`, `net use`, `schtasks`, `cmdkey`, PowerShell `-Password`, `PWDCOMPARE`, `ENCRYPTBYPASSPHRASE`,
    `sp_setapprole`; in modalità di riserva anche `SECRET`, argomenti delle `sp_` e variabili parlanti;
  - `Sqlcmd.Dividi` non scambia più `'/* x'` o `-- /*` per un commento aperto (nascondeva le righe `:setvar` e `:connect` dopo);
  - la query di `sqlcmd -Q "..."` e `bcp "..." queryout` si tratta come uno script; `bcp Db.dbo.T out` a parti;
  - commenti nel SQL dinamico: `CommentoConservato.Livello` dice quante volte raddoppiare gli apici; un `--` in fondo alla stringa torna
    identico (superato il limite della tappa 9);
  - `DeAnonimizza(testo, testoInviato)`: i commenti "tolti dall'IA" si contano solo tra quelli dell'ultimo testo preparato;
  - app: errori imprevisti mostrati senza chiuderla (`DispatcherUnhandledException`, `ErrorBoundary`), "rigenera nomi" mai durante
    un'anonimizzazione, finestre di dialogo con il focus che non esce e torna al pulsante, contrasto del confronto, pacchetti 10.0.16
    (quelli di prima avevano una vulnerabilità nota).
  - **Limiti noti**: il percorso di un URL (`/nomecontenitore`) resta in chiaro (con avviso); le statistiche seguono la regola degli indici
    (in chiaro di default).
- **Dopo la revisione** (24/12/2026):
  - i prefissi dei nomi anonimi vivono in un posto solo, `Mappa/NomiAnonimi` (ricavati da `FamigliaRuolo`): ripristino, anti-fuga, stringhe ed
    editor li prendono da lì. Per un ruolo nuovo restano da scrivere `FamigliaRuolo`, la riga in `GeneratoreLegenda` e l'etichetta in
    `Profili.razor`; `NomiAnonimiTest` fallisce se manca la legenda;
  - script già anonimizzato incollato in Anonimizza: `NomiAnonimi.GiaPresenti` lo riconosce (un nome assegnato da questa mappa, oppure almeno tre
    con la nostra forma) e l'app chiede conferma **prima** di toccare la mappa;
  - test automatici su GitHub (`.github/workflows/test.yml`, Windows): compilazione e test a ogni pull request e a ogni modifica di `main`;
  - **backup dei profili** (Mattia l'ha voluto **solo manuale**, con un pulsante): `Profili/BackupProfili` (un file `.anonbackup` con tutti i profili,
    AES-256-GCM, chiave da password con PBKDF2, almeno 12 caratteri, password mai salvata). Pagina Profili: "Crea backup" e "Importa backup"; i profili
    già presenti restano come sono, a meno di scegliere "Sostituisci". Le finestre di Windows per il file passano da `ISceltaFile` (`SceltaFile` nell'app,
    `SceltaFileFinta` nell'anteprima, sempre lo stesso file temporaneo).

- **Piani di esecuzione** (24/12/2026, tappe 1 e 2 dell'estensione; poi Query Store, poi Extended Events e deadlock). Cartella `Documenti/`, provata con
  `Esempi/piani/ordini-acme.sqlplan` (inventato) e `PianoEsecuzioneTest`:
  - `Riconoscitore` guarda come inizia il testo; `AnonimizzatoreScript.Anonimizza` è il punto d'ingresso per tutto e `ScriptAnonimizzato.Tipo` dice cos'era.
    Gli XML che non sappiamo leggere (altri formati, piani tagliati) danno `Testo = null` con il motivo; un pezzo di piano dentro uno script
    blocca la copia (`TipoFuga.DocumentoNonLetto`);
  - `CampiDocumento` è l'**elenco dei campi ammessi**: un attributo fuori elenco con un testo diventa `<rimosso>`, con avviso. Quando una versione nuova di SQL
    Server aggiunge un campo utile, si aggiunge lì. Costi, righe, operatori, hash e date restano identici;
  - il T-SQL del piano (`StatementText`) passa dal motore degli script con la stessa mappa: `(@P1 int)SELECT ...` si divide, un `IF`/`BEGIN`/`END` a metà si completa
    per leggerlo (e poi si toglie l'aggiunta), una query tagliata si chiude;
  - nuovo ruolo `Valore` (`val_001`): le stringhe vere dei piani. Stanno nel profilo cifrato, sono stabili, maiuscole e spazi contano. **Numeri, date e stringhe di un
    carattere restano in chiaro**; `LIKE '%x%'` tiene i jolly. Uno script con una stringa **identica** a un valore noto riceve lo stesso `val_001`; le altre stringhe
    degli script seguono le regole di prima;
  - valore confrontato con una colonna o un parametro che parla di password → `<password>`, mai in mappa;
  - `MappaCliente.RimuoviValori` ("Cancella valori" in Profili): i numeri non si riusano, così un vecchio `val_001` non torna mai con il valore di un altro;
  - app: "Apri file" su ogni riquadro (`LettoreFile`: UTF-8, UTF-16, codifica di Windows; massimo 20 MB), tipo riconosciuto accanto al titolo, colori per l'XML.
  - **Limiti noti**: le password in `INSERT ... VALUES` non si riconoscono come tali (diventano `val_NNN`, quindi finiscono nel profilo cifrato); i nomi di colonna restano in chiaro, come negli script.

- **Query Store** (24/12/2026, tappa 3 dell'estensione). `Documenti/ImportQueryStore`, provato con `QueryStoreTest` e `Esempi/piani/query-store-acme.xml` (risultato
  vero della query su un SQL Server di prova con un database inventato):
  - `Query`: di sola lettura, dà **una cella XML** (`<QueryStore><Query testo=...><Piano ...><Attesa/><ShowPlanXML/>`). Tutto negli attributi, così lo legge
    `DocumentoXml` e i campi ammessi stanno in `CampiDocumento`. In testa si cambiano `@Giorni` (7), `@Quante` (10) e `@Ordina` (durata, cpu, letture, esecuzioni); al
    massimo 3 piani per query. I clienti di Mattia hanno **SQL Server 2019 o successivo**: usare solo colonne che esistono nel 2019;
  - `Riassunto`: la tabella in testa al testo per l'IA, ricavata dal risultato già anonimizzato;
  - SSMS taglia l'XML a 2 MB se non si mette "Unlimited": il risultato tagliato si rifiuta e il messaggio dice come fare;
  - un XML su una sola riga si manda a capo prima di leggerlo (`ScriptAnonimizzato.OriginaleACapo` è l'originale da mostrare nel confronto);
  - app: pulsante "Da SQL Server" (`DialogoDaServer`, che ora serve anche per eventi e deadlock): copia la query, incolla il risultato;
  - provata in cloud anche la query di `ImportSchema`, finora solo letta dal parser: funziona. Il server di prova si ottiene dalle immagini ufficiali
    `mcr.microsoft.com/mssql/server` (edizione Developer, gratuita; Mattia ha dato il permesso).

- **Extended Events e deadlock** (24/12/2026, tappa 4 dell'estensione). `Documenti/ImportEventi`, provato con `EventiTest` e `Esempi/eventi/` (risultati veri
  delle query su un SQL Server 2019 di prova con un database inventato; provate anche su SQL Server 2025). `PianoEsecuzione` si chiama ora `DocumentoXml` e legge anche
  i testi fra i tag (`CampiDocumento.Elenca`, usato pure dal controllo anti-fuga):
  - `QueryEventi`: gli eventi di una sessione del cliente (file `.xel` o ring_buffer). `@Sessione` vuoto = l'unica sessione non di sistema; `@Ore` (24), `@Quanti` (100),
    `@Ordina`. Le query stanno in una classifica, ogni altro tipo di evento nella sua, così le attese non tolgono il posto a errori e deadlock;
  - `QueryDeadlock`: gli ultimi deadlock da `system_health` (`@Giorni` 7, `@Quanti` 10). Un deadlock ci arriva dopo un paio di minuti;
  - si leggono anche: `.xdl`, la cella di un evento, più celle incollate insieme, `RingBufferTarget`, `blocked-process-report`, i piani dentro gli eventi;
  - `Riassunto`: deadlock (chi tiene e che cosa aspetta), blocchi, query raggruppate a meno dei valori, errori, attese. Le ore sono UTC;
  - `MessaggioErrore`: per gli errori comuni si sa che cosa c'è fra gli apici e si cambia solo quello; ogni altro messaggio (`RAISERROR` compreso) diventa un `val_NNN`
    intero. Per un errore nuovo si aggiunge una riga alla tabella `Noti`;
  - programmi (`client_app_name`): quelli noti (SSMS, SQLCMD, driver, SQL Agent) restano, gli altri diventano `val_NNN`. I nomi delle transazioni seguono la regola degli
    alias, come `BEGIN TRAN` negli script. `<stackFrames>` si toglie sempre: serve solo al supporto Microsoft;
  - `sp_prepexec` e `sp_execute` si leggono come `sp_executesql` (parametri con lo stesso nome dentro e fuori dalla stringa).
  - **Limiti noti**: SQL Server taglia il testo delle istruzioni nei deadlock (avviso); un messaggio in una lingua che mette i nomi in un altro ordine può dare a un nome il
    prefisso sbagliato (`db_` invece di `tbl_`), ma mai lasciarlo in chiaro; non provata la lettura da Azure (file su blob).

- **Rifiniture dell'estensione** (24/12/2026, tappa 5, l'ultima):
  - nel **testo per l'IA** i documenti sono compatti (`AnonimizzatoreDocumenti.Compatta`: senza rientri né campi vuoti degli eventi, circa un terzo in meno); nel confronto
    restano con i rientri. I numeri di riga degli avvisi si riferiscono al confronto;
  - `TestoUnico.TokenStimati` (3 caratteri per token) e `MoltoLungo` (oltre 100.000): l'app avvisa e consiglia di abbassare `@Quante`/`@Quanti`;
  - provato con dati inventati grandi: 18 MB di eventi in circa 9 secondi (motore, testo e controllo), 17.000 nomi diversi in circa 6, 5 MB nell'interfaccia in circa 5;
  - `tools/LEGGIMI.txt`: sezione per i colleghi su piani, Query Store, Extended Events e deadlock (permessi, limite di 2 MB di SSMS). Versione 0.2.0.

- **Testi che non sono T-SQL** (24/12/2026, versione 0.2.1): log, griglie di risultati, messaggi, PowerShell e JSON incollati nell'app passavano dalla modalità di
  riserva con nomi e password in chiaro, a volte senza chiedere conferma; e un apice non chiuso o una `\` fuori dalle stringhe tagliava il testo in silenzio.
  Ora `ControlloAntiFuga` blocca la copia con `TipoFuga.NonTSql` (`SqlDinamico.SembraTSql` guarda come inizia il testo) e `TipoFuga.TestoTagliato` (con la riga).
  È solo un freno: PowerShell, JSON e testo libero l'app non li anonimizza (griglie e messaggi sì, vedi sotto).

- **Griglie, log e messaggi** (24/12/2026, versione 0.3.0; Mattia ha scelto solo questi, non PowerShell, SSIS o la domanda all'IA). `TipoDocumento.Griglia` e `Messaggi`,
  provati con `GriglieEMessaggiTest` e `Esempi/messaggi/` (output veri di un SQL Server 2019 di prova, nomi inventati):
  - `TestoAPezzi`: il testo si divide in pezzi con il loro `Campo`, che passano da `DocumentoXml` come i campi di un XML (stesse regole, stessa mappa); il resto torna identico;
  - `LettoreMessaggi`: ragiona **al contrario** degli script. Resta in chiaro solo ciò che è di SQL Server (`ParoleSqlServer.txt`: parole ricavate da `sys.messages` inglese e
    italiano e dai testi di `sp_Blitz`; se una parola innocua diventa `val_NNN` si aggiunge lì). Il ruolo di un nome tra apici, virgolette o quadre lo dà la parola vicina
    (`Ruoli`: `database 'X'`, `nella tabella "X"`). Il testo degli errori da 50000 in su è del cliente: un `val_NNN` intero. `password=...` → `<password>`;
  - `LettoreGriglia`: l'intestazione dice il tipo della colonna (`Tipi`, poi `NomiParlanti`); colonna sconosciuta = testi `val_NNN` con avviso; XML nelle celle tolto. Accetta gli a
    capo dentro le celle, le celle tra virgolette e più griglie separate da una riga vuota. Per una colonna nuova si aggiunge una parola a `Tipi`;
  - il controllo anti-fuga divide di nuovo il risultato e blocca ogni pezzo rimasto in chiaro. 5,7 MB di ERRORLOG: circa 6 secondi in tutto;
  - nei messaggi un indice (`FK_Righe_Ordini`) con dentro una parola sconosciuta si nasconde intero: può essere l'unico posto dove compare quella tabella.
  - **Limiti noti**: un nome uguale a una parola di SQL Server e scritto senza apici (`Database Report is...`) resta in chiaro; CSV e «Results to Text» non si leggono come griglie
    (il secondo dà un avviso); le colonne restano in chiaro, come negli script; non provata la copia da SSMS su Windows.

- **Prova di massa** (24/12/2026, versione 0.3.1; Mattia ha chiesto di provare l'app su più SQL e XML reali possibile). Circa 19.400 casi pubblici da GitHub (First
  Responder Kit, Ola Hallengren, DarlingData, sp_WhoIsActive, tSQLt, documentazione Microsoft, test di ScriptDom, circa 120 piani veri...). I file scaricati **non** stanno nella
  repo: ogni difetto ha un esempio inventato in `ProvaDiMassaTest` o in `Esempi/fughe.txt`. Mai uno script valido reso non valido. Corretti:
  - **blocco infinito** su stringhe con molte righe `--` (regex di `PrimaParola`): usare gruppi atomici `(?>...)` quando si ripetono commenti e spazi. Nell'app nessuna regex può
    durare più di 60 secondi (`App.xaml.cs`);
  - **default sicuro**: un identificatore che nessuna regola riconosce diventa `obj_NNN`, con avviso (prima restava in chiaro). Per una sintassi nuova si aggiunge una regola in
    `Classificatore.Altri.cs`: `Altro` per un nome del cliente, `Parola` per una parola di T-SQL;
  - password in ogni istruzione, anche rara: `SegretiNeiToken` guarda i token `PASSWORD|SECRET|... = '...'` invece dell'albero;
  - `@user_sql`, `@DbQuery`: il nome finisce con una parola di codice (`NomiParlanti.Codice`), quindi dentro c'è SQL. Prima l'intera query diventava `usr_001`. Un nome ha al massimo 128 caratteri e una riga;
  - XQuery e XPath (`//deadlock/victim-list`) non sono percorsi; `t.Col.nodes(...)` è un metodo; le colonne di `OPENJSON ... WITH` restano;
  - restano in chiaro: viste di sistema usate come prefisso (`databases.name`, `ListeBase.VistaDiCatalogo`), tipi e sessioni predefinite nelle stringhe, `SSISDB`, `rdsadmin`, le parole chiave di Ola
    (`USER_DATABASES`), gli **strumenti pubblici** (`ListeBase.StrumentiPubblici`: `sp_Blitz*`, `sp_WhoIsActive`, `IndexOptimize`...) e i **siti di documentazione** (`ElenchiInfrastruttura.SitoPubblico`);
  - nel SQL dinamico un prefisso dichiarato come alias in un altro pezzo (o di al massimo 4 lettere minuscole) resta un alias;
  - ripristino: `StringheNelTesto` sa in quante stringhe si trova un nome (apostrofi raddoppiati giusti, niente parentesi quadre nei messaggi); un documento XML intero resta XML valido (`&lt;`, codifica originale);
  - i nomi che compaiono solo in un percorso o in un URL si nascondono anche nelle altre stringhe dello stesso script; una parola comune di un host (`api`, `sql`) no (`ParolaComune`).
  - **Limiti noti**: `$` da solo e `$.99` (importi validi per SQL Server) fermano il lettore di Microsoft: la copia si blocca con `TestoTagliato`; script unici da 2-3 MB richiedono circa 15 secondi;
    `OBJECT_ID('dbo.Nome Con Spazi')` torna con le parentesi quadre; le tabelle temporanee nei piani tornano senza la coda di trattini bassi.

## Stato della fase 1 (10/11/2026)

Il **motore è completo** (tappe 1-13) e verificato con 577 test su esempi inventati. Manca la **tappa 14**: il giro con gli script
realistici di Mattia, che li mette in `prove-locali/` (esclusa da git); per ogni problema trovato si scrive un test con un esempio
**inventato** che lo riproduce. Poi si passa alla **fase 2** (interfaccia): API pubblica del motore da chiamare dall'interfaccia =
`AnonimizzatoreScript.Anonimizza` → `TestoPerIA.Componi` → `ControlloAntiFuga.Verifica` (all'andata) e `DeAnonimizzatore.DeAnonimizza`
(al ritorno, con `Avvisi`); profili con `ArchivioProfili` (DPAPI), `Profilo` (matrice, whitelist, blacklist), `MappaCliente`
(nomi stabili, "rigenera nomi" = `Rigenera()`); schema importato = `SchemaDatabase` (da riempire con la query di import).



## Stato della fase 2 — interfaccia (10/11/2026)

Piano: [docs/piano-fase-2.md](docs/piano-fase-2.md). Mattia ha deciso (10/11/2026) di fare la **tappa 14 alla fine**, dopo l'interfaccia.
Fatto, con 600 test verdi (587 motore + 13 interfaccia):
- **Progetti**: `src/Anonimizzatore.Interfaccia` (libreria Razor: servizi, componenti, pagine, CSS, Monaco, icone), `src/Anonimizzatore.App`
  (WPF + `BlazorWebView`, eseguibile `Anonimizzatore.exe`, target `net10.0-windows10.0.17763.0`: serve per la libreria Windows SDK di
  WebView2, senza crasha all'avvio), `tools/Anonimizzatore.Anteprima` (solo sviluppo: la stessa interfaccia in un browser, profili in una
  cartella temporanea e **non cifrati**), `tests/Anonimizzatore.Interfaccia.Test` (test di `StatoApp`).
- **Provare l'interfaccia**: `dotnet run --project tools/Anonimizzatore.Anteprima --launch-profile http` e aprire http://localhost:5051
  (si può guardare nel browser pane e fare screenshot). L'app vera: `dotnet run --project src/Anonimizzatore.App`. L'app WPF si è provata
  solo avviandola e leggendo la pagina via debug remoto di WebView2 (si carica, versione 0.1.0 visibile): non si possono fare screenshot
  della finestra.
- **Risorse esterne nella repo** (chi clona non ha bisogno di Node): Monaco 0.52.2 (formato AMD, versioni più nuove no) e icone Lucide
  in `src/Anonimizzatore.Interfaccia/wwwroot/lib` e `Componenti/IconeLucide.g.cs`, generati da `risorse-esterne/prepara.mjs`
  (`npm install` poi `npm run prepara` dentro `risorse-esterne/`; `node_modules` è ignorato da git). Nessuna chiamata di rete.
- **Schermate**: Anonimizza (profilo, uno o più editor, confronto affiancato / testo per l'IA / avvisi, copia con dialogo di conferma se
  l'anti-fuga trova un `Bloccante`, risultato "non aggiornato" se cambiano script o regole), Ripristina (risposta dell'IA, risultato,
  confronto, avvisi del report), Profili (elenco, nuovo, rinomina, matrice per tipo con salvataggio immediato, whitelist/blacklist,
  tabella dei nomi assegnati con ricerca, rigenera nomi, elimina con conferma che nomina il profilo), Impostazioni (tema chiaro/scuro/
  alto contrasto/sistema, versione, cartella dei dati `%APPDATA%\Anonimizzatore`).
- **Struttura**: `StatoApp` (servizio scoped) tiene profili, profilo in uso (`impostazioni.json`) e il lavoro in corso; chiama il motore su
  `Task.Run` e salva la mappa dopo ogni Anonimizza. Le pagine ereditano `PaginaConStato` (si ridisegnano su `StatoApp.Cambiato`).
  Design UI Top: token in `wwwroot/css/tokens.css`, classi in italiano in `app.css`. Gli editor Monaco prendono i colori dalle variabili CSS.
- **Trucchi da ricordare**: in una grammatica Monarch `@nome` è un riferimento a un attributo (una chiocciola vera si scrive `@@`); in
  Blazor, un componente con `RenderFragment` con nome (`<Azioni>`) vuole anche `<ChildContent>` esplicito; la matrice per
  `Cartella`/`File`/`Ip`/`Email` non è nell'interfaccia perché il motore le anonimizza sempre.
- **Tappa 2E fatta** (10/11/2026): schema del database **dentro il profilo**, facoltativo. `ImportSchema` (motore, `SchemaDb/`): `Query`
  (SELECT di sola lettura su `sys.*`, un solo risultato a righe: T, V, C, PK, IX, FK; provata solo come T-SQL valido col parser, **eseguita
  su un SQL Server vero il 24/12/2026**) e `Leggi(testo)` (TSV di SSMS con o senza intestazioni, anche CSV, celle `NULL` ok) →
  `RisultatoImportSchema(Schema, Avvisi, Errore)`. `ProfiloSalvato.Schema` si salva cifrato nello stesso file del profilo (campo
  opzionale: i profili vecchi si aprono lo stesso). Interfaccia: componente `ImportaSchema` (copia la query, incolla il risultato, riepilogo
  "N tabelle, M viste, K colonne") nel dialogo "Nuovo profilo" e nella sezione "Schema del database" del profilo (importa, aggiorna, togli);
  `StatoApp.AnonimizzaAsync` usa lo schema (tipi delle colonne, DDL allegato nel testo per l'IA, controllo anti-fuga anche sullo schema);
  cambiare lo schema o le regole di un profilo toglie il risultato già mostrato. Un testo incollato che non si legge blocca la creazione del
  profilo (mai creato di nascosto senza schema). Nell'anteprima il limite dei messaggi SignalR è 16 MB (era 32 KB).
- **Tappa 2F in parte**: scorciatoia **Ctrl+Invio** negli editor (Anonimizza / Ripristina; il testo si manda prima dell'azione).
- **Fase 3 fatta** (10/11/2026): `powershell -File tools\pubblica.ps1` crea `artifacts\Anonimizzatore-<versione>.zip` (70 MB, cartella di
  174 MB estratta: runtime .NET incluso, win-x64, self-contained; `artifacts/` è ignorata da git) con `tools/LEGGIMI.txt` dentro (istruzioni per
  i colleghi: sblocco dello zip, SmartScreen, WebView2, dati in `%APPDATA%`, aggiornare = sostituire la cartella). La versione viene da
  `<Version>` in `Anonimizzatore.App.csproj` (ora 0.3.1) e si vede nella barra e in Impostazioni. Il controllo di WebView2 all'avvio c'è
  (`App.xaml.cs`, messaggio con le istruzioni). Provata: l'exe pubblicato si avvia e mostra la pagina; **non** provata su un PC senza .NET
  né senza WebView2.
- Accessibilità provata nei tre temi con axe-core (24/12/2026): nessun difetto rimasto nelle pagine controllate.
- **Non ancora fatto**: resto di 2F (test dei componenti con bUnit). Il testo degli script scritto negli editor **non** si salva alla chiusura
  dell'app (i profili sì: sono su disco in `%APPDATA%\Anonimizzatore\profili`, cifrati con DPAPI, e si caricano una volta all'avvio).
- **Prossimo passo**: resto di 2F, poi tappa 14 (script reali in `prove-locali/`).

## Regole fisse (repo pubblica)

- **Mai** script reali dei clienti nella repo, neanche nei test: solo esempi inventati.
- Gli script reali per le prove di Mattia vanno nella cartella `prove-locali/`, esclusa da git.
- Profili, mappe e dati locali non entrano mai nella repo (`.gitignore`).
- Nessun nome di cliente nel codice o nelle liste base: la blacklist vive solo nei profili locali.
- L'app non fa **nessuna chiamata di rete**: niente CDN, niente telemetria, tutte le risorse incluse.

## Obiettivo

App desktop **locale** (Windows) che riceve script T-SQL per SQL Server (query, stored procedure, DDL, script di
sicurezza, backup/restore, job), li restituisce anonimizzati da passare all'IA e poi **de-anonimizza** la risposta
dell'IA. Priorità: un risultato che l'IA capisca il meglio possibile. L'app è **distribuita ai colleghi** e funziona
**completamente offline**.

## Decisioni prese (brainstorming del 9/11/2026)

- **Stack**: C# su **.NET 10** (LTS), parser **Microsoft ScriptDom** (`Microsoft.SqlServer.TransactSql.ScriptDom`).
- **Interfaccia**: **WPF + Blazor Hybrid** (BlazorWebView su WebView2), editor **Monaco** con diff affiancato.
- **Design**: design system **UI Top** (lo stesso dell'app Arco; i token sono in `../Arco/design-system/`,
  artifact: https://claude.ai/artifact/BEUsaG1jRRShkG7r6DdHXN).
- **Architettura**: motore di anonimizzazione in una libreria separata senza dipendenze dall'interfaccia, con progetto
  di test dedicato; l'interfaccia è uno strato sottile sopra.
- **De-anonimizzazione**: sì, con mappa persistente **per cliente**, cifrata con DPAPI.
- **Profili per cliente**: **personali**: ogni collega usa l'app in modo indipendente e crea i propri profili.
  Nessuna condivisione tra colleghi.
- **Schema del DB facoltativo**: l'app deve funzionare bene anche senza schema importato.
- **Input/output**: tutto via **copia-incolla** (niente file `.sql` in uscita). Uno o più script alla volta.
- **Livelli v1**: 1 nomi oggetti, 2 sicurezza (login/utenti/ruoli/AD), 3 infrastruttura (percorsi, IP, host),
  5 commenti. Il livello 4 (letterali/dati) resta fuori dalla v1.
- **Nomi parlanti**: prefisso del ruolo + tipo + numero.
- **Colonne in chiaro di default**, con eccezioni via blacklist.
- **Oggetti non classificabili senza schema**: prefisso `tbl_`.
- **Whitelist**: sia per nome intero sia **per parole**.
- **Commenti**: sostituiti da **segnaposto ripristinabile** (`/* c001 */`).
- **Legenda** e **schema anonimizzato allegato**: sì, entrambi.
- **Collation**: confronto dei nomi case-insensitive.
- **Script di test**: Mattia fornisce esempi realistici quando si arriva alla fase di test.

## Distribuzione

- **Cartella portabile (zip)** self-contained: runtime .NET incluso, si estrae e si avvia. Mattia la invia ai colleghi.
- Dati dell'utente (profili, mappe, impostazioni) in `%APPDATA%`, fuori dalla cartella: **aggiornare = sostituire la
  cartella**, i profili restano.
- Nessun aggiornamento automatico. Numero di versione visibile nell'app.
- **Nessuna firma del codice**: al primo avvio SmartScreen può mostrare "Windows ha protetto il PC" →
  "Ulteriori informazioni" → "Esegui comunque". Uno zip ricevuto via mail può richiedere "Sblocca" nelle proprietà.
- **PC colleghi**: Windows 10/11 con diritti di amministratore. All'avvio l'app verifica WebView2 e, se manca, mostra
  un messaggio chiaro con le istruzioni.
- Backup dei profili con password, a mano, dalla pagina Profili (con un PC nuovo DPAPI non li recupera).

## Interfaccia: perché WPF + Blazor Hybrid

- Monaco offre già evidenziazione T-SQL e **diff editor affiancato**, la parte più complessa dell'interfaccia.
- Interfaccia in HTML/CSS: si applica direttamente UI Top ed è più rapida da iterare.
- Logica tutta in C# nello stesso processo, offline.
- Costi: un po' di interop JavaScript per Monaco, app leggermente più pesante. Accettabili.
- Scartato: WPF nativo (AvalonEdit + DiffPlex), con diff e stile da costruire a mano in XAML.
- Rischio basso: il motore è separato, l'interfaccia si può sostituire senza toccarlo.

## Regole per tipo di oggetto (default confermati)

Matrice configurabile per cliente: per ogni tipo di oggetto "anonimizza" oppure "in chiaro". Default:
- **Anonimizzati**: server, linked server, database, schema (tranne `dbo`), tabelle, viste, SP, funzioni, trigger, job,
  login, utenti, ruoli, domini AD, percorsi, IP, host.
- **In chiaro**: colonne, variabili/parametri, alias, indici e constraint il cui nome contiene solo parti in chiaro.
- **Eccezioni**: un nome in chiaro che contiene una parola in blacklist viene anonimizzato comunque
  (`col_vc50_012`, `@v_int_004`).
- Nomi composti che includono oggetti anonimizzati (`FK_Clienti_Ordini`, `IX_Ordini_Data`): le parti corrispondenti a
  oggetti anonimizzati vengono sostituite.

## Flusso d'uso

1. Scegli il profilo cliente.
2. Incolli uno o più script (ognuno nel suo riquadro).
3. L'app li anonimizza con la stessa mappa e mostra il confronto affiancato con gli avvisi.
4. **Copia**: un solo testo negli appunti con legenda, eventuale schema anonimizzato e script separati da intestazioni
   generate dall'app (`-- Script 1`, `-- Script 2`…).
5. Incolli la **risposta intera dell'IA** (testo + codice): la de-anonimizzazione lavora sul testo libero, non solo sul
   SQL. Risultato copiato negli appunti.
- Idea per dopo: tasti rapidi globali (anonimizza/de-anonimizza direttamente gli appunti).

## Aiutare l'IA a capire

- **Legenda** in testa al testo copiato: spiega la convenzione dei nomi (`tbl_` = tabella, `col_vc50_` = varchar(50),
  `col_x_` = tipo ignoto…).
- **Schema anonimizzato allegato** (solo con schema importato): DDL anonimizzato delle tabelle citate, con colonne e
  tipi, PK, FK e indici.

## Senza schema

- Tipi ricavati da DDL, DECLARE, parametri, CAST/CONVERT presenti negli script; altrimenti `col_x_` (solo per le
  colonne anonimizzate).
- Oggetti nel FROM non classificabili: `tbl_`.
- La mappa del cliente cresce nel tempo; i nomi già assegnati restano **stabili**. Si aggiornano solo con un comando
  esplicito ("rigenera nomi"), da usare all'inizio di una nuova conversazione con l'IA.

## Formato nomi

- Oggetti meno comuni: `obj_001`. Oggetti: `srv_01`, `db_01`, `sch_01` (`dbo` in chiaro), `tbl_001`, `vw_001`, `usp_001`, `fn_001`, `trg_001`,
  `ix_001`, `pk_/fk_/df_/ck_001`, `job_001`, `usr_001`, `rol_001`, `dom_01`
- Colonne (solo se anonimizzate): `col_vc50_012`, `col_nvcmax_004`, `col_int_003`, `col_dec18_2_007`, `col_dt_018`,
  `col_bit_002`; tipo ignoto `col_x_019`
- Variabili/parametri (solo se anonimizzati): `@v_int_004`, `@p_vc20_002`; temporanee `#tmp_003`
- Fonte dei tipi: script + **import dello schema** facoltativo (query su sys.objects/sys.columns/PK/FK fornita dall'app).

## Whitelist e blacklist

- Lista base precompilata + lista specifica per cliente.
- Whitelist per nome intero e per parole (nome spezzato su CamelCase/underscore; se tutte le parole sono generiche,
  resta in chiaro).
- La blacklist vince sempre sulla whitelist e si applica anche a colonne, variabili, stringhe.

## Commenti

- `--` e `/* */` sostituiti da segnaposto `/* c001 */`, anche dentro il SQL dinamico analizzato.
- In de-anonimizzazione il testo originale torna al suo posto se l'IA ha conservato il segnaposto; quelli persi vengono
  segnalati nel report.

## Gestione insidie

- **Principio**: albero sintattico per *classificare*, sostituzione sui *token* del testo originale (formattazione
  intatta).
- **SQL dinamico**: stringa completa → analizzata come T-SQL in modo ricorsivo (apici raddoppiati); frammenti
  concatenati → sostituzione per dizionario + avviso. Vale anche per `@command` di `sp_add_jobstep`.
- **Parentesi quadre / nomi in più parti**: chiave senza parentesi e case-insensitive; parentesi conservate; ogni parte
  mappata per ruolo.
- **Colonne anonimizzate**: mappa globale per nome a livello di cliente (non per tabella).
- **Alias**: in chiaro, salvo parole in blacklist.
- **Oggetti di sistema**: lista fissa (built-in, `sp_*`/`xp_*` di sistema, DB di sistema, `sys`, `INFORMATION_SCHEMA`,
  DMV).
- **GO / SQLCMD**: `GO` semplice lo gestisce ScriptDom; `GO 5` (con conteggio) e le righe `:setvar`/`:connect`/`:r`/`!!` sono
  errori di sintassi per ScriptDom e si trattano a parte (vedi tappa 10).
- **Script con errori**: modalità di riserva solo sui token, con avviso (fatto, tappa 10).
- **Sicurezza**: `[DOMINIO\utente]` → `[dom_01\usr_007]`; password e SID sostituiti da un segnaposto e **non salvati**
  nella mappa.
- **Percorsi/infrastruttura nelle stringhe**: UNC, percorsi locali, IP, host, email, URL; struttura ed estensione
  mantenute.
- **Collisioni**: controllo dei nomi generati contro parole chiave e nomi reali.
- **De-anonimizzazione**: formato riconoscibile anche dentro nomi composti inventati dall'IA, case-insensitive, con e
  senza parentesi; report dei token senza corrispondenza.
- **Controllo anti-fuga**: ricerca nell'output dei nomi originali anonimizzati e della blacklist + nuovo parsing di
  validità; copia bloccata finché l'utente non conferma.
- Negli script, senza livello 4, i valori (CF, nomi, importi) restano in chiaro (nei piani di esecuzione no: `val_001`) → possibile avviso leggero su email/CF/IBAN.

## Fasi di sviluppo (confermate)

1. **Motore + test**: parser, classificazione, mappa, anonimizzazione, de-anonimizzazione, controllo anti-fuga. Senza
   interfaccia, verificato con script di esempio.
2. **Interfaccia**: profili cliente, incolla/confronto/copia, de-anonimizzazione, impostazioni (matrice, whitelist,
   blacklist), import dello schema. Design UI Top.
3. **Pacchetto**: cartella portabile self-contained, controllo WebView2, numero di versione, istruzioni per i colleghi.
