using System.Text;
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

/// <summary>
/// Script e documenti XML insieme, con la stessa mappa. Passi:
/// <list type="number">
/// <item>ogni XML si legge; i nomi scritti nei suoi campi (database, tabelle...) prendono posto nella mappa;</item>
/// <item>il T-SQL che contiene si anonimizza con il motore di sempre, in una sola chiamata insieme agli script incollati: un
/// <c>CREATE VIEW</c> in uno script serve anche a capire il piano;</item>
/// <item>si riscrivono gli altri campi e l'XML si ricompone; un campo che non conosciamo si toglie, con un avviso.</item>
/// </list>
/// Si leggono i piani di esecuzione, Query Store, gli Extended Events e i deadlock; griglie e messaggi non sono XML, ma fanno la stessa strada
/// (<see cref="TestoAPezzi"/>). Gli altri XML non si restituiscono: meglio niente che nomi in chiaro.
/// </summary>
internal static partial class AnonimizzatoreDocumenti
{
    public static RisultatoAnonimizzazione Anonimizza(
        IReadOnlyList<string> testi, Profilo profilo, MappaCliente mappa, SchemaDatabase? schema)
    {
        var esiti = new ScriptAnonimizzato[testi.Count];
        var script = new List<(int Indice, AnonimizzatoreScript.TestoSql Testo)>();
        var piani = new List<(int Indice, TipoDocumento Tipo, string? ACapo, DocumentoXml Piano)>();
        var semplici = new Dictionary<int, TestoAPezzi>(); // griglie e messaggi

        for (var i = 0; i < testi.Count; i++)
        {
            var tipo = Riconoscitore.Riconosci(testi[i]);
            if (tipo == TipoDocumento.Sql)
            {
                script.Add((i, new AnonimizzatoreScript.TestoSql(testi[i])));
                continue;
            }
            if (tipo is TipoDocumento.Griglia or TipoDocumento.Messaggi)
            {
                semplici[i] = TestoAPezzi.Leggi(testi[i], tipo);
                piani.Add((i, tipo, null, new DocumentoXml(semplici[i], profilo, mappa, schema)));
                continue;
            }
            if (tipo == TipoDocumento.XmlSconosciuto)
            {
                esiti[i] = Rifiutato(tipo, "È un XML che non conosco: i nomi resterebbero in chiaro, quindi lo lascio fuori. Leggo gli script T-SQL, i piani " +
                    "di esecuzione, Query Store, gli Extended Events, i deadlock, le griglie e i messaggi di SQL Server.");
                continue;
            }
            try
            {
                // Le celle di SSMS sono un'unica riga lunghissima: mandata a capo prima di tutto, così il confronto e le righe degli avvisi hanno
                // un senso.
                var documento = tipo is TipoDocumento.ExtendedEvents or TipoDocumento.Deadlock ? LeggiEventi(testi[i]) : LeggiXml(testi[i]);
                string? aCapo = null;
                if (FraDueTag().Count(testi[i]) < 3) documento = LeggiXml(aCapo = ScriviXml(documento, aCapo: true));
                piani.Add((i, tipo, aCapo, new DocumentoXml(documento, profilo, mappa, schema)));
            }
            catch (XmlException e)
            {
                esiti[i] = Rifiutato(tipo, tipo != TipoDocumento.PianoEsecuzione
                    ? "Il risultato non è un XML completo: di solito SSMS lo taglia a 2 MB. In Tools > Options > Query Results > SQL Server > " +
                      $"Results to Grid metti «Unlimited» per «XML data», oppure abbassa {(tipo == TipoDocumento.QueryStore ? "@Quante" : "@Quanti")}. ({e.Message})"
                    : "Il piano di esecuzione non è un XML completo, forse è stato tagliato durante la copia: " +
                      $"non lo anonimizzo. In SSMS salvalo come file .sqlplan e aprilo da qui. ({e.Message})", e.LineNumber);
            }
        }

        // Prima tutti i nomi veri (un nome generato non deve mai essere uguale a uno di loro), poi gli script (un CREATE VIEW dice che cosa è
        // un nome meglio di un piano, che le viste le chiama tabelle), poi i campi dei piani.
        foreach (var (_, _, _, piano) in piani) mappa.AggiungiNomiRiservati(piano.NomiVeri());
        if (script.Count > 0 && piani.Count > 0) AnonimizzatoreScript.AnonimizzaTesti([.. script.Select(s => s.Testo)], profilo, mappa, schema);
        foreach (var (_, _, _, piano) in piani) piano.RegistraNomi();

        var frammenti = piani.SelectMany(p => p.Piano.Frammenti).ToList();
        List<AnonimizzatoreScript.TestoSql> tutti = [.. script.Select(s => s.Testo), .. frammenti.Select(f => f.Testo)];
        var risultato = AnonimizzatoreScript.AnonimizzaTesti(tutti, profilo, mappa, schema).Script;
        for (var k = 0; k < frammenti.Count; k++) frammenti[k].Esito = risultato[script.Count + k];

        var dizionario = new SqlDinamico.Dizionario(mappa);
        foreach (var (indice, tipo, aCapo, piano) in piani)
        {
            var avvisi = piano.Riscrivi(dizionario);
            if (semplici.TryGetValue(indice, out var semplice))
            {
                // Dell'XML tolto dalle celle parla già l'avviso di chi ha letto la griglia.
                avvisi = [.. semplice.Avvisi, .. avvisi.Where(a => !a.Messaggio.StartsWith(DocumentoXml.CampiTolti, StringComparison.Ordinal))];
                esiti[indice] = new ScriptAnonimizzato(semplice.Ricomponi(piano.Valori), avvisi) { Tipo = tipo };
                continue;
            }
            if (tipo is TipoDocumento.ExtendedEvents or TipoDocumento.Deadlock) avvisi = [.. ImportEventi.Avvisi(piano.Documento), .. avvisi];
            if (tipo == TipoDocumento.QueryStore) avvisi = [.. ImportQueryStore.Avvisi(piano.Documento), .. avvisi];
            esiti[indice] = new ScriptAnonimizzato(ScriviXml(piano.Documento), avvisi) { Tipo = tipo, OriginaleACapo = aCapo };
        }

        // I valori si scoprono leggendo i piani. Uno script che contiene gli stessi valori va rifatto ora che sono in mappa (i nomi già
        // assegnati non cambiano).
        if (script.Count > 0 && mappa.NumeroValori > 0)
            risultato = AnonimizzatoreScript.AnonimizzaTesti(tutti, profilo, mappa, schema).Script;
        for (var k = 0; k < script.Count; k++) esiti[script[k].Indice] = risultato[k];

        return new RisultatoAnonimizzazione(esiti);
    }

    private static ScriptAnonimizzato Rifiutato(TipoDocumento tipo, string motivo, int riga = 0) =>
        new(null, [new Avviso(motivo, riga)]) { Tipo = tipo };

    internal static XDocument LeggiXml(string testo)
    {
        var opzioni = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, CheckCharacters = false };
        using var lettore = XmlReader.Create(new StringReader(testo.TrimStart('\uFEFF', '\u200B', ' ', '\t', '\r', '\n')), opzioni);
        return XDocument.Load(lettore, LoadOptions.PreserveWhitespace | LoadOptions.SetLineInfo);
    }

    /// <summary>Più celle di SSMS copiate insieme sono più eventi uno dopo l'altro, senza niente intorno: per un XML serve un elemento solo.</summary>
    private static XDocument LeggiEventi(string testo)
    {
        XDocument documento;
        try
        {
            documento = LeggiXml(testo);
        }
        catch (XmlException) when (PiuEventi().IsMatch(testo))
        {
            documento = LeggiXml("<events>" + testo + "</events>");
        }

        // Gli indirizzi interni di sqlservr.exe, in deadlock e blocchi: centinaia di righe che servono solo al supporto Microsoft.
        documento.Descendants("stackFrames").ToList().ForEach(e => e.Remove());
        return documento;
    }

    // Un a capo fra due tag: il documento è già su più righe. Quelli dentro il testo di una query non contano.
    [GeneratedRegex(@">[ \t]*\r?\n\s*<")]
    private static partial Regex FraDueTag();

    [GeneratedRegex(@"</(?<n>event|deadlock)>\s*<\k<n>[\s>]")]
    private static partial Regex PiuEventi();

    /// <summary>
    /// Lo stesso documento con meno caratteri, per l'IA: senza rientri e senza i campi vuoti degli eventi, a capo solo davanti agli elementi con più
    /// cose dentro. I rientri servono a chi legge il confronto, ma in un piano o in cento eventi sono un terzo del testo.
    /// </summary>
    internal static string Compatta(string xml)
    {
        var documento = LeggiXml(xml);
        documento.Descendants().Where(e => e.Name.LocalName is "data" or "action" && e.Attribute("name") is not null
            && !e.DescendantNodes().OfType<XText>().Any(t => !string.IsNullOrWhiteSpace(t.Value)) && !e.Descendants().Any(d => d.HasAttributes && d.Name.LocalName != "type"))
            .ToList().ForEach(e => e.Remove());
        documento.DescendantNodes().OfType<XText>().Where(t => string.IsNullOrWhiteSpace(t.Value)).ToList().ForEach(t => t.Remove());
        foreach (var e in documento.Root!.Descendants().Where(e => e.Attributes().Count() > 3 || e.Descendants().Skip(1).Any()).ToList())
            e.AddBeforeSelf(new XText("\n"));
        return ScriviXml(documento);
    }

    private static string ScriviXml(XDocument documento, bool aCapo = false)
    {
        var opzioni = new XmlWriterSettings
        {
            OmitXmlDeclaration = true, NewLineHandling = NewLineHandling.Entitize, NewLineChars = "\n",
            CheckCharacters = false, Indent = aCapo,
        };
        // La dichiarazione si scrive a mano: XmlWriter metterebbe la codifica della memoria (utf-16) al posto di quella del documento.
        var sb = new StringBuilder(documento.Declaration?.ToString());
        if (aCapo && sb.Length > 0) sb.Append('\n');
        using (var scrittore = XmlWriter.Create(sb, opzioni)) documento.Save(scrittore);
        return sb.ToString();
    }
}
