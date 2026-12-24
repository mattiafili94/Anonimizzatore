using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Anonimizzatore.Motore.Lettura;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Anonimizzatore.Motore.Commenti;

/// <summary>Un commento conservato: numero del segnaposto (1 = <c>/* c001 */</c>) e testo originale completo (con <c>--</c> o <c>/* */</c>).</summary>
/// <param name="Livello">0 per un commento dello script; 1, 2... se stava dentro una stringa di SQL dinamico (una stringa dentro una
/// stringa...): in quel caso il testo ha già gli apici raddoppiati, pronto per tornare dentro la stringa.</param>
public sealed record CommentoConservato(int Numero, string Testo, int Livello = 0);

/// <summary>Dati di <see cref="GestoreCommenti"/> in forma serializzabile (JSON), da salvare nella mappa del cliente.</summary>
public sealed record DatiCommenti(List<CommentoConservato> Commenti);

/// <summary>Esito di <see cref="GestoreCommenti.Ripristina"/>.</summary>
/// <param name="Testo">Il testo con i commenti originali rimessi al loro posto.</param>
/// <param name="Persi">Numeri dei segnaposto noti che nel testo non ci sono più (l'IA li ha tolti): da segnalare nel report.</param>
/// <param name="Sconosciuti">Segnaposto presenti nel testo ma mai assegnati (numero non in mappa): lasciati come sono.</param>
/// <param name="Spostati">Segnaposto di commenti <c>--</c> trovati a metà riga (l'IA ha aggiunto codice dopo): per non
/// "mangiare" quel codice, dopo il commento è stato inserito un a capo.</param>
public sealed record RisultatoRipristino(
    string Testo,
    IReadOnlyList<int> Persi,
    IReadOnlyList<int> Sconosciuti,
    IReadOnlyList<int> Spostati)
{
    /// <summary>Quanti segnaposto diversi sono stati ritrovati e ripristinati, tra quelli attesi.</summary>
    public int Ritrovati { get; init; }

    /// <summary>I segnaposto persi nel formato che compare nel testo (<c>/* c001 */</c>), per i messaggi del report.</summary>
    public IReadOnlyList<string> PersiComeSegnaposto => [.. Persi.Select(GestoreCommenti.Segnaposto)];
}

/// <summary>
/// Livello 5: i commenti (<c>-- ...</c> e <c>/* ... */</c>) diventano segnaposto <c>/* c001 */</c>, <c>/* c002 */</c>…
/// e il testo originale resta qui, per rimetterlo al suo posto nella risposta dell'IA.
/// <para>
/// Un'istanza appartiene a un cliente: la numerazione prosegue tra uno script e l'altro, così i segnaposto non si
/// confondono e si possono riapplicare anche più tardi (<see cref="Esporta"/> / <see cref="Da"/> / <see cref="ToJson"/>).
/// Lavora su un testo qualsiasi: anche una stringa già estratta da un SQL dinamico.
/// </para>
/// </summary>
public sealed partial class GestoreCommenti
{
    // Tollerante verso ciò che l'IA può combinare: maiuscole, spazi diversi o assenti, più cifre.
    [GeneratedRegex(@"\G&#(?:x[ad]|10|13);", RegexOptions.IgnoreCase)]
    private static partial Regex AcapoXml();

    [GeneratedRegex(@"/\*\s*[cC](\d+)\s*\*/")]
    private static partial Regex RegexSegnaposto();

    private readonly SortedDictionary<int, (string Testo, int Livello)> _commenti = [];
    private readonly Dictionary<(string Testo, int Livello), int> _numeroPerTesto = [];
    private int _ultimoNumero;

    /// <summary>I commenti conservati, in ordine di numero.</summary>
    public IReadOnlyList<CommentoConservato> Commenti =>
        [.. _commenti.Select(c => new CommentoConservato(c.Key, c.Value.Testo, c.Value.Livello))];

    /// <summary>Il segnaposto per un numero: <c>/* c001 */</c> (almeno tre cifre).</summary>
    public static string Segnaposto(int numero) => $"/* c{numero:D3} */";

    /// <summary>Anonimizza un testo T-SQL (o un frammento, per esempio il contenuto di un SQL dinamico).</summary>
    /// <param name="livello">Quante stringhe contengono il testo (0 = script, 1 = SQL dinamico, 2 = SQL dentro SQL dinamico...).</param>
    public string Anonimizza(string testo, int livello = 0)
    {
        ArgumentNullException.ThrowIfNull(testo);
        return Anonimizza(testo, Tokenizza(testo), livello);
    }

    // Solo il lessico, senza albero: basta per i commenti e funziona anche su frammenti non validi
    // (per esempio un commento /* mai chiuso, per cui l'intero parsing non produce token).
    private static IList<TSqlParserToken> Tokenizza(string testo)
    {
        var parser = new TSql170Parser(initialQuotedIdentifiers: true);
        using var lettore = new StringReader(testo);
        return parser.GetTokenStream(lettore, out _);
    }

    /// <summary>Anonimizza uno script già letto, usando i suoi token: tutto il resto resta identico, carattere per carattere.</summary>
    public string Anonimizza(ScriptLetto script)
    {
        ArgumentNullException.ThrowIfNull(script);

        return Anonimizza(script.TestoOriginale, script.Token ?? Tokenizza(script.TestoOriginale), livello: 0);
    }

    private string Anonimizza(string testo, IList<TSqlParserToken> tokens, int livello)
    {
        var risultato = new StringBuilder(testo.Length);
        var coperti = 0;
        foreach (var token in tokens)
        {
            var testoToken = token.Text ?? "";
            coperti += testoToken.Length;
            if (token.TokenType is TSqlTokenType.SingleLineComment or TSqlTokenType.MultilineComment)
            {
                // Il token di un "--" non comprende l'a capo finale: resta al suo posto dopo il segnaposto.
                Conserva(risultato, testoToken, livello);
            }
            else
            {
                risultato.Append(testoToken);
            }
        }

        // Un commento /* mai chiuso (arriva fino alla fine del testo) non produce nessun token: il lessico di
        // ScriptDom lo scarta. Lo si recupera dal testo rimasto fuori, così non si perde né resta in chiaro.
        if (coperti < testo.Length && testo.AsSpan(0, coperti).SequenceEqual(string.Concat(tokens.Select(t => t.Text ?? ""))))
        {
            var coda = testo[coperti..];
            if (coda.StartsWith("/*", StringComparison.Ordinal))
                Conserva(risultato, coda, livello);
            else
                risultato.Append(coda);
        }
        return risultato.ToString();
    }

    private void Conserva(StringBuilder risultato, string commento, int livello)
    {
        // Dentro una stringa di SQL dinamico gli apici sono raddoppiati (una volta per livello): "l'ordine" → "l''ordine".
        for (var i = 0; i < livello; i++) commento = commento.Replace("'", "''");
        // Il livello conta solo per i "--", che dentro una stringa possono finire con l'apice che la chiude.
        var chiave = (commento, commento.StartsWith("--", StringComparison.Ordinal) ? livello : 0);

        // Lo stesso testo riceve sempre lo stesso segnaposto: rianonimizzare lo stesso script (o ripetere "-- TODO")
        // non cambia i numeri a metà di una conversazione con l'IA e non fa crescere la mappa.
        if (!_numeroPerTesto.TryGetValue(chiave, out var numero))
        {
            numero = ++_ultimoNumero;
            _commenti[numero] = chiave;
            _numeroPerTesto[chiave] = numero;
        }
        risultato.Append(Segnaposto(numero));
    }

    /// <summary>
    /// Rimette al loro posto i commenti originali. Funziona anche dopo che l'IA ha rimaneggiato i segnaposto
    /// (<c>/*c001*/</c>, <c>/* C001 */</c>, <c>/* c0001 */</c>). Si può chiamare su qualsiasi testo, anche in momenti diversi.
    /// </summary>
    /// <param name="testoInviato">Il testo dato all'IA, se si conosce: "persi" sono solo i segnaposto che c'erano lì. Senza, sono
    /// tutti quelli del cliente che mancano, anche di script vecchi.</param>
    public RisultatoRipristino Ripristina(string testo, string? testoInviato = null, Func<string, string>? scrivi = null)
    {
        ArgumentNullException.ThrowIfNull(testo);

        string Scrivi(string commento) => scrivi is null ? commento : scrivi(commento);
        var trovati = new HashSet<int>();
        var sconosciuti = new SortedSet<int>();
        var spostati = new SortedSet<int>();

        var nuovo = RegexSegnaposto().Replace(testo, m =>
        {
            if (!int.TryParse(m.Groups[1].Value, out var numero) || !_commenti.TryGetValue(numero, out var commento))
            {
                if (int.TryParse(m.Groups[1].Value, out var n))
                    sconosciuti.Add(n);
                return m.Value;
            }

            trovati.Add(numero);
            var (originale, livello) = commento;

            // Un commento "--" arriva fino a fine riga: se dopo il segnaposto c'è altro sulla stessa riga
            // (l'IA ha aggiunto codice), lo si manderebbe in commento. Si va a capo dopo il commento.
            if (originale.StartsWith("--", StringComparison.Ordinal) && !FineRiga(testo, m.Index + m.Length, livello, xml: scrivi is not null))
            {
                spostati.Add(numero);
                return Scrivi(originale + AcapoDi(testo));
            }
            return Scrivi(originale);
        });

        var attesi = testoInviato is null
            ? _commenti.Keys.ToList()
            : [.. RegexSegnaposto().Matches(testoInviato).Select(m => int.TryParse(m.Groups[1].Value, out var n) ? n : 0)
                .Where(_commenti.ContainsKey).Distinct().Order()];
        return new RisultatoRipristino(nuovo, [.. attesi.Where(k => !trovati.Contains(k))], [.. sconosciuti], [.. spostati])
        {
            Ritrovati = attesi.Count(trovati.Contains),
        };
    }

    /// <summary>
    /// Vero se dopo la posizione indicata la riga finisce (solo spazi fino all'a capo o alla fine del testo). Un commento di SQL
    /// dinamico finisce anche con l'apice che chiude la sua stringa (<c>N'SELECT 1 -- nota'</c>).
    /// </summary>
    private static bool FineRiga(string testo, int posizione, int livello, bool xml)
    {
        for (var i = posizione; i < testo.Length; i++)
        {
            // In un XML l'a capo può essere scritto come entità, e il testo può finire con un tag o con le virgolette dell'attributo.
            if (xml && (testo[i] is '<' or '"' || (testo[i] == '&' && AcapoXml().IsMatch(testo, i)))) return true;
            if (testo[i] is '\r' or '\n') return true;
            if (testo[i] == '\'' && livello is > 0 and < 16)
            {
                // Al livello 1 la stringa si chiude con un numero dispari di apici, al livello 2 con due (o tre)...
                var apici = 1;
                while (i + apici < testo.Length && testo[i + apici] == '\'') apici++;
                return apici % (1 << livello) >= 1 << (livello - 1);
            }
            if (!char.IsWhiteSpace(testo[i])) return false;
        }
        return true;
    }

    private static string AcapoDi(string testo) => testo.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";

    /// <summary>Esporta lo stato (per la mappa del cliente).</summary>
    public DatiCommenti Esporta() => new([.. Commenti]);

    /// <summary>Ricostruisce un gestore da dati salvati: la numerazione riparte dopo l'ultimo commento.</summary>
    public static GestoreCommenti Da(DatiCommenti dati)
    {
        ArgumentNullException.ThrowIfNull(dati);

        var gestore = new GestoreCommenti();
        foreach (var c in dati.Commenti)
        {
            gestore._commenti[c.Numero] = (c.Testo, c.Livello);
            gestore._numeroPerTesto.TryAdd((c.Testo, c.Livello), c.Numero);
            gestore._ultimoNumero = Math.Max(gestore._ultimoNumero, c.Numero);
        }
        return gestore;
    }

    /// <summary>Stato in JSON.</summary>
    public string ToJson() => JsonSerializer.Serialize(Esporta());

    /// <summary>Ricostruisce un gestore dal JSON prodotto da <see cref="ToJson"/>.</summary>
    public static GestoreCommenti DaJson(string json) =>
        Da(JsonSerializer.Deserialize<DatiCommenti>(json) ?? throw new JsonException("JSON dei commenti vuoto."));

    /// <summary>Dimentica tutti i commenti e riparte da <c>c001</c> ("rigenera nomi").</summary>
    public void Rigenera()
    {
        _commenti.Clear();
        _numeroPerTesto.Clear();
        _ultimoNumero = 0;
    }
}
