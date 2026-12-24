using System.Xml;
using System.Xml.Linq;
using Anonimizzatore.Motore.Anonimizzazione;
using Anonimizzatore.Motore.Documenti;
using Anonimizzatore.Motore.Lettura;
using Anonimizzatore.Motore.Mappa;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Anonimizzatore.Motore.Controllo;

// I documenti XML: si rilegge ogni campo del risultato, senza fidarsi di come è stato scritto.
public static partial class ControlloAntiFuga
{
    private static void ControllaDocumento(string testo, int indice, Ricerca r, List<Fuga> fughe)
    {
        XDocument documento;
        try
        {
            documento = AnonimizzatoreDocumenti.LeggiXml(testo);
        }
        catch (XmlException e)
        {
            fughe.Add(new Fuga(TipoFuga.ScriptNonValido, GravitaFuga.Bloccante, "", indice, e.LineNumber,
                "L'XML anonimizzato non si legge più: è un errore dell'app, non copiarlo."));
            return;
        }

        // In un piano gli stessi valori tornano centinaia di volte: si controlla (e si segnala) solo la prima.
        var visti = new HashSet<(Campo, string)>();
        foreach (var elemento in documento.Descendants())
            foreach (var a in elemento.Attributes().Where(a => !a.IsNamespaceDeclaration))
            {
                var campo = CampiPiano.Di(elemento.Name.LocalName, a.Name.LocalName, a.Value);
                if (a.Value == ValoriDocumento.Rimosso || (campo == Campo.Tecnico && !a.Value.Any(char.IsLetter)) || !visti.Add((campo, a.Value))) continue;

                var trovate = new List<Fuga>();
                ControllaCampo(campo, a.Value, indice, r, trovate);
                fughe.AddRange(trovate.Select(f => f with { Riga = ((IXmlLineInfo)a).LineNumber }));
            }

        foreach (var nodo in documento.DescendantNodes().Where(n => n is XComment || (n is XText t && !string.IsNullOrWhiteSpace(t.Value) && t.Value != ValoriDocumento.Rimosso)))
            fughe.Add(new Fuga(TipoFuga.ValoreInChiaro, GravitaFuga.Bloccante, "", indice, ((IXmlLineInfo)nodo).LineNumber,
                "Nel documento c'è un testo fuori posto che non è stato anonimizzato."));

        // Una colonna in chiaro con il nome di una tabella compare in molti campi: un avviso basta.
        var avvisi = fughe.Where(f => f.Script == indice && f.Gravita == GravitaFuga.Avviso).ToList();
        foreach (var ripetuto in avvisi.Except(avvisi.DistinctBy(f => (f.Tipo, f.Valore.ToLowerInvariant())))) fughe.Remove(ripetuto);
    }

    private static void ControllaCampo(Campo campo, string valore, int indice, Ricerca r, List<Fuga> fughe)
    {
        if (campo == Campo.Sconosciuto)
        {
            fughe.Add(new Fuga(TipoFuga.ValoreInChiaro, GravitaFuga.Bloccante, "", indice, 0,
                "Nel documento è rimasto un campo che l'app non conosce."));
            return;
        }
        if (campo == Campo.Tecnico)
        {
            CercaInTesto(valore, indice, 0, "un campo del documento", r, fughe, datiPersonali: false);
            return;
        }

        // Dove il campo dice che è una tabella, un database... il nome vero non può essere una colonna lasciata in chiaro.
        var nomeCerto = campo is Campo.Server or Campo.Database or Campo.Schema or Campo.Tabella or Campo.Procedura or Campo.Funzione or Campo.Trigger
            or Campo.TabellaRemota or Campo.Oggetto;
        ControllaTesto(valore, indice, !nomeCerto, r, fughe);

        // Valori. Una query tagliata è già stata chiusa, quindi le stringhe si leggono sempre.
        foreach (var token in LettoreScript.Leggi(valore).Token)
            if (token.TokenType is TSqlTokenType.AsciiStringLiteral or TSqlTokenType.UnicodeStringLiteral
                && SqlDinamico.Spacchetta(token.Text) is { } s && !ValoreAmmesso(s.Contenuto))
                fughe.Add(new Fuga(TipoFuga.ValoreInChiaro, GravitaFuga.Bloccante, s.Contenuto, indice, 0,
                    $"Il valore '{(s.Contenuto.Length > 40 ? s.Contenuto[..40] + "…" : s.Contenuto)}' è rimasto in chiaro."));
    }

    /// <summary>Ciò che può restare fra apici in un documento: segnaposto, date, nomi anonimi (<c>'dbo.tbl_001'</c>), SQL dinamico anonimizzato.</summary>
    private static bool ValoreAmmesso(string contenuto)
    {
        if (ValoriDocumento.InChiaro(contenuto)) return true;
        if (contenuto.Split('.', '\\').All(p => ValoriDocumento.InChiaro(NomeSql.Normalizza(p)) || ParteDiSistema(p))) return true;

        // SQL dinamico: le sue stringhe si controllano una per una.
        // Serve anche una prima parola da istruzione: per il parser pure 'Mario Rossi' è T-SQL valido (l'esecuzione di una procedura).
        var parametri = contenuto.TrimStart().StartsWith('@');
        if (!parametri && !SqlDinamico.InizioFrammento(contenuto)) return false;
        var letto = LettoreScript.Leggi(parametri ? SqlDinamico.PrefissoParametri + contenuto + SqlDinamico.SuffissoParametri : contenuto);
        return letto.Valido && letto.Token
            .Where(t => t.TokenType is TSqlTokenType.AsciiStringLiteral or TSqlTokenType.UnicodeStringLiteral)
            .All(t => SqlDinamico.Spacchetta(t.Text) is not { } s || ValoreAmmesso(s.Contenuto));
    }

    private static bool ParteDiSistema(string parte) =>
        Classificazione.ListeBase.SchemaPredefinito(parte) || Classificazione.ListeBase.DatabaseDiSistema(NomeSql.Normalizza(parte))
        || Classificazione.ListeBase.PrincipaleDiSistema(parte);
}
