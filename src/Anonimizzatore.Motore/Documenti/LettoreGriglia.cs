using System.Text.RegularExpressions;
using Anonimizzatore.Motore.Anonimizzazione;
using Anonimizzatore.Motore.Classificazione;

namespace Anonimizzatore.Motore.Documenti;

/// <summary>
/// Una griglia di SSMS copiata con le intestazioni («Copy with Headers»): righe di celle separate da tabulazioni. L'intestazione dice che cosa c'è
/// nella colonna. Una colonna che non conosciamo può essere una tabella del cliente: i suoi testi diventano valori, numeri e date restano.
/// </summary>
internal static partial class LettoreGriglia
{
    private sealed record Riga(List<(int Inizio, int Fine)> Celle, bool DopoVuota);

    public static bool Riconosce(string testo)
    {
        var righe = testo.Split('\n').Select(r => r.TrimEnd('\r')).Where(r => !string.IsNullOrWhiteSpace(r)).Take(20).ToList();
        if (righe.Count < 2 || !righe[0].Contains('\t') || SqlDinamico.SembraTSql(testo)) return false;
        var celle = righe[0].Split('\t');
        if (celle.Any(c => c.TrimEnd().EndsWith(','))) return false; // l'elenco delle colonne di una tabella, non una griglia
        if (EIntestazione(celle)) return true;
        // Senza intestazioni: più righe con le stesse colonne.
        return !string.IsNullOrWhiteSpace(celle[0]) && celle.Length > 2 && righe.Skip(1).All(r => r.Split('\t').Length == celle.Length && !r.TrimEnd().EndsWith(','));
    }

    public static TestoAPezzi Leggi(string testo)
    {
        var pezzi = new List<(int, int, Campo)>();
        var avvisi = new List<Avviso>();
        var ignote = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var xmlTolti = false;
        (string Nome, Tipo Tipo)[]? colonne = null;

        var delCliente = false;
        foreach (var riga in Righe(testo))
        {
            var valori = riga.Celle.Select(c => testo[c.Inizio..c.Fine]).ToList();
            if ((colonne is null || riga.DopoVuota) && valori.Count > 1 && EIntestazione(valori))
            {
                colonne = Colonne(valori);
                for (var i = 0; i < colonne.Length; i++)
                    if (colonne[i].Tipo == Tipo.Ignota && !SenzaNome().IsMatch(valori[i])) Aggiungi(riga.Celle[i], Campo.Colonna);
                continue;
            }

            for (var i = 0; i < riga.Celle.Count; i++)
            {
                var (inizio, fine) = riga.Celle[i];
                while (inizio < fine && char.IsWhiteSpace(testo[inizio])) inizio++;
                while (fine > inizio && char.IsWhiteSpace(testo[fine - 1])) fine--;
                var valore = testo[inizio..fine];
                var colonna = colonne is not null && colonne.Length == riga.Celle.Count ? colonne[i] : ("", Tipo.Ignota);
                if (valore.Length == 0 || valore == "NULL" || (colonna.Item2 != Tipo.Password && LettoreMessaggi.Fermo(valore))) continue;

                if (Xml().IsMatch(valore))
                {
                    xmlTolti = true;
                    pezzi.Add((inizio, fine, Campo.Sconosciuto));
                    continue;
                }
                if (colonna.Item2 == Tipo.Prosa)
                {
                    var annuncio = LettoreMessaggi.AnnunciaErroreDelCliente(valore);
                    if (delCliente && !annuncio)
                    {
                        pezzi.Add((inizio, fine, Campo.Dato));
                        delCliente = false;
                        continue;
                    }
                    delCliente = annuncio;
                }
                Cella(testo, inizio, fine, colonna.Item2, pezzi);
                if (colonna.Item2 == Tipo.Ignota && colonna.Item1.Length > 0) ignote.Add(colonna.Item1);
            }
        }

        if (colonne is null)
            avvisi.Add(new Avviso("La griglia è senza intestazioni: non so che cosa contengono le colonne, quindi tutti i testi sono diventati val_NNN. In SSMS usa " +
                "«Copy with Headers» (Ctrl+Shift+C).", 1));
        else if (ignote.Count > 0)
            avvisi.Add(new Avviso($"Colonne che non conosco, i loro testi sono diventati val_NNN: {string.Join(", ", ignote.Take(15))}{(ignote.Count > 15 ? "…" : "")}.", 1));
        if (xmlTolti)
            avvisi.Add(new Avviso("Ho tolto l'XML dentro le celle (piani, blocchi). Per far leggere un piano all'IA aprilo in SSMS e incollalo in un altro riquadro."));
        return new TestoAPezzi(testo, pezzi, avvisi);

        void Aggiungi((int Inizio, int Fine) c, Campo campo)
        {
            var grezzo = testo[c.Inizio..c.Fine];
            var inizio = c.Inizio + grezzo.Length - grezzo.TrimStart().Length;
            pezzi.Add((inizio, inizio + grezzo.Trim().Length, campo));
        }
    }

    // --- le celle ---

    private static void Cella(string testo, int inizio, int fine, Tipo tipo, List<(int, int, Campo)> pezzi)
    {
        var valore = testo[inizio..fine];
        if (tipo == Tipo.Password)
        {
            pezzi.Add((inizio, fine, Campo.Password));
            return;
        }
        // [Vendite].[dbo].[Ordini]: lo dicono le parentesi, qualunque sia la colonna.
        if (PiuParti().IsMatch(valore))
        {
            pezzi.Add((inizio, fine, Campo.TabellaRemota));
            return;
        }
        switch (tipo)
        {
            // sp_WhoIsActive avvolge le query: <?query -- ... --?>
            case Tipo.Sql or Tipo.SqlOComando:
                if (tipo == Tipo.SqlOComando && Maiuscole().IsMatch(valore)) return;
                if (Involucro().Match(valore) is { Success: true } m)
                    (inizio, fine) = (inizio + m.Groups["q"].Index, inizio + m.Groups["q"].Index + m.Groups["q"].Length);
                valore = testo[inizio..fine];
                if (SqlDinamico.SembraTSql(valore)) pezzi.Add((inizio, fine, Campo.Sql));
                else if (SqlDinamico.EUnNomeOggetto(valore)) pezzi.Add((inizio, fine, Campo.ProceduraConPunti));
                else if (valore.StartsWith('*')) LettoreMessaggi.Prosa(testo, inizio, fine, pezzi); // *password------
                else pezzi.Add((inizio, fine, Campo.Dato));
                return;
            case Tipo.Prosa:
                LettoreMessaggi.Prosa(testo, inizio, fine, pezzi);
                return;
            case Tipo.TestoLibero:
                if (SqlDinamico.SembraTSql(valore)) pezzi.Add((inizio, fine, Campo.Sql));
                else LettoreMessaggi.Prosa(testo, inizio, fine, pezzi);
                return;
            case Tipo.Attesa:
                // (3219ms)LCK_M_S, (2x: 1/3ms)PAGELATCH_UP:tempdb:1(PFS), CXPACKET:12
                if (AttesaConDatabase().Match(valore) is not { Success: true } a) pezzi.Add((inizio, fine, Campo.Dato));
                else if (a.Groups["d"].Success) pezzi.Add((inizio + a.Groups["d"].Index, inizio + a.Groups["d"].Index + a.Groups["d"].Length, Campo.Database));
                return;
            case Tipo.Fissa:
                if (!Maiuscole().IsMatch(valore) && !ParoleSqlServer.TutteNote(valore)) pezzi.Add((inizio, fine, Campo.Dato));
                return;
            case Tipo.Colonne:
                pezzi.Add((inizio, fine, valore.Contains('[') ? Campo.Espressione : Campo.Colonna));
                return;
            case Tipo.Percorso:
                pezzi.Add((inizio, fine, Infrastruttura.AnalizzatoreInfrastruttura.Posizioni(valore, testoLibero: false).Any() ? Campo.Percorso : Campo.File));
                return;
            case Tipo.Indirizzo:
                if (LettoreMessaggi.SitoPubblico().IsMatch(valore)) return;
                pezzi.Add((inizio, fine, Infrastruttura.AnalizzatoreInfrastruttura.Posizioni(valore, testoLibero: false).Any() ? Campo.Percorso : Campo.Dato));
                return;
            case Tipo.Server when valore is "." or "<local machine>" or "<named pipe>":
                return;
            case Tipo.Tabella when valore.StartsWith('['):
                pezzi.Add((inizio, fine, Campo.TabellaRemota));
                return;
            default:
                // Un nome solo tra parentesi quadre: si lasciano fuori.
                if (tipo != Tipo.Ignota && valore.Length > 2 && valore[0] == '[' && valore.IndexOf(']') == valore.Length - 1) (inizio, fine) = (inizio + 1, fine - 1);
                pezzi.Add((inizio, fine, tipo switch
                {
                    Tipo.Database => Campo.Database,
                    Tipo.Schema => Campo.Schema,
                    Tipo.Tabella => Campo.TabellaConPunti,
                    Tipo.Procedura => Campo.ProceduraConPunti,
                    Tipo.Indice => Campo.Indice,
                    Tipo.Login => Campo.Login,
                    Tipo.Server => Campo.Server,
                    Tipo.Programma => Campo.Programma,
                    Tipo.Job => Campo.Job,
                    Tipo.File => Campo.File,
                    Tipo.Risorsa => Campo.Risorsa,
                    Tipo.Oggetto => Campo.Oggetto,
                    _ => Campo.Dato,
                }));
                return;
        }
    }

    // --- le righe ---

    /// <summary>
    /// Le righe della griglia. SSMS può lasciare gli a capo dentro una cella (il testo di una query): si uniscono righe finché le celle sono quante le
    /// intestazioni.
    /// </summary>
    private static IEnumerable<Riga> Righe(string testo)
    {
        var attese = 0;
        var vuota = true;
        Riga? corrente = null;
        var i = 0;
        while (i < testo.Length)
        {
            var celle = Celle(testo, ref i, out var bianca);
            if (corrente is not null)
            {
                var manca = corrente.Celle.Count < attese;
                // Una riga senza tabulazioni è il seguito dell'ultima cella (o di una in mezzo, se ne mancano ancora).
                if ((manca && corrente.Celle.Count + celle.Count - 1 <= attese) || (celle.Count == 1 && !bianca && attese > 1 && !Conteggio().IsMatch(testo[celle[0].Inizio..celle[0].Fine])))
                {
                    corrente.Celle[^1] = (corrente.Celle[^1].Inizio, celle[0].Fine);
                    corrente.Celle.AddRange(celle.Skip(1));
                    continue;
                }
                yield return corrente;
                corrente = null;
            }
            if (bianca) { vuota = true; continue; }
            if (vuota || attese == 0) attese = celle.Count;
            corrente = new Riga(celle, vuota);
            vuota = false;
        }
        if (corrente is not null) yield return corrente;
    }

    /// <summary>Le celle di una riga; una cella tra virgolette (Excel) può contenere tabulazioni e a capo.</summary>
    private static List<(int Inizio, int Fine)> Celle(string testo, ref int i, out bool bianca)
    {
        var celle = new List<(int, int)>();
        var inizioRiga = i;
        while (true)
        {
            var inizio = i;
            if (i < testo.Length && testo[i] == '"' && FineCellaVirgolette(testo, i) is { } fine)
            {
                celle.Add((inizio + 1, fine));
                i = fine + 1;
            }
            else
            {
                while (i < testo.Length && testo[i] is not ('\t' or '\n')) i++;
                celle.Add((inizio, i > inizio && testo[i - 1] == '\r' ? i - 1 : i));
            }
            if (i < testo.Length && testo[i] == '\r') i++;
            if (i >= testo.Length || testo[i++] == '\n') break;
        }
        bianca = string.IsNullOrWhiteSpace(testo[inizioRiga..Math.Min(i, testo.Length)]);
        return celle;
    }

    private static int? FineCellaVirgolette(string testo, int da)
    {
        for (var i = da + 1; i < testo.Length; i++)
        {
            if (testo[i] != '"') continue;
            if (i + 1 < testo.Length && testo[i + 1] == '"') { i++; continue; }
            return i + 1 == testo.Length || testo[i + 1] is '\t' or '\r' or '\n' ? i : null;
        }
        return null;
    }

    // --- le intestazioni ---

    private enum Tipo
    {
        Ignota, Fissa, Prosa, TestoLibero, Sql, SqlOComando, Attesa, Database, Schema, Tabella, Procedura, Indice, Colonne, Login, Server, Programma, Job, File,
        Percorso, Indirizzo, Risorsa, Oggetto, Password,
    }

    private static bool EIntestazione(IReadOnlyList<string> celle) =>
        celle.All(c => SenzaNome().IsMatch(c) || NomeColonna().IsMatch(c)) && !celle.All(c => LettoreMessaggi.Fermo(c))
        && !celle.Any(c => c.Trim() is "NULL" || (c.Trim().Length > 0 && LettoreMessaggi.Fermo(c) && !Tipi.ContainsKey(Chiave(c))));

    private static (string, Tipo)[] Colonne(IReadOnlyList<string> nomi)
    {
        var chiavi = nomi.Select(Chiave).ToHashSet();
        return [.. nomi.Select(n => (n.Trim(), Chiave(n) switch
        {
            // Una colonna "name" non dice di che cosa: lo dicono le altre.
            "name" when chiavi.Overlaps(["recoverymodeldesc", "compatibilitylevel", "databaseid", "dbsize"]) && !chiavi.Contains("physicalname") => Tipo.Database,
            "name" when chiavi.Contains("physicalname") => Tipo.File,
            "name" when chiavi.Overlaps(["valueinuse", "configvalue", "runvalue"]) => Tipo.Fissa,
            "name" when chiavi.Overlaps(["principalid", "isdisabled", "defaultdatabasename"]) => Tipo.Login,
            "name" when chiavi.Overlaps(["jobid", "lastrunoutcome"]) => Tipo.Job,
            "name" when chiavi.Contains("indexid") => Tipo.Indice,
            "name" => Tipo.Oggetto,
            "text" when chiavi.Contains("processinfo") => Tipo.Prosa, // sp_readerrorlog
            var k when Tipi.TryGetValue(k, out var t) => t,
            _ => NomiParlanti.Da(n.Trim()) switch
            {
                Contenuto.Password => Tipo.Password,
                Contenuto.Database => Tipo.Database,
                Contenuto.Server => Tipo.Server,
                Contenuto.Schema => Tipo.Schema,
                Contenuto.Login => Tipo.Login,
                Contenuto.Job => Tipo.Job,
                _ => Tipo.Ignota,
            },
        }))];
    }

    private static string Chiave(string nome) => string.Concat(nome.Where(char.IsLetterOrDigit)).ToLowerInvariant();

    private static readonly Dictionary<string, Tipo> Tipi = Costruisci(
        (Tipo.Database, "databasename dbname database db defaultdatabasename referenceddatabasename nomedatabase"),
        (Tipo.Schema, "schemaname schema tableschema"),
        (Tipo.Tabella, "tablename objectname object table fullobjectname fulltablename viewname parentobject referencedtable referencedentityname tabella nometabella schematablename"),
        (Tipo.Procedura, "procedurename procname storedprocedure modulename triggername functionname querytypeprocedure"),
        (Tipo.Indice, "indexname constraintname statisticsname statname statsname index"),
        (Tipo.Colonne, "columnname equalitycolumns inequalitycolumns includedcolumns indexcolumns keycolumns keycolumnnames includecolumnnames"),
        (Tipo.Login, "loginname login username ntusername originalloginname owner ownername jobowner principalname grantee grantor membername member loginuser"),
        (Tipo.Server, "hostname servername server instance machinename replicaservername primaryreplica host computername sqlinstance"),
        (Tipo.Programma, "programname clientappname applicationname program appname"),
        (Tipo.Job, "jobname job"),
        (Tipo.File, "logicalname logicalfilename logicalfile"),
        (Tipo.Percorso, "physicalname filename physicaldevicename path filepath backupfile backuppath outputfile outputfilename volumemountpoint drive"),
        (Tipo.Indirizzo, "url moreinfo readmore helplink clientnetaddress localnetaddress endpointurl email emailaddress"),
        (Tipo.Risorsa, "waitresource resourcedescription"),
        (Tipo.Attesa, "waitinfo"),
        (Tipo.Sql, "sqltext sqlcommand querytext querysqltext batchtext statementtext commandtext definition query inputbuffer eventinfo statement parentquery outercommand sqlstatement tsql createtsql droptsql"),
        (Tipo.SqlOComando, "command cmd"),
        (Tipo.TestoLibero, "text"),
        (Tipo.Prosa, "details detail message messages description finding findings findingsgroup finding1 errormessage logtext messagetext howtostopit warnings warning " +
                     "lastrunmessage lastoutcomemessage"),
        (Tipo.Fissa, "status state statedesc statusdesc waittype lastwaittype waitcategory blkby recoverymodel recoverymodeldesc typedesc type indextype indextypedesc transactionisolationlevel " +
                     "edition productversion productlevel version collation collationname lockmode requestmode requeststatus requesttype resourcetype locktype clerktype memoryclerktype " +
                     "cacheobjtype objtype objecttype availabilitymode availabilitymodedesc failovermode failovermodedesc synchronizationstatedesc synchronizationhealthdesc " +
                     "roledesc connectedstatedesc operationalstatedesc recoveryhealthdesc backuptype runstatus lastrunoutcome datacompression datacompressiondesc category processinfo " +
                     "datatype logreusewaitdesc useraccessdesc pageverifyoptiondesc severity priority querytype isolationlevel authscheme nettransport protocoltype encryptoption " +
                     "permissionname classdesc runstatusdesc sessionid spid requestid databaseid dbid objectid indexid configurationname optionname subsystem edtion filetype filetypedesc " +
                     "cputime cpu reads writes physicalreads logicalreads duration elapsedtime starttime endtime logintime collectiontime lastbatch opentrancount percentcomplete " +
                     "tempdballocations tempdbcurrent usedmemory blockingsessionid blockedsessioncount diskio checkid ddhhmmssmss logdate rundate runtime waitingtaskscount waittimems " +
                     "maxwaittimems signalwaittimems userseeks userscans userlookups userupdates pagecount rowcount rows avgfragmentationinpercent sizemb queryplan queryplanfiltered locks " +
                     "additionalinfo tranloginfo recoverymodeltype id value valueinuse minimum maximum configvalue runvalue countername"));

    private static Dictionary<string, Tipo> Costruisci(params (Tipo Tipo, string Nomi)[] righe)
    {
        var d = new Dictionary<string, Tipo>(StringComparer.Ordinal);
        foreach (var (tipo, nomi) in righe)
            foreach (var n in nomi.Split(' ')) d.TryAdd(n, tipo);
        return d;
    }

    [GeneratedRegex(@"^\s*\((?:No column name|Nessun nome (?:di )?colonna)\)\s*$|^\s*dd hh:mm:ss\.mss\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex SenzaNome();

    [GeneratedRegex(@"^\s*[\p{L}_@#%][^\t\r\n=;'""\\]{0,127}$")]
    private static partial Regex NomeColonna();

    [GeneratedRegex(@"^<\??[\p{L}_](?!\w*\s*--)", RegexOptions.Singleline)]
    private static partial Regex Xml();

    [GeneratedRegex(@"^<\?query\s+--\s*(?<q>.*?)\s*(?:--)?\?>$", RegexOptions.Singleline)]
    private static partial Regex Involucro();

    [GeneratedRegex(@"^\[[^\]\r\n]+\](?:\.{1,2}\[[^\]\r\n]+\])+$")]
    private static partial Regex PiuParti();

    // Tipi di attesa e comandi: LCK_M_S, BACKUP DATABASE, AWAITING COMMAND. Con lo spazio solo se le parole sono di SQL Server.
    [GeneratedRegex(@"^(?:[A-Z]+(?:_[A-Z0-9]+)+|(?:AWAITING|SELECT|INSERT|UPDATE|DELETE|MERGE|EXECUTE|BACKUP|RESTORE|CREATE|ALTER|DROP|DBCC|KILLED|CONDITIONAL|WAITFOR|TASK|LAZY|LOG|LOCK|SIGNAL|CHECKPOINT|TRACE|BRKR|UNKNOWN|DB|XE|RECOVERY|GHOST|RESOURCE)(?: [A-Z/]+){0,3})$")]
    private static partial Regex Maiuscole();

    [GeneratedRegex(@"^(?:\((?:\d+x: )?[\d/]+ ?ms\))?[A-Z][A-Z0-9_]*(?::(?<d>[^:]+):[\d*]+\([\w*]+\)|:\d+)?$")]
    private static partial Regex AttesaConDatabase();

    [GeneratedRegex(@"^\s*\(\d+ \p{L}+ \p{L}+\)\s*$|^\s*(?:Completion time|Ora di completamento)")]
    private static partial Regex Conteggio();
}
