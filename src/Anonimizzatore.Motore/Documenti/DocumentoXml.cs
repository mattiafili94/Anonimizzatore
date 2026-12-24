using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Anonimizzatore.Motore.Anonimizzazione;
using Anonimizzatore.Motore.Classificazione;
using Anonimizzatore.Motore.Infrastruttura;
using Anonimizzatore.Motore.Lettura;
using Anonimizzatore.Motore.Mappa;
using Anonimizzatore.Motore.Profili;
using Anonimizzatore.Motore.SchemaDb;

namespace Anonimizzatore.Motore.Documenti;

/// <summary>Un pezzo di T-SQL di un documento, da anonimizzare con il motore degli script.</summary>
internal sealed class Frammento(AnonimizzatoreScript.TestoSql testo)
{
    public AnonimizzatoreScript.TestoSql Testo { get; } = testo;
    public ScriptAnonimizzato? Esito { get; set; }
}

/// <summary>
/// Un piano di esecuzione (showplan XML), oppure il risultato di Query Store, che è un elenco di testi, tempi e piani. La struttura, gli operatori, i costi e i conteggi restano identici: cambiano solo nomi, testi
/// delle query e valori, con le stesse regole del profilo che valgono per gli script (<see cref="DecisoreNomi"/>).
/// </summary>
internal sealed partial class DocumentoXml
{
    private readonly MappaCliente _mappa;
    private readonly DecisoreNomi _decisore;
    private readonly SchemaDatabase? _schema;
    private Conoscenza _conoscenza = new();
    private readonly TerminiNelleStringhe? _termini; // solo griglie e messaggi
    private readonly List<CampoTrovato> _campi = [];
    private readonly HashSet<string> _database = new(NomeSql.Confronto);
    private readonly HashSet<string> _tabelle = new(NomeSql.Confronto);
    private readonly HashSet<string> _tabelleCliente = new(NomeSql.Confronto); // quelle scritte con il loro database
    private readonly Dictionary<string, TestoQuery> _query = new(StringComparer.Ordinal);

    private sealed record CampoTrovato(XObject Nodo, Campo Campo, int Riga)
    {
        /// <summary>L'elemento che ha l'attributo, o che contiene il testo.</summary>
        public XElement Elemento => Nodo.Parent!;

        public string Valore
        {
            get => Nodo is XAttribute a ? a.Value : ((XText)Nodo).Value;
            set
            {
                if (Nodo is XAttribute a) a.Value = value;
                else ((XText)Nodo).Value = value;
            }
        }

        /// <summary>Come chiamarlo in un avviso: l'attributo, il campo dell'evento o l'elemento.</summary>
        public string Nome => Nodo is XAttribute a ? a.Name.LocalName
            : Elemento.Parent?.Name.LocalName is "data" or "action" && Elemento.Parent.Attribute("name") is { } n ? n.Value
            : Elemento.Name.LocalName;
    }

    /// <summary>Il testo di una query: la dichiarazione dei parametri che SQL Server può metterle davanti, e la query.</summary>
    private sealed record TestoQuery(Frammento? Parametri, bool ParametriIllegibili, Frammento Query, bool Tagliata);

    public DocumentoXml(XDocument documento, Profilo profilo, MappaCliente mappa, SchemaDatabase? schema)
    {
        Documento = documento;
        _mappa = mappa;
        _decisore = new DecisoreNomi(profilo, mappa);
        _schema = schema;

        // Commenti e istruzioni di elaborazione non fanno parte di un piano: qualcuno può averci scritto di tutto.
        documento.DescendantNodes().Where(n => n is XComment or XProcessingInstruction).ToList().ForEach(n => n.Remove());

        foreach (var (nodo, campo, valore) in CampiDocumento.Elenca(documento))
        {
            _campi.Add(new CampoTrovato(nodo, campo, ((IXmlLineInfo)nodo).LineNumber));
            if (campo == Campo.Sql && !_query.ContainsKey(valore)) _query[valore] = LeggiQuery(valore);
        }
    }

    /// <summary>
    /// Griglie e messaggi: non sono XML, ma i loro pezzi (vedi <see cref="Pezzo"/>) si trattano come i campi di un documento, con le stesse regole.
    /// </summary>
    public DocumentoXml(TestoAPezzi testo, Profilo profilo, MappaCliente mappa, SchemaDatabase? schema)
    {
        Documento = new XDocument(new XElement("testo"));
        _mappa = mappa;
        _decisore = new DecisoreNomi(profilo, mappa);
        _schema = schema;
        _termini = new TerminiNelleStringhe(profilo, mappa);
        foreach (var p in testo.Pezzi)
        {
            var valore = testo.Valore(p);
            var nodo = new XText(valore);
            Documento.Root!.Add(new XElement("p", nodo));
            _campi.Add(new CampoTrovato(nodo, p.Campo, p.Riga));
            if (p.Campo == Campo.Sql && !_query.ContainsKey(valore)) _query[valore] = LeggiQuery(valore);
            // Qui un nome tutto maiuscolo è una tabella del cliente: le tabelle interne le toglie già chi legge il testo.
            if (p.Campo is Campo.TabellaConPunti or Campo.Tabella) _tabelleCliente.Add(DividiPunti(valore)[^1]);
        }
    }

    public XDocument Documento { get; }

    /// <summary>I campi, nell'ordine del testo.</summary>
    public IEnumerable<string> Valori => _campi.Select(c => c.Valore);

    public IEnumerable<Frammento> Frammenti =>
        _query.Values.SelectMany(q => q.Parametri is null ? [q.Query] : new[] { q.Parametri, q.Query });

    // --- passo 1: i nomi ---

    // Campi che sono un nome. Gli altri sono tecnici, oppure testi che di nomi ne contengono.
    private static bool EUnNome(Campo campo) => campo is not (Campo.Tecnico or Campo.Sconosciuto or Campo.Sql or Campo.Espressione or Campo.TipoDato
        or Campo.Programma or Campo.Transazione or Campo.Risorsa or Campo.Messaggio or Campo.Dato or Campo.Percorso or Campo.Password or Campo.Prosa);

    // Scritti senza parentesi quadre: uno spazio o un trattino fanno parte del nome.
    private static bool SenzaParentesi(Campo campo) =>
        campo is Campo.TabellaConPunti or Campo.ProceduraConPunti or Campo.Modulo or Campo.Login or Campo.Sessione
            or Campo.File or Campo.Job or Campo.RuoloDb or Campo.GruppoDisponibilita;

    public IEnumerable<string> NomiVeri() => _campi.Where(c => EUnNome(c.Campo))
        .SelectMany(c => SenzaParentesi(c.Campo) ? DividiPunti(c.Valore) : EspressionePiano.Dividi(c.Valore).Select(p => p.Nome));

    /// <summary>I nomi dei campi entrano nella mappa prima di leggere le query: così si riconoscono anche in una query tagliata.</summary>
    public void RegistraNomi()
    {
        _conoscenza = Conoscenza.Da(_mappa);
        if (_schema is not null) AnonimizzatoreScript.SeminaSchema(_schema, _conoscenza, _mappa);

        foreach (var c in _campi)
        {
            var elemento = c.Elemento;
            switch (c.Campo)
            {
                case Campo.Database:
                    _database.Add(NomeSql.Normalizza(c.Valore));
                    break;
                case Campo.Tabella:
                    var nome = NomeSql.Normalizza(c.Valore);
                    _tabelle.Add(nome);
                    if (elemento.Attribute("Database") is not null) _tabelleCliente.Add(nome);
                    // Una funzione che restituisce una tabella sta in un campo Table: lo dice l'operatore che la contiene.
                    if (elemento.Parent?.Name.LocalName == "TableValuedFunction" && elemento.Attribute("Database") is not null && _conoscenza.RuoloNoto(nome) is null)
                        _conoscenza.Dichiara(nome, Ruolo.Funzione);
                    break;
                case Campo.Colonna when elemento.Attribute("ParameterDataType") is { } tipo:
                    _conoscenza.DichiaraTipo(Ruolo.Variabile, NomeSql.Normalizza(c.Valore), tipo.Value);
                    break;
            }
        }

        // Prima i nomi completi: Vendite.dbo.usp_Calcola dice più del solo usp_Calcola.
        foreach (var c in _campi.Where(c => EUnNome(c.Campo) && c.Campo is not (Campo.Indice or Campo.Alias or Campo.Colonna))
                     .OrderBy(c => c.Campo == Campo.Modulo))
            NuovoNome(c);

        // Anche i nomi dentro i messaggi di errore: PK_Ordini si riconosce solo se Ordini è già in mappa.
        foreach (var c in _campi.Where(c => c.Campo == Campo.Messaggio))
            if (MessaggioErrore.Pezzi(c.Valore, MessaggioErrore.Numero(c.Elemento)) is { } pezzi)
                foreach (var (campo, inizio, lunghezza) in pezzi.Where(p => p.Campo is not (Campo.Espressione or Campo.Indice or Campo.Colonna)))
                    NuovoNome(campo, c.Valore.Substring(inizio, lunghezza), null);
    }

    // --- passo 2: le query ---

    private static readonly string[] Prima = ["", "BEGIN RETURN\n", "BEGIN BEGIN RETURN\n"];
    private static readonly string[] Dopo = ["", "\nRETURN", "\nEND", "\nRETURN END", "\nEND END", "\nRETURN END END"];

    [GeneratedRegex(@"^\s*\((?=\s*@)")]
    private static partial Regex InizioParametri();

    private static TestoQuery LeggiQuery(string testo)
    {
        // Nei deadlock le istruzioni sono circondate da spazi e a capo; se sono tagliate gli spazi finirebbero dentro l'ultima stringa.
        testo = testo.Trim();

        Frammento? parametri = null;
        var illeggibili = false;

        // (@P1 int,@c varchar(20))SELECT ...: così SQL Server scrive le query con parametri. La parte iniziale si legge a sé.
        if (InizioParametri().Match(testo) is { Success: true } inizio && FineParentesi(testo, inizio.Length) is var fine and > 0)
        {
            var dichiarazione = testo[inizio.Length..fine];
            var avvolta = SqlDinamico.PrefissoParametri + dichiarazione + SqlDinamico.SuffissoParametri;
            illeggibili = !LettoreScript.Leggi(avvolta).Valido;
            if (!illeggibili)
                parametri = new Frammento(new(avvolta, true, SqlDinamico.PrefissoParametri, SqlDinamico.SuffissoParametri));
            testo = testo[(fine + 1)..];
        }

        // Il piano spezza una procedura istruzione per istruzione: la condizione di un IF è senza ciò che la segue, un BEGIN senza il suo
        // END, un END senza il suo BEGIN. Si prova a completare il pezzo per leggerlo; le aggiunte poi si tolgono.
        foreach (var prima in Prima)
            foreach (var dopo in Dopo)
                if (LettoreScript.Leggi(prima + testo + dopo).Valido)
                    return new(parametri, illeggibili, new Frammento(new(prima + testo + dopo, true, prima, dopo)), false);

        // SQL Server taglia le query lunghe, anche a metà di una stringa o di un nome: senza la chiusura il resto non si legge.
        var chiusura = ChiusuraMancante(testo);
        return new(parametri, illeggibili, new Frammento(new(testo + chiusura, true)), chiusura.Length > 0);
    }

    /// <summary>La posizione della parentesi che chiude quella aperta prima di <paramref name="da"/>, o -1.</summary>
    private static int FineParentesi(string testo, int da)
    {
        var aperte = 1;
        for (var i = da; i < testo.Length; i++)
        {
            if (testo[i] == '(') aperte++;
            else if (testo[i] == ')' && --aperte == 0) return i;
        }
        return -1;
    }

    /// <summary>Che cosa manca per chiudere la stringa, il nome o il commento rimasto aperto alla fine del testo (di solito niente).</summary>
    internal static string ChiusuraMancante(string testo)
    {
        for (var i = 0; i < testo.Length; i++)
        {
            var chiusura = testo[i] switch
            {
                '\'' => "'",
                '"' => "\"",
                '[' => "]",
                '/' when i + 1 < testo.Length && testo[i + 1] == '*' => "*/",
                '-' when i + 1 < testo.Length && testo[i + 1] == '-' => "\n",
                _ => null,
            };
            if (chiusura is null) continue;

            // Un apice raddoppiato chiude e riapre subito: il risultato è lo stesso.
            var fine = testo.IndexOf(chiusura, Math.Min(testo.Length, i + (chiusura == "*/" ? 2 : 1)), StringComparison.Ordinal);
            if (fine < 0) return chiusura == "\n" ? "" : chiusura;
            i = fine + chiusura.Length - 1;
        }
        return "";
    }

    // --- passo 3: la riscrittura ---

    public const string CampiTolti = "Campi che non conosco, tolti per sicurezza: ";

    public IReadOnlyList<Avviso> Riscrivi(SqlDinamico.Dizionario dizionario)
    {
        var avvisi = new List<Avviso>();
        var tolti = new Dictionary<string, int>(StringComparer.Ordinal);
        var valori = new ValoriDocumento(_mappa);
        var infrastruttura = new AnalizzatoreInfrastruttura(_mappa);

        foreach (var c in _campi)
        {
            var valore = c.Valore;
            switch (c.Campo)
            {
                case Campo.Tecnico:
                    break;
                case Campo.Sconosciuto:
                    tolti.TryAdd(c.Nome, c.Riga);
                    c.Valore = ValoriDocumento.Rimosso;
                    break;
                case Campo.Sql:
                    c.Valore = valore[..^valore.TrimStart().Length] + NuovaQuery(_query[valore], c.Riga, avvisi) + valore[valore.TrimEnd().Length..];
                    break;
                case Campo.Espressione:
                    // Il parametro (@Password) sta in un altro attributo dello stesso elemento.
                    var parametro = c.Nome.StartsWith("Parameter", StringComparison.Ordinal) ? c.Elemento.Attribute("Column")?.Value : null;
                    c.Valore = EspressionePiano.Riscrivi(valore, NomiEspressione,
                        (s, accanto) => valori.Anonimizza(s, dizionario, accanto ?? parametro));
                    break;
                case Campo.TipoDato:
                    c.Valore = EspressionePiano.Riscrivi(valore, NomiTipo, (s, _) => valori.Anonimizza(s, dizionario));
                    break;
                case Campo.Programma:
                    c.Valore = Programma().IsMatch(valore) ? valore : valori.Anonimizza(valore, dizionario);
                    break;
                case Campo.Transazione:
                    c.Valore = TransazioneDiSistema().IsMatch(valore) ? valore : _decisore.Nome(Ruolo.Alias, valore); // come BEGIN TRAN negli script
                    break;
                case Campo.Risorsa:
                    c.Valore = NuovaRisorsa(valore, s => valori.Anonimizza(s, dizionario));
                    if (c.Valore == ValoriDocumento.Rimosso) tolti.TryAdd(c.Nome, c.Riga);
                    break;
                case Campo.Messaggio:
                    c.Valore = MessaggioErrore.Riscrivi(valore, MessaggioErrore.Numero(c.Elemento),
                        (campo, testo) => campo == Campo.Espressione ? valori.Anonimizza(testo, dizionario) : NuovoNome(campo, testo, null));
                    break;
                case Campo.Dato:
                    c.Valore = valori.Anonimizza(valore, dizionario);
                    break;
                case Campo.Percorso:
                    c.Valore = infrastruttura.Anonimizza(valore).Testo;
                    break;
                case Campo.Password:
                    c.Valore = ValoriDocumento.PasswordSegnaposto;
                    break;
                case Campo.Prosa:
                    c.Valore = _termini?.Sostituisci(valore, dizionario) ?? valore;
                    break;
                default:
                    c.Valore = NuovoNome(c);
                    break;
            }
        }

        if (tolti.Count > 0)
            avvisi.Add(new Avviso(CampiTolti + string.Join(", ", tolti.Keys.Order()) + ".", tolti.Values.Min()));
        return [.. avvisi.DistinctBy(a => a.Messaggio)];
    }

    private static string NuovaQuery(TestoQuery q, int riga, List<Avviso> avvisi)
    {
        if (q.Tagliata)
            avvisi.Add(new Avviso("SQL Server ha tagliato il testo di una query: manca la parte finale, ma il resto è anonimizzato.", riga));
        // Le righe degli avvisi sono quelle dentro la query: qui vale la riga del piano. Per una query tagliata l'errore di sintassi è ovvio.
        avvisi.AddRange((q.Query.Esito?.Avvisi ?? []).Where(a => !q.Tagliata || !a.Messaggio.StartsWith("Errore di sintassi", StringComparison.Ordinal))
            .Select(a => new Avviso("Query: " + a.Messaggio, riga)));

        if (q.Query.Esito?.Testo is not { } query)
        {
            avvisi.Add(new Avviso("Il testo di una query non si legge: l'ho tolto.", riga));
            return ValoriDocumento.Rimosso;
        }
        if (q.ParametriIllegibili || q.Parametri is { Esito.Testo: null })
        {
            avvisi.Add(new Avviso("I parametri davanti a una query non si leggono: li ho tolti.", riga));
            return query;
        }
        return q.Parametri is null ? query : "(" + q.Parametri.Esito!.Testo + ")" + query;
    }

    // --- nomi ---

    private string NuovoNome(CampoTrovato c) => NuovoNome(c.Campo, c.Valore, c.Elemento);

    private string NuovoNome(Campo campo, string testo, XElement? elemento)
    {
        if (campo is Campo.TabellaConPunti or Campo.ProceduraConPunti) return NomeConPunti(testo, campo == Campo.TabellaConPunti ? Ruolo.Tabella : Ruolo.Procedura);
        if (campo == Campo.Modulo) return NomeModulo(testo, elemento);
        if (campo == Campo.Login) return _decisore.Login(testo);
        if (campo == Campo.File) return _decisore.Nome(Ruolo.File, testo);
        if (campo == Campo.Job) return _decisore.Nome(Ruolo.Job, testo);
        if (campo == Campo.GruppoDisponibilita) return _decisore.Nome(Ruolo.GruppoDisponibilita, testo);
        if (campo == Campo.RuoloDb) return ListeBase.PrincipaleDiSistema(testo) ? testo : _decisore.Nome(Ruolo.RuoloDb, testo);
        if (campo == Campo.Sessione) return SessioneDiSistema(testo) ? testo : _decisore.Nome(Ruolo.Oggetto, testo);

        if (campo is Campo.Procedura or Campo.Funzione or Campo.Trigger or Campo.TabellaRemota)
        {
            var ruolo = campo switch { Campo.Procedura => Ruolo.Procedura, Campo.Funzione => Ruolo.Funzione, Campo.Trigger => Ruolo.Trigger, _ => Ruolo.Tabella };
            return Ricomponi(testo, NomiOggetto(EspressionePiano.Dividi(testo), ruolo));
        }

        var nome = NomeSql.Normalizza(testo);
        var database = Fratello(elemento, "Database");
        var schema = Fratello(elemento, "Schema");
        var nuovo = campo switch
        {
            Campo.Server => NomeServer(nome),
            Campo.Database => NomeDatabase(nome),
            Campo.Schema => DiSistema(database, nome) ? nome : _decisore.Nome(Ruolo.Schema, nome),
            Campo.Tabella => NomeTabella(nome, schema, database),
            Campo.Indice => DiSistema(database, schema) ? nome : NomeIndice(nome),
            Campo.Alias => NomeAlias(nome),
            Campo.Colonna => NomeColonna(nome, DiSistema(database, schema)),
            Campo.Cursore => _decisore.Nome(Ruolo.Alias, nome),
            _ => _decisore.Nome(Ruolo.Oggetto, nome),
        };
        return Riquota(testo, nuovo);
    }

    private static bool SessioneDiSistema(string nome) => nome is "system_health" or "AlwaysOn_health" or "telemetry_xevents";

    /// <summary>
    /// <c>Vendite.dbo.usp Calcola</c>: database, schema e tutto il resto (un nome può contenere un punto). Un nome solo non si completa.
    /// </summary>
    private static string[] DividiPunti(string testo) => testo.Split('.', 3);

    private string NomeConPunti(string testo, Ruolo ruolo)
    {
        var parti = DividiPunti(testo);
        if (parti.Length == 1 && testo is "adhoc" or "unknown") return testo; // query dirette, oggetti che non esistono più

        var schema = parti.Length >= 2 ? parti[^2] : null;
        var database = parti.Length == 3 ? parti[0] : null;
        var sistema = DiSistema(database, schema);
        if (parti.Length == 3) parti[0] = NomeSql.Confronto.Equals(database, "mssqlsystemresource") ? parti[0] : NomeDatabase(parti[0]);
        if (parti.Length >= 2 && !sistema) parti[^2] = _decisore.Nome(Ruolo.Schema, parti[^2]);
        if (!sistema)
        {
            if (ruolo == Ruolo.Tabella) parti[^1] = NomeTabella(parti[^1], schema, database);
            else if (_conoscenza.RuoloNoto(parti[^1]) is var noto && !ListeBase.OggettoDiSistema(noto ?? ruolo, parti[^1], schema))
                parti[^1] = _decisore.Nome(noto ?? ruolo, parti[^1]);
        }
        return string.Join('.', parti);
    }

    private string NomeModulo(string nome, XElement? valore)
    {
        // Quando un'istruzione sta in un SQL dinamico SQL Server scrive "Dynamic SQL".
        if (nome is "Dynamic SQL" || ListeBase.OggettoDiSistema(Ruolo.Procedura, nome, null)) return nome;
        var tipo = valore?.Parent?.Parent?.Elements().FirstOrDefault(e => e.Attribute("name")?.Value == "object_type")?
            .Elements().FirstOrDefault(e => e.Name.LocalName == "text")?.Value;
        var ruolo = _conoscenza.RuoloNoto(nome) ?? tipo switch
        {
            "TRIGGER" => Ruolo.Trigger,
            "VIEW" => Ruolo.Vista,
            "USRTAB" => Ruolo.Tabella,
            { } t when t.Contains("FUNC", StringComparison.Ordinal) => Ruolo.Funzione,
            _ => Ruolo.Procedura,
        };
        return _decisore.Nome(ruolo, nome);
    }

    // I programmi che usano tutti. Il nome dato dal cliente alla sua applicazione ("Portale Acme") invece dice chi è.
    [GeneratedRegex(@"^(?:SQLCMD|OSQL-32|bcp|Microsoft SQL Server Management Studio(?: - (?:Query|Transact-SQL IntelliSense))?|Microsoft SQL Server|\.Net SqlClient Data Provider|" +
                    @"Core (?:Microsoft )?SqlClient Data Provider|Framework Microsoft SqlClient Data Provider|Microsoft JDBC Driver for SQL Server|jTDS|node-mssql|python\d*|" +
                    @"EntityFramework|EntityFrameworkCore|SQLServerCEIP|Report Server|DatabaseMail - DatabaseMail - Id<\d+>|azdata(?:-\w+)*|vscode-mssql|" +
                    @"SQLAgent - (?:Generic Refresher|Job Manager|Job invocation engine|Alert Engine|Email Logger|Schedule Saver|Step History Logger|" +
                    @"TSQL JobStep \(Job 0x[0-9A-F]+ : Step \d+\)))$", RegexOptions.IgnoreCase)]
    internal static partial Regex Programma();

    // I nomi che SQL Server dà da solo alle transazioni.
    [GeneratedRegex(@"^(?:user_transaction|implicit_transaction|DTCXact|worktable|sort_init|sort_fake_worktable|GetNewIdentityRange|CheckDb|Backup:\w+|" +
                    @"FCheckAndCleanupCachedTempTable|SELECT|SELECT INTO|INSERT|UPDATE|DELETE|MERGE|(?:CREATE|ALTER|DROP) \w+|TRUNCATE TABLE|CREATE STATISTICS|" +
                    @"AutoCreateQPStats|QPStats|Allocate Root|SplitPage|offline index build|online index build|SwitchPartitions|GRANT|REVOKE|DENY)$")]
    internal static partial Regex TransazioneDiSistema();

    // KEY: 5:72057594047234048 (8194443284a0), XACT: 23:2476:0 KEY: 23:7205... (8194...), OBJECT: 5:1977058079:0 [COMPILE], 5:1:1234, METADATA: database_id = 5 CONVERSATION_PRIORITY(...)
    [GeneratedRegex(@"^\s*(?:(?:(?:[A-Z_]+:\s*)?[\d:\s]*(?:\([0-9a-f]+\))?\s*(?:\[COMPILE\])?){1,2}|METADATA:[A-Za-z0-9_ =$().,:]*)\s*$")]
    private static partial Regex RisorsaTecnica();

    // APPLICATION: 5:0:[nome scelto dal cliente]:(8c2a1f3e)
    [GeneratedRegex(@"^(?<prima>\s*APPLICATION:\s*\d+:\d+:\[)(?<nome>.*)(?<dopo>\]:\([0-9a-f]+\)\s*)$", RegexOptions.Singleline)]
    private static partial Regex RisorsaApplicazione();

    /// <summary>La risorsa bloccata: numeri, salvo il nome di un blocco dell'applicazione (<c>sp_getapplock</c>).</summary>
    internal static string NuovaRisorsa(string testo, Func<string, string> valore) =>
        RisorsaTecnica().IsMatch(testo) ? testo
        : RisorsaApplicazione().Match(testo) is { Success: true } m ? m.Groups["prima"].Value + valore(m.Groups["nome"].Value) + m.Groups["dopo"].Value
        : ValoriDocumento.Rimosso;

    private static string? Fratello(XElement? elemento, string attributo) =>
        elemento?.Attribute(attributo) is { } a ? NomeSql.Normalizza(a.Value) : null;

    private static string Riquota(string originale, string nuovo) =>
        originale.StartsWith('[') ? "[" + nuovo.Replace("]", "]]") + "]" : originale.StartsWith('"') ? "\"" + nuovo.Replace("\"", "\"\"") + "\"" : nuovo;

    private static string Ricomponi(string originale, IReadOnlyList<string> parti)
    {
        // I punti restano dov'erano, anche doppi (Vendite..Ordini).
        var k = 0;
        return EspressionePiano.SostituisciParti(originale, _ => parti[k++]);
    }

    private static bool DiSistema(string? database, string? schema) =>
        (database is not null && (ListeBase.DatabaseCentraleDiSistema(database) || NomeSql.Confronto.Equals(database, "mssqlsystemresource")))
        || (schema is not null && schema.ToLowerInvariant() is "sys" or "information_schema");

    // SRVSQL01\VENDITE: server e istanza, come negli script.
    private string NomeServer(string nome) =>
        ListeBase.ServerLocale(nome) ? nome : string.Join('\\', nome.Split('\\').Select(p => _decisore.Nome(Ruolo.LinkedServer, p)));

    private string NomeDatabase(string nome) => ListeBase.DatabaseDiSistema(nome) ? nome : _decisore.Nome(Ruolo.Database, nome);

    // Le temporanee nel piano hanno in coda il numero della sessione: [#Righe_____________00000000A3F2].
    [GeneratedRegex(@"_{2,}[0-9A-Fa-f]{12}$")]
    private static partial Regex CodaTemporanea();

    [GeneratedRegex(@"^(?:XML Reader.*|[A-Z_]+|inserted|deleted)$")]
    private static partial Regex TabellaInterna();

    private string NomeTabella(string nome, string? schema, string? database)
    {
        if (nome.StartsWith('#')) return _decisore.Nome(Ruolo.Temporanea, CodaTemporanea().Replace(nome, ""));
        if (nome.StartsWith('@')) return NomeVariabile(nome);
        if (DiSistema(database, schema)) return nome;
        // Senza database né schema: tabelle interne (XML Reader..., STRING_SPLIT, DM_EXEC_SESSIONS) e quelle dei trigger.
        if (database is null && schema is null && !_tabelleCliente.Contains(nome) && _conoscenza.RuoloNoto(nome) is null && TabellaInterna().IsMatch(nome)) return nome;
        var ruolo = _conoscenza.RuoloNoto(nome) is Ruolo.Funzione ? Ruolo.Funzione : _conoscenza.RuoloComeTabella(nome);
        return ListeBase.OggettoDiSistema(ruolo, nome, schema) ? nome : _decisore.Nome(ruolo, nome);
    }

    private string NomeVariabile(string nome) =>
        nome.StartsWith("@@", StringComparison.Ordinal) ? nome : _decisore.Nome(Ruolo.Variabile, nome, _conoscenza.TipoDi(Ruolo.Variabile, nome));

    private static readonly Regex NomeAnonimoDentro = new(NomiAnonimi.Forma, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    [GeneratedRegex(@"^\p{L}{1,4}_?\d*$")]
    private static partial Regex PrefissoIndice();

    private string NomeIndice(string nome)
    {
        // Lo stesso ruolo che ha negli script, se si conosce; altrimenti lo dice il prefisso usato quasi da tutti.
        Ruolo[] possibili = [Ruolo.PrimaryKey, Ruolo.Unique, Ruolo.ForeignKey, Ruolo.Check, Ruolo.Default, Ruolo.Indice];
        var ruolo = possibili.Where(r => _mappa.Contiene(r, nome)).Select(r => (Ruolo?)r).FirstOrDefault()
                    ?? (nome.StartsWith("PK", StringComparison.OrdinalIgnoreCase) ? Ruolo.PrimaryKey
                        : nome.StartsWith("UQ", StringComparison.OrdinalIgnoreCase) ? Ruolo.Unique
                        : nome.StartsWith("FK_", StringComparison.OrdinalIgnoreCase) ? Ruolo.ForeignKey
                        : nome.StartsWith("CK_", StringComparison.OrdinalIgnoreCase) ? Ruolo.Check
                        : nome.StartsWith("DF_", StringComparison.OrdinalIgnoreCase) ? Ruolo.Default : Ruolo.Indice);
        var nuovo = _decisore.Composto(ruolo, nome);

        // In un messaggio FK_Righe_Ordini può essere l'unico posto dove compare la tabella Righe: se resta una parola che non è di SQL Server si
        // nasconde il nome intero.
        return _termini is not null && !NomiAnonimi.E(nuovo) && !ParoleSqlServer.TutteNote(NomeAnonimoDentro.Replace(nuovo, " ").Replace('_', ' '))
            && !PrefissoIndice().Match(nuovo).Value.Equals(nuovo, StringComparison.Ordinal) ? _mappa.Ottieni(ruolo, nome) : nuovo;
    }

    // Senza alias nella query, il piano può usare il nome della tabella.
    private string NomeAlias(string nome) =>
        nome.StartsWith('@') ? NomeVariabile(nome)
        : nome.StartsWith('#') || _tabelle.Contains(nome) ? NomeTabella(nome, null, null)
        : _decisore.Nome(Ruolo.Alias, nome);

    // Colonne calcolate da SQL Server: Expr1003, Bmk1000, Uniq1002...
    [GeneratedRegex(@"^(?:ConstExpr|Expr|Bmk|Uniq|Union|Chk|PtnIds?|IsBaseRow|RowRefSrc|Segment|Act|globalagg|partialagg|RowNumber|WindowCount|Top|TopRowNumber)\d+$")]
    private static partial Regex ColonnaInterna();

    private string NomeColonna(string nome, bool sistema)
    {
        if (nome.StartsWith('@')) return NomeVariabile(nome);
        return sistema || ColonnaInterna().IsMatch(nome) ? nome : _decisore.Nome(Ruolo.Colonna, nome, _conoscenza.TipoDi(Ruolo.Colonna, nome));
    }

    /// <summary>[server].[database].[schema].[oggetto]: si conta dalla fine.</summary>
    private List<string> NomiOggetto(IReadOnlyList<EspressionePiano.Parte> parti, Ruolo ruolo)
    {
        var n = parti.Count;
        var schema = n >= 2 ? parti[n - 2].Nome : null;
        var database = n >= 3 ? parti[n - 3].Nome : null;
        var sistema = DiSistema(database, schema);
        return [.. parti.Select((p, i) =>
        {
            var nome = p.Nome;
            var noto = ruolo == Ruolo.Oggetto ? ruolo : _conoscenza.RuoloNoto(nome) ?? ruolo;
            var nuovo = (n - i) switch
            {
                1 when ruolo == Ruolo.Tabella => NomeTabella(nome, schema, database),
                1 => sistema || ListeBase.OggettoDiSistema(noto, nome, schema) ? nome : _decisore.Nome(noto, nome),
                2 => sistema ? nome : _decisore.Nome(Ruolo.Schema, nome),
                3 => NomeDatabase(nome),
                _ => NomeServer(nome),
            };
            return Riquota(p.Testo, nuovo);
        })];
    }

    private IReadOnlyList<string> NomiTipo(IReadOnlyList<EspressionePiano.Parte> parti, bool funzione) =>
        parti.Count == 1 ? [parti[0].Testo] : NomiOggetto(parti, Ruolo.Oggetto);

    private IReadOnlyList<string> NomiEspressione(IReadOnlyList<EspressionePiano.Parte> parti, bool funzione)
    {
        var n = parti.Count;
        if (n == 1)
        {
            var p = parti[0];
            if (p.Testo.StartsWith('@')) return [NomeVariabile(p.Testo)];
            // Senza parentesi quadre sono parole di SQL Server: CONVERT_IMPLICIT, AND, int, isnull.
            return [p.TraParentesi ? Riquota(p.Testo, NomeColonna(p.Nome, false)) : p.Testo];
        }

        // [x].[Dati].value('...'): il metodo resta, il resto è una colonna. Una funzione dell'utente ha sempre almeno lo schema.
        if (funzione)
        {
            if (!parti[^1].TraParentesi && ListeBase.MetodoDiOggetto(parti[^1].Nome)) return [.. NomiEspressione([.. parti.SkipLast(1)], false), parti[^1].Testo];
            return NomiOggetto(parti, Ruolo.Funzione);
        }

        // [Vendite].[dbo].[Numeratore] (una sequenza) oppure [dbo].[Ordini].[Id]: lo dice il primo nome.
        if (n == 3 && _database.Contains(parti[0].Nome) && !_tabelle.Contains(parti[1].Nome) && !ListeBase.SchemaPredefinito(parti[0].Nome))
            return NomiOggetto(parti, Ruolo.Oggetto);

        var colonna = parti[^1];
        if (n == 2)
            return [Riquota(parti[0].Testo, NomeAlias(parti[0].Nome)), Riquota(colonna.Testo, NomeColonna(colonna.Nome, false))];

        var tabella = parti.Take(n - 1).ToList();
        var sistema = DiSistema(n >= 4 ? parti[n - 4].Nome : null, parti[n - 3].Nome);
        return [.. NomiOggetto(tabella, Ruolo.Tabella), Riquota(colonna.Testo, NomeColonna(colonna.Nome, sistema))];
    }
}
