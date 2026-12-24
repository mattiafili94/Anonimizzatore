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
        foreach (var (nodo, campo, valore) in CampiDocumento.Elenca(documento))
        {
            if (valore == ValoriDocumento.Rimosso || (campo == Campo.Tecnico && !valore.Any(char.IsLetter)) || !visti.Add((campo, valore))) continue;

            var trovate = new List<Fuga>();
            ControllaCampo(campo, valore, campo == Campo.Messaggio ? MessaggioErrore.Numero(nodo.Parent!) : 0, indice, r, trovate);
            fughe.AddRange(trovate.Select(f => f with { Riga = ((IXmlLineInfo)nodo).LineNumber }));
        }

        foreach (var nodo in documento.DescendantNodes().Where(n => n is XComment or XProcessingInstruction))
            fughe.Add(new Fuga(TipoFuga.ValoreInChiaro, GravitaFuga.Bloccante, "", indice, ((IXmlLineInfo)nodo).LineNumber,
                "Nel documento c'è un testo fuori posto che non è stato anonimizzato."));

        // Una colonna in chiaro con il nome di una tabella compare in molti campi: un avviso basta.
        var avvisi = fughe.Where(f => f.Script == indice && f.Gravita == GravitaFuga.Avviso).ToList();
        foreach (var ripetuto in avvisi.Except(avvisi.DistinctBy(f => (f.Tipo, f.Valore.ToLowerInvariant())))) fughe.Remove(ripetuto);
    }

    /// <summary>Griglie e messaggi: il risultato si divide di nuovo in pezzi, come se fosse appena stato incollato.</summary>
    private static void ControllaPezzi(string testo, TipoDocumento tipo, int indice, Ricerca r, List<Fuga> fughe)
    {
        Segreti(testo, indice, 1, fughe);
        var diviso = TestoAPezzi.Leggi(testo, tipo);
        var visti = new HashSet<(Campo, string)>();
        foreach (var p in diviso.Pezzi)
        {
            var valore = diviso.Valore(p);
            if (valore is ValoriDocumento.Rimosso or ValoriDocumento.PasswordSegnaposto || !visti.Add((p.Campo, valore))) continue;

            var trovate = new List<Fuga>();
            if (p.Campo is Campo.Prosa or Campo.Percorso) CercaInTesto(valore, indice, 0, "il testo", r, trovate, datiPersonali: false);
            else if (p.Campo == Campo.Password || (p.Campo == Campo.Dato && !ValoreAmmesso(valore) && !NomeAnonimoConTestoAttorno(valore)))
                trovate.Add(new Fuga(TipoFuga.ValoreInChiaro, GravitaFuga.Bloccante, valore, indice, 0,
                    p.Campo == Campo.Password ? "Sembra rimasta una password (il valore non si mostra)."
                        : $"Il testo «{(valore.Length > 40 ? valore[..40] + "…" : valore)}» è rimasto in chiaro."));
            else if (p.Campo != Campo.Dato) ControllaCampo(p.Campo, valore, 0, indice, r, trovate);
            fughe.AddRange(trovate.Select(f => f with { Riga = p.Riga, Valore = p.Campo == Campo.Password ? "" : f.Valore }));
        }
    }

    // LIKE '%val_001%', "db_01_FULL": ciò che resta intorno al nome anonimo sono parole di SQL Server.
    private static bool NomeAnonimoConTestoAttorno(string valore) =>
        NomeAnonimoOvunque.IsMatch(valore) && ParoleSqlServer.TutteNote(NomeAnonimoOvunque.Replace(valore, " ").Replace('_', ' '));

    private static readonly System.Text.RegularExpressions.Regex NomeAnonimoOvunque =
        new(@"(?<![\p{L}\p{N}])" + NomiAnonimi.Forma + @"(?![\p{L}\p{N}])", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    private static void ControllaCampo(Campo campo, string valore, int errore, int indice, Ricerca r, List<Fuga> fughe)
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
            or Campo.TabellaRemota or Campo.Oggetto or Campo.TabellaConPunti or Campo.ProceduraConPunti or Campo.Modulo or Campo.Login or Campo.Sessione
            or Campo.Job or Campo.File or Campo.RuoloDb or Campo.GruppoDisponibilita;
        ControllaTesto(valore, indice, !nomeCerto, r, fughe);

        // Campi con una forma precisa: se non l'hanno più, qualcosa è rimasto.
        var formaGiusta = campo switch
        {
            Campo.Programma => DocumentoXml.Programma().IsMatch(valore) || ValoreAmmesso(valore),
            Campo.Risorsa => DocumentoXml.NuovaRisorsa(valore, s => ValoreAmmesso(s) ? s : "") == valore,
            Campo.Messaggio => ValoreAmmesso(valore) || (MessaggioErrore.Pezzi(valore, errore) is { } pezzi
                && pezzi.All(p => p.Campo != Campo.Espressione || ValoreAmmesso(valore.Substring(p.Inizio, p.Lunghezza)))),
            _ => true,
        };
        if (!formaGiusta)
            fughe.Add(new Fuga(TipoFuga.ValoreInChiaro, GravitaFuga.Bloccante, valore, indice, 0,
                $"Il testo «{(valore.Length > 40 ? valore[..40] + "…" : valore)}» è rimasto in chiaro."));
        if (campo is Campo.Programma or Campo.Risorsa or Campo.Messaggio) return;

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
