using System.Text;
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
/// Per ora si leggono i piani di esecuzione. Gli altri XML non si restituiscono: meglio niente che nomi in chiaro.
/// </summary>
internal static class AnonimizzatoreDocumenti
{
    public static RisultatoAnonimizzazione Anonimizza(
        IReadOnlyList<string> testi, Profilo profilo, MappaCliente mappa, SchemaDatabase? schema)
    {
        var esiti = new ScriptAnonimizzato[testi.Count];
        var script = new List<(int Indice, AnonimizzatoreScript.TestoSql Testo)>();
        var piani = new List<(int Indice, PianoEsecuzione Piano)>();

        for (var i = 0; i < testi.Count; i++)
        {
            var tipo = Riconoscitore.Riconosci(testi[i]);
            if (tipo == TipoDocumento.Sql)
            {
                script.Add((i, new AnonimizzatoreScript.TestoSql(testi[i])));
                continue;
            }
            if (tipo != TipoDocumento.PianoEsecuzione)
            {
                esiti[i] = Rifiutato(tipo, NonSupportato(tipo));
                continue;
            }
            try
            {
                piani.Add((i, new PianoEsecuzione(LeggiXml(testi[i]), profilo, mappa, schema)));
            }
            catch (XmlException e)
            {
                esiti[i] = Rifiutato(tipo, "Il piano di esecuzione non è un XML completo, forse è stato tagliato durante la copia: " +
                                           $"non lo anonimizzo. In SSMS salvalo come file .sqlplan e aprilo da qui. ({e.Message})", e.LineNumber);
            }
        }

        // Prima tutti i nomi veri (un nome generato non deve mai essere uguale a uno di loro), poi gli script (un CREATE VIEW dice che cosa è
        // un nome meglio di un piano, che le viste le chiama tabelle), poi i campi dei piani.
        foreach (var (_, piano) in piani) mappa.AggiungiNomiRiservati(piano.NomiVeri());
        if (script.Count > 0 && piani.Count > 0) AnonimizzatoreScript.AnonimizzaTesti([.. script.Select(s => s.Testo)], profilo, mappa, schema);
        foreach (var (_, piano) in piani) piano.RegistraNomi();

        var frammenti = piani.SelectMany(p => p.Piano.Frammenti).ToList();
        List<AnonimizzatoreScript.TestoSql> tutti = [.. script.Select(s => s.Testo), .. frammenti.Select(f => f.Testo)];
        var risultato = AnonimizzatoreScript.AnonimizzaTesti(tutti, profilo, mappa, schema).Script;
        for (var k = 0; k < frammenti.Count; k++) frammenti[k].Esito = risultato[script.Count + k];

        var dizionario = new SqlDinamico.Dizionario(mappa);
        foreach (var (indice, piano) in piani)
        {
            var avvisi = piano.Riscrivi(dizionario);
            esiti[indice] = new ScriptAnonimizzato(ScriviXml(piano.Documento, testi[indice]), avvisi) { Tipo = TipoDocumento.PianoEsecuzione };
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

    private static string NonSupportato(TipoDocumento tipo) => tipo switch
    {
        TipoDocumento.Deadlock => "È il grafo di un deadlock: l'app non lo sa ancora anonimizzare, quindi lo lascio fuori.",
        TipoDocumento.ExtendedEvents => "Sono eventi di Extended Events: l'app non li sa ancora anonimizzare, quindi li lascio fuori.",
        _ => "È un XML che non conosco: i nomi resterebbero in chiaro, quindi lo lascio fuori. Per ora leggo gli script T-SQL e i piani di esecuzione.",
    };

    internal static XDocument LeggiXml(string testo)
    {
        var opzioni = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, CheckCharacters = false };
        using var lettore = XmlReader.Create(new StringReader(testo.TrimStart('\uFEFF', '\u200B', ' ', '\t', '\r', '\n')), opzioni);
        return XDocument.Load(lettore, LoadOptions.PreserveWhitespace | LoadOptions.SetLineInfo);
    }

    private static string ScriviXml(XDocument documento, string originale)
    {
        // Un piano tutto su una riga si manda a capo: così si legge, anche nel confronto.
        var suUnaRiga = originale.AsSpan().Trim().Count('\n') < 2;
        var opzioni = new XmlWriterSettings
        {
            OmitXmlDeclaration = documento.Declaration is null, NewLineHandling = NewLineHandling.Entitize, NewLineChars = "\n",
            CheckCharacters = false, Indent = suUnaRiga,
        };
        var sb = new StringBuilder();
        using (var scrittore = XmlWriter.Create(sb, opzioni)) documento.Save(scrittore);
        return sb.ToString();
    }
}
