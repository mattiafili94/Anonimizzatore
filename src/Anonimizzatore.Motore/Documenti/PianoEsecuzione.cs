using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Anonimizzatore.Motore.Anonimizzazione;
using Anonimizzatore.Motore.Classificazione;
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
internal sealed partial class PianoEsecuzione
{
    private readonly MappaCliente _mappa;
    private readonly DecisoreNomi _decisore;
    private readonly SchemaDatabase? _schema;
    private Conoscenza _conoscenza = new();
    private readonly List<CampoTrovato> _campi = [];
    private readonly HashSet<string> _database = new(NomeSql.Confronto);
    private readonly HashSet<string> _tabelle = new(NomeSql.Confronto);
    private readonly HashSet<string> _tabelleCliente = new(NomeSql.Confronto); // quelle scritte con il loro database
    private readonly Dictionary<string, TestoQuery> _query = new(StringComparer.Ordinal);

    private sealed record CampoTrovato(XAttribute Attributo, Campo Campo, int Riga);

    /// <summary>Il testo di una query: la dichiarazione dei parametri che SQL Server può metterle davanti, e la query.</summary>
    private sealed record TestoQuery(Frammento? Parametri, bool ParametriIllegibili, Frammento Query, bool Tagliata);

    public PianoEsecuzione(XDocument documento, Profilo profilo, MappaCliente mappa, SchemaDatabase? schema)
    {
        Documento = documento;
        _mappa = mappa;
        _decisore = new DecisoreNomi(profilo, mappa);
        _schema = schema;

        // Commenti e istruzioni di elaborazione non fanno parte di un piano: qualcuno può averci scritto di tutto.
        documento.DescendantNodes().Where(n => n is XComment or XProcessingInstruction).ToList().ForEach(n => n.Remove());

        foreach (var elemento in documento.Descendants())
            foreach (var attributo in elemento.Attributes().Where(a => !a.IsNamespaceDeclaration))
            {
                var campo = CampiPiano.Di(elemento.Name.LocalName, attributo.Name.LocalName, attributo.Value);
                _campi.Add(new CampoTrovato(attributo, campo, ((IXmlLineInfo)attributo).LineNumber));
                if (campo == Campo.Sql && !_query.ContainsKey(attributo.Value)) _query[attributo.Value] = LeggiQuery(attributo.Value);
            }
    }

    public XDocument Documento { get; }

    public IEnumerable<Frammento> Frammenti =>
        _query.Values.SelectMany(q => q.Parametri is null ? [q.Query] : new[] { q.Parametri, q.Query });

    // --- passo 1: i nomi ---

    public IEnumerable<string> NomiVeri() => _campi
        .Where(c => c.Campo is not (Campo.Tecnico or Campo.Sconosciuto or Campo.Sql or Campo.Espressione or Campo.TipoDato))
        .SelectMany(c => EspressionePiano.Dividi(c.Attributo.Value)).Select(p => p.Nome);

    /// <summary>I nomi dei campi entrano nella mappa prima di leggere le query: così si riconoscono anche in una query tagliata.</summary>
    public void RegistraNomi()
    {
        _conoscenza = Conoscenza.Da(_mappa);
        if (_schema is not null) AnonimizzatoreScript.SeminaSchema(_schema, _conoscenza, _mappa);

        foreach (var c in _campi)
        {
            var elemento = c.Attributo.Parent!;
            switch (c.Campo)
            {
                case Campo.Database:
                    _database.Add(NomeSql.Normalizza(c.Attributo.Value));
                    break;
                case Campo.Tabella:
                    var nome = NomeSql.Normalizza(c.Attributo.Value);
                    _tabelle.Add(nome);
                    if (elemento.Attribute("Database") is not null) _tabelleCliente.Add(nome);
                    // Una funzione che restituisce una tabella sta in un campo Table: lo dice l'operatore che la contiene.
                    if (elemento.Parent?.Name.LocalName == "TableValuedFunction" && elemento.Attribute("Database") is not null && _conoscenza.RuoloNoto(nome) is null)
                        _conoscenza.Dichiara(nome, Ruolo.Funzione);
                    break;
                case Campo.Colonna when elemento.Attribute("ParameterDataType") is { } tipo:
                    _conoscenza.DichiaraTipo(Ruolo.Variabile, NomeSql.Normalizza(c.Attributo.Value), tipo.Value);
                    break;
            }
        }

        foreach (var c in _campi.Where(c => c.Campo is not (Campo.Tecnico or Campo.Sconosciuto or Campo.Sql or Campo.Espressione
                     or Campo.TipoDato or Campo.Indice or Campo.Alias or Campo.Colonna)))
            NuovoNome(c);
    }

    // --- passo 2: le query ---

    private static readonly string[] Prima = ["", "BEGIN RETURN\n", "BEGIN BEGIN RETURN\n"];
    private static readonly string[] Dopo = ["", "\nRETURN", "\nEND", "\nRETURN END", "\nEND END", "\nRETURN END END"];

    [GeneratedRegex(@"^\s*\((?=\s*@)")]
    private static partial Regex InizioParametri();

    private static TestoQuery LeggiQuery(string testo)
    {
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

    public IReadOnlyList<Avviso> Riscrivi(SqlDinamico.Dizionario dizionario)
    {
        var avvisi = new List<Avviso>();
        var tolti = new Dictionary<string, int>(StringComparer.Ordinal);
        var valori = new ValoriDocumento(_mappa);

        foreach (var c in _campi)
        {
            var valore = c.Attributo.Value;
            switch (c.Campo)
            {
                case Campo.Tecnico:
                    break;
                case Campo.Sconosciuto:
                    tolti.TryAdd(c.Attributo.Name.LocalName, c.Riga);
                    c.Attributo.Value = ValoriDocumento.Rimosso;
                    break;
                case Campo.Sql:
                    c.Attributo.Value = NuovaQuery(_query[valore], c.Riga, avvisi);
                    break;
                case Campo.Espressione:
                    // Il parametro (@Password) sta in un altro attributo dello stesso elemento.
                    var parametro = c.Attributo.Name.LocalName.StartsWith("Parameter", StringComparison.Ordinal)
                        ? c.Attributo.Parent!.Attribute("Column")?.Value : null;
                    c.Attributo.Value = EspressionePiano.Riscrivi(valore, NomiEspressione,
                        (s, accanto) => valori.Anonimizza(s, dizionario, accanto ?? parametro));
                    break;
                case Campo.TipoDato:
                    c.Attributo.Value = EspressionePiano.Riscrivi(valore, NomiTipo, (s, _) => valori.Anonimizza(s, dizionario));
                    break;
                default:
                    c.Attributo.Value = NuovoNome(c);
                    break;
            }
        }

        // Tutto sta negli attributi: un testo fra i tag non si sa che cosa sia.
        foreach (var testo in Documento.DescendantNodes().OfType<XText>().Where(t => !string.IsNullOrWhiteSpace(t.Value)).ToList())
        {
            tolti.TryAdd(testo.Parent!.Name.LocalName, ((IXmlLineInfo)testo).LineNumber);
            testo.Value = ValoriDocumento.Rimosso;
        }

        if (tolti.Count > 0)
            avvisi.Add(new Avviso("Campi che non conosco, tolti per sicurezza: " + string.Join(", ", tolti.Keys.Order()) + ".", tolti.Values.Min()));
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

    private string NuovoNome(CampoTrovato c)
    {
        var testo = c.Attributo.Value;
        if (c.Campo is Campo.Procedura or Campo.Funzione or Campo.Trigger or Campo.TabellaRemota)
        {
            var ruolo = c.Campo switch { Campo.Procedura => Ruolo.Procedura, Campo.Funzione => Ruolo.Funzione, Campo.Trigger => Ruolo.Trigger, _ => Ruolo.Tabella };
            return Ricomponi(testo, NomiOggetto(EspressionePiano.Dividi(testo), ruolo));
        }

        var nome = NomeSql.Normalizza(testo);
        var fratelli = c.Attributo.Parent!;
        var database = Fratello(fratelli, "Database");
        var schema = Fratello(fratelli, "Schema");
        var nuovo = c.Campo switch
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

    private static string? Fratello(XElement elemento, string attributo) =>
        elemento.Attribute(attributo) is { } a ? NomeSql.Normalizza(a.Value) : null;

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

    private string NomeServer(string nome) => ListeBase.ServerLocale(nome) ? nome : _decisore.Nome(Ruolo.LinkedServer, nome);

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

    private string NomeIndice(string nome)
    {
        // Lo stesso ruolo che ha negli script, se si conosce; altrimenti lo dice il prefisso usato quasi da tutti.
        Ruolo[] possibili = [Ruolo.PrimaryKey, Ruolo.Unique, Ruolo.Indice];
        var ruolo = possibili.Where(r => _mappa.Contiene(r, nome)).Select(r => (Ruolo?)r).FirstOrDefault()
                    ?? (nome.StartsWith("PK", StringComparison.OrdinalIgnoreCase) ? Ruolo.PrimaryKey
                        : nome.StartsWith("UQ", StringComparison.OrdinalIgnoreCase) ? Ruolo.Unique : Ruolo.Indice);
        return _decisore.Composto(ruolo, nome);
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
