using System.Text.RegularExpressions;
using Anonimizzatore.Motore.Classificazione;

namespace Anonimizzatore.Motore.Documenti;

/// <summary>
/// Il testo che SQL Server scrive per le persone: ERRORLOG, storico dei job, messaggi di errore, <c>STATISTICS IO</c>, <c>DBCC</c>, <c>BACKUP</c>.
/// Non ha una grammatica, quindi si ragiona al contrario: resta in chiaro solo ciò che si sa essere di SQL Server (<see cref="ParoleSqlServer"/>,
/// numeri, date). Un nome tra apici, virgolette o parentesi quadre prende il ruolo dalla parola che lo precede (<c>database 'Vendite'</c>,
/// <c>nella tabella "dbo.Ordini"</c>); una parola sconosciuta senza niente davanti diventa un valore.
/// </summary>
internal static partial class LettoreMessaggi
{
    /// <summary>Vero se le prime righe hanno la forma di un messaggio di SQL Server.</summary>
    public static bool Riconosce(string testo)
    {
        // Un messaggio può iniziare con una parola del T-SQL (BACKUP DATABASE successfully processed...), quindi la prima riga decide da sola. Le righe
        // dopo contano solo se il testo non sembra uno script: un commento può citare un errore.
        var righe = Righe().Matches(testo).Where(m => !string.IsNullOrWhiteSpace(m.Value)).Select(m => m.Value).Take(60).ToList();
        if (righe.Count == 0) return false;
        return Firma().IsMatch(righe[0])
            || (!Anonimizzazione.SqlDinamico.SembraTSql(testo) && !LettoreGriglia.Riconosce(testo) && righe.Any(r => Firma().IsMatch(r)));
    }

    public static TestoAPezzi Leggi(string testo)
    {
        var pezzi = new List<(int, int, Campo)>();
        var delCliente = false; // il testo dopo un errore 50000 o più l'ha scritto il cliente (RAISERROR, THROW)
        foreach (Match r in Righe().Matches(testo))
        {
            var (inizio, fine) = (r.Index, r.Index + r.Length);
            if (string.IsNullOrWhiteSpace(r.Value))
            {
                delCliente = false;
                continue;
            }

            var prefisso = InizioRegistro().Match(r.Value).Length; // data, ora e processo dell'ERRORLOG
            var corpo = r.Value[prefisso..];
            if (NumeroErrore().IsMatch(corpo))
            {
                delCliente = AnnunciaErroreDelCliente(corpo);
                Prosa(testo, inizio + prefisso, fine, pezzi);
                continue;
            }
            if (delCliente && !Firma().IsMatch(corpo) && !MessaggioDopoErrore().IsMatch(corpo))
            {
                var da = inizio + prefisso + corpo.Length - corpo.TrimStart().Length;
                pezzi.Add((da, da + corpo.Trim().Length, Campo.Dato));
                if (prefisso > 0) delCliente = false;
                continue;
            }
            delCliente = false;
            Prosa(testo, inizio + prefisso, fine, pezzi);
        }

        List<Avviso> avvisi = [];
        if (Tratteggio().Match(testo) is { Success: true } t)
            avvisi.Add(new Avviso("Qui dentro c'è il risultato di una query in formato testo: le parole che conosco restano in chiaro anche se sono dati. " +
                "Meglio usare «Results to Grid» in SSMS e copiare la griglia con le intestazioni.", testo.AsSpan(0, t.Index).Count('\n') + 1));
        return new TestoAPezzi(testo, pezzi, avvisi);
    }

    // --- una riga (o una cella con una frase dentro) ---

    /// <summary>Divide in pezzi il tratto [<paramref name="da"/>, <paramref name="a"/>) di <paramref name="testo"/>.</summary>
    public static void Prosa(string testo, int da, int a, List<(int, int, Campo)> pezzi)
    {
        if (a <= da) return;
        var tratto = testo[da..a];
        var presi = new List<(int Inizio, int Fine, Campo? Campo)>(); // Campo null = lasciare com'è
        bool Prendi(Group g, Campo? campo) => PrendiTratto(g.Index, g.Index + g.Length, campo);
        bool PrendiTratto(int inizio, int fine, Campo? campo)
        {
            if (fine <= inizio || presi.Any(p => inizio < p.Fine && fine > p.Inizio)) return false;
            presi.Add((inizio, fine, campo));
            return true;
        }

        // Una password scritta in un messaggio non deve finire nemmeno nella mappa.
        foreach (Match m in Segreto().Matches(tratto))
            if (!ParoleSqlServer.TutteNote(m.Groups["v"].Value) || m.Groups["u"].Success) Prendi(m.Groups["v"], Campo.Password);
        foreach (Match m in SitoPubblico().Matches(tratto)) Prendi(m, null);
        foreach (Match m in Guid().Matches(tratto)) Prendi(m, null);

        // Msg 2627, Level 14, State 1, Server SRV01, Procedure dbo.usp_Inserisci, Line 2
        if (Intestazione().Match(tratto) is { Success: true } h)
        {
            if (h.Groups["s"].Success) Prendi(h.Groups["s"], Campo.Server);
            if (h.Groups["p"].Success) Prendi(h.Groups["p"], Campo.ProceduraConPunti);
        }

        // Job Name<tab>Carico notturno
        if (Etichetta().Match(tratto) is { Success: true } e && !Fermo(e.Groups["v"].Value))
        {
            var campo = e.Groups["k"].Value.ToLowerInvariant() switch
            {
                "job name" or "nome processo" => Campo.Job,
                "server" => Campo.Server,
                _ => Campo.Dato,
            };
            Prendi(e.Groups["v"], campo);
        }
        if (StoricoJob().Match(tratto) is { Success: true } j) Prendi(j.Groups["v"], Campo.Job);
        foreach (Match m in PianoOPassaggio().Matches(tratto)) Prendi(m.Groups["v"], Campo.Dato);

        // The duplicate key value is (Rossi, 12): sono dati, anche se sono parole comuni.
        if (Chiave().Match(tratto) is { Success: true } c)
            foreach (Match v in ValoreDiChiave().Matches(c.Groups["v"].Value))
                PrendiTratto(c.Groups["v"].Index + v.Index, c.Groups["v"].Index + v.Index + v.Length, Fermo(v.Value) ? null : Campo.Dato);

        foreach (Match m in TraVirgolette().Matches(tratto))
        {
            var g = m.Groups["a"].Success ? m.Groups["a"] : m.Groups["v"];
            Prendi(g, CampoNome(g.Value, tratto[..m.Index], tratto[(m.Index + m.Length)..]));
        }

        // [Vendite].[dbo].[Ordini], [Vendite]: un nome; [CLIENT: ...], [1:1], [SQLSTATE 23000]: no.
        foreach (Match m in TraParentesi().Matches(tratto))
        {
            if (m.Groups["piu"].Success) Prendi(m, Campo.TabellaRemota);
            else if (PercorsoIntero().IsMatch(m.Groups["v"].Value)) Prendi(m.Groups["v"], Campo.Percorso);
            else if (m.Groups["v"] is var g && !Fermo(g.Value) && !g.Value.Contains(':') && !g.Value.Contains('<')
                     && (!g.Value.Trim().Contains(' ') || Ruolo(tratto[..m.Index]) is not null))
                Prendi(g, CampoNome(g.Value, tratto[..m.Index], tratto[(m.Index + m.Length)..]));
        }

        foreach (var (inizio, fine) in Infrastruttura.AnalizzatoreInfrastruttura.Posizioni(tratto)) PrendiTratto(inizio, fine, Campo.Percorso);

        // Database: Vendite, Executed as user: DOM\utente. Dopo i due punti c'è un nome anche se è una parola comune.
        foreach (Match m in DopoDuePunti().Matches(tratto))
            if (!Fermo(m.Groups["v"].Value) && m.Groups["v"].Value is not "Msg")
                Prendi(m.Groups["v"], CampoNome(m.Groups["v"].Value, m.Groups["k"].Value, ""));

        foreach (Match m in DominioUtente().Matches(tratto))
            Prendi(m, Ruolo(tratto[..m.Index]) == Campo.Server ? Campo.Server : Campo.Login);

        // Tutte le altre parole: quelle che SQL Server non usa.
        foreach (Match m in Parola().Matches(tratto))
            if (!ParoleSqlServer.TutteNote(m.Value))
                Prendi(m, PrecedenteVicina().Match(tratto[..m.Index]) is { Success: true } p ? CampoNome(m.Value, p.Value, "")
                    : m.Value.StartsWith("dbo.", StringComparison.OrdinalIgnoreCase) ? Campo.TabellaConPunti : Campo.Dato);

        // Ciò che sta in mezzo resta, salvo i nomi già noti e la blacklist.
        var ultimo = 0;
        foreach (var p in presi.OrderBy(p => p.Inizio).Append((tratto.Length, tratto.Length, null)))
        {
            if (tratto.AsSpan(ultimo, p.Inizio - ultimo).ContainsAnyInRange('A', 'z') || tratto[ultimo..p.Inizio].Any(char.IsLetter))
                pezzi.Add((da + ultimo, da + p.Inizio, Campo.Prosa));
            if (p.Campo is { } campo) pezzi.Add((da + p.Inizio, da + p.Fine, campo));
            ultimo = p.Fine;
        }
    }

    /// <summary>Che cos'è un nome messo in evidenza, dalle parole che ha intorno; <c>null</c> se può restare com'è.</summary>
    private static Campo? CampoNome(string nome, string prima, string dopo)
    {
        if (Fermo(nome)) return null;
        if (Infrastruttura.AnalizzatoreInfrastruttura.Posizioni(nome, testoLibero: false).Any()) return Campo.Percorso;
        var ruolo = Ruolo(prima) ?? (ParolaDopo().Match(dopo) is { Success: true } d ? Ruolo(d.Value) : null);

        if (nome.StartsWith('@') && !nome.Contains(' ')) return Campo.Colonna; // una variabile: la riconosce la chiocciola
        if (nome.Contains('\\') && ruolo != Campo.Server) return Campo.Login;
        return ruolo switch
        {
            // Opzioni e parole chiave ('max degree of parallelism', 'FROM'): di SQL Server, se le parole sono le sue.
            Campo.Tecnico => ParoleSqlServer.TutteNote(nome) ? null : Campo.Dato,
            Campo.TabellaConPunti when Interna().IsMatch(nome) => null,
            null => Interna().IsMatch(nome) || (StatoMaiuscolo().IsMatch(nome) && ParoleSqlServer.Nota(nome)) ? null : nome.Contains('.') && !nome.Contains(' ') && nome.Split('.') is { Length: 2 or 3 } parti && parti.All(x => x.Length > 0 && !char.IsAsciiDigit(x[0]))
                && !LibreriaOFile().IsMatch(nome) ? Campo.TabellaConPunti : LibreriaOFile().IsMatch(nome) && ParoleSqlServer.TutteNote(nome) ? null : Campo.Dato,
            _ => ruolo,
        };
    }

    /// <summary>Vero se è la riga che annuncia un errore scritto dal cliente (<c>RAISERROR</c>, <c>THROW</c>: numero da 50000 in su).</summary>
    public static bool AnnunciaErroreDelCliente(string riga) =>
        NumeroErrore().Match(riga) is { Success: true } m && int.TryParse(m.Groups["n"].Value, out var n) && n >= 50000;

    /// <summary>Numeri, date, sì/no, NULL: niente da nascondere.</summary>
    public static bool Fermo(string valore) => ValoreFermo().IsMatch(valore);

    /// <summary>L'ultima parola di <paramref name="prima"/> che dice che cosa viene dopo, tra le più vicine della stessa frase.</summary>
    private static Campo? Ruolo(string prima)
    {
        // Le parole vicine, dalla più vicina; una frase finita o un altro nome tra virgolette chiudono la ricerca.
        var vicine = Vicine().Match(prima).Value;
        foreach (Match m in SoloLettere().Matches(vicine).Reverse().Take(6))
            if (Ruoli.TryGetValue(m.Value, out var campo))
                return campo == Campo.Server && vicine[..m.Index].TrimEnd().EndsWith("entità", StringComparison.OrdinalIgnoreCase) ? Campo.Login : campo; // server principal
        return null;
    }

    private static readonly Dictionary<string, Campo> Ruoli = Costruisci(
        (Campo.Database, "database db databases dbname"),
        (Campo.TabellaConPunti, "table tabella tables object oggetto objects view vista scanning results risultati"),
        (Campo.ProceduraConPunti, "procedure procedura module modulo function funzione trigger"),
        (Campo.Indice, "constraint vincolo index indice statistics statistiche key chiave"),
        (Campo.Colonna, "column colonna parameter parametro variable variabile"),
        (Campo.Login, "login user utente principal entità accesso owner proprietario account"),
        (Campo.RuoloDb, "role ruolo"),
        (Campo.Server, "server instance istanza computer host replica node nodo machine"),
        (Campo.Schema, "schema"),
        (Campo.Job, "job processo"),
        (Campo.File, "file"),
        (Campo.GruppoDisponibilita, "group gruppo disponibilità"),
        (Campo.Oggetto, "certificate certificato credential credenziale endpoint assembly filegroup partition partizione sequence sequenza queue coda session sessione alert operator"),
        (Campo.Tecnico, "option opzione setting impostazione keyword function type tipo hint language lingua error topic argomento"),
        (Campo.Dato, "value valore near step"));

    private static Dictionary<string, Campo> Costruisci(params (Campo Campo, string Parole)[] righe)
    {
        var d = new Dictionary<string, Campo>(StringComparer.OrdinalIgnoreCase);
        foreach (var (campo, parole) in righe)
            foreach (var p in parole.Split(' ')) d.TryAdd(p, campo);
        return d;
    }

    // --- forme ---

    // Con l'uguale è sempre una password; con i due punti può essere una frase ("Reason: Password: did not match").
    [GeneratedRegex(@"(?<![\p{L}])(?:password|passwd|pwd|secret)\s*(?:(?<u>=)|:)\s*(?<v>'[^']*'|""[^""]*""|[^\s,;)]+)|\s-P\s*(?<u>)(?<v>\S+)", RegexOptions.IgnoreCase)]
    private static partial Regex Segreto();

    // Gli stati fra virgolette: "SECONDARY", "RESOLVING".
    [GeneratedRegex(@"^[A-Z_]+$")]
    private static partial Regex StatoMaiuscolo();

    [GeneratedRegex(@"[^\r\n]+|(?<=\n)(?=\r?\n)")]
    private static partial Regex Righe();

    // Le righe che solo SQL Server scrive.
    [GeneratedRegex(@"^\s*(?:\d{4}-\d\d-\d\d \d\d:\d\d:\d\d[.,]\d+\s+(?:Server|spid\d+s?|Logon|Backup|Accesso)\s|(?:Msg|Messaggio) \d+, (?:Level|Livello) \d+|" +
                    @"(?:Table|Tabella) '[^']*'\. (?:Scan count|Conteggio)|\(\d+ (?:rows? affected|righe interessate|riga interessata|rows?)\)|" +
                    @"\((?:interessate|interessata|Righe interessate:?) ?\d+|SQL Server (?:Execution Times|parse and compile time)|Tempo di (?:esecuzione|analisi e compilazione) (?:di )?SQL Server|" +
                    @"Date\t+\S|Data\t+\d|Log\t+\S|Executed as user: |Eseguito come utente: |Error: \d+, Severity: \d+|DBCC (?:results for|execution completed|\w+ scanning)|" +
                    @"Risultati DBCC|Esecuzione DBCC|Processed \d+ pages for|Elaborate \d+ pagine|(?:BACKUP|RESTORE) (?:DATABASE|LOG)\b.* (?:successfully processed|elaborat)|" +
                    @"CHECKDB found \d+|Changed database context to '|Il contesto di database è stato|Configuration option '|Warning: Null value is|Completion time: \d|Ora di completamento: \d)",
        RegexOptions.IgnoreCase)]
    private static partial Regex Firma();

    [GeneratedRegex(@"^\d{4}-\d\d-\d\d \d\d:\d\d:\d\d[.,]\d+\s+(?:Server|spid\d+s?|Logon|Backup|Accesso)\s+", RegexOptions.IgnoreCase)]
    private static partial Regex InizioRegistro();

    [GeneratedRegex(@"^\s*(?:(?:Msg|Messaggio) (?<n>\d+), |(?:Error|Errore): (?<n>\d+), )", RegexOptions.IgnoreCase)]
    private static partial Regex NumeroErrore();

    [GeneratedRegex(@"^\s*(?:The statement has been terminated|L'istruzione è stata interrotta|Completion time|Ora di completamento)", RegexOptions.IgnoreCase)]
    private static partial Regex MessaggioDopoErrore();

    [GeneratedRegex(@"^\s*(?:Msg|Messaggio) \d+, \p{L}+ \d+, \p{L}+ \d+(?:, Server (?<s>.+?))?(?:, Procedur[ea] (?<p>.+?))?, (?:Line|Riga) \d+", RegexOptions.IgnoreCase)]
    private static partial Regex Intestazione();

    [GeneratedRegex(@"^(?<k>Job Name|Nome processo|Server|Step Name|Nome passaggio|Operator Emailed|Operator Net sent|Operator Paged|Source|Origine)[ \t]*\t[ \t]*(?<v>\S.*?)\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex Etichetta();

    [GeneratedRegex(@"(?:Job History|Cronologia process[oi]) \((?<v>.+)\)", RegexOptions.IgnoreCase)]
    private static partial Regex StoricoJob();

    // The Job was invoked by Schedule 12 (Notturna). The last step to run was step 2 (Carico ordini).
    [GeneratedRegex(@"\b(?:schedule|step|pianificazione|passaggio) \d+ \((?<v>[^()]+)\)", RegexOptions.IgnoreCase)]
    private static partial Regex PianoOPassaggio();

    [GeneratedRegex(@"(?:key value is|Truncated value:|chiave duplicata:?|chiave duplicata è|Valore troncato:?) \((?<v>.*)\)", RegexOptions.IgnoreCase)]
    private static partial Regex Chiave();

    [GeneratedRegex(@"[^\s,<>](?:[^,<>]*[^\s,<>])?")]
    private static partial Regex ValoreDiChiave();

    // Un apice dentro una parola (l'istruzione, doesn't) non apre niente; uno seguito da una lettera ('L'Aquila') non chiude.
    [GeneratedRegex(@"(?<![\p{L}\p{N}])'(?<a>(?:[^'\r\n]|'(?=[\p{L}\p{N}]))+?)'(?![\p{L}\p{N}])|""(?<v>[^""\r\n]+)""")]
    private static partial Regex TraVirgolette();

    [GeneratedRegex(@"(?<piu>\[[^\[\]\r\n]+\](?:\.{1,2}\[[^\[\]\r\n]+\])+)|\[(?<v>[^\[\]\r\n]+)\]")]
    private static partial Regex TraParentesi();

    [GeneratedRegex(@"^(?:[A-Za-z]:\\|\\\\|/\w+/)")]
    private static partial Regex PercorsoIntero();

    [GeneratedRegex(@"\b(?<k>database|table|login|user|utente|server|job|tabella|procedure|object)\s*:\s*(?![\d'""\[({])(?<v>[^\s,;]+?)(?=\.?(?:[\s,;]|$))", RegexOptions.IgnoreCase)]
    private static partial Regex DopoDuePunti();

    [GeneratedRegex(@"(?<![\p{L}\p{N}_\\\-:.])[\p{L}\p{N}_\-]+(?: (?:AUTHORITY|SERVICE))?\\[\p{L}\p{N}_\-$]+(?:\.[\p{L}\p{N}_\-$]+)*")]
    private static partial Regex DominioUtente();

    [GeneratedRegex(@"[\p{L}\p{N}_#@$]+(?:[.\-][\p{L}\p{N}_#@$]+)*")]
    private static partial Regex Parola();

    [GeneratedRegex(@"\b\p{L}+[:\s]+$")]
    private static partial Regex PrecedenteVicina();

    [GeneratedRegex(@"[^.;'""\]\r\n]*(?:\.(?!\s)[^.;'""\]\r\n]*)*['""\[(\s:]*$")]
    private static partial Regex Vicine();

    [GeneratedRegex(@"^\s*\p{L}+")]
    private static partial Regex ParolaDopo();

    [GeneratedRegex(@"\p{L}+")]
    private static partial Regex SoloLettere();

    [GeneratedRegex(@"^(?:Worktable|Workfile)$", RegexOptions.IgnoreCase)]
    private static partial Regex Interna();

    [GeneratedRegex(@"^[\w\-]+\.(?:dll|exe)$", RegexOptions.IgnoreCase)]
    private static partial Regex LibreriaOFile();

    [GeneratedRegex(@"\{?\b[0-9A-Fa-f]{8}-(?:[0-9A-Fa-f]{4}-){3}[0-9A-Fa-f]{12}\b\}?")]
    private static partial Regex Guid();

    [GeneratedRegex(@"https?://(?:[\w\-]+\.)*(?:brentozar\.com|firstresponderkit\.org|microsoft\.com|sqlskills\.com|whoisactive\.com|erikdarling\.com|aka\.ms|github\.com/(?:BrentOzarULTD|amachanic|erikdarlingdata))(?:/[\w\-./?=&#%]*)?(?<![.,])", RegexOptions.IgnoreCase)]
    internal static partial Regex SitoPubblico();

    [GeneratedRegex(@"^\s*(?:|NULL|true|false|yes|no|s[iì]|on|off|\p{L}|-+|\{?[0-9A-F]{8}-(?:[0-9A-F]{4}-){3}[0-9A-F]{12}\}?|0x[0-9A-F]*|" +
                    @"(?=[^\d]*\d)[-+(]?\d[\d.,:/ %)+\-]*(?:T\d\d:\d\d(?::\d\d(?:\.\d+)?)?Z?)?(?:[ ]?(?:AM|PM|ms|sec|s|[KMGT]B|%))?|" +
                    @"(?:Jan|Feb|Mar|Apr|May|Jun|Jul|Aug|Sep|Oct|Nov|Dec|Gen|Mag|Giu|Lug|Ago|Set|Ott|Dic)\s+\d{1,2}\s+\d{4}(?:\s+\d{1,2}:\d\d(?::\d\d(?:[.:]\d+)?)?\s*(?:AM|PM)?)?)\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex ValoreFermo();

    [GeneratedRegex(@"^-{2,}(?:[ \t]+-{2,})*[ \t]*\r?$", RegexOptions.Multiline)]
    private static partial Regex Tratteggio();
}
