using System.Globalization;
using System.Text.RegularExpressions;
using Anonimizzatore.Motore.Anonimizzazione;
using Anonimizzatore.Motore.Classificazione;
using Anonimizzatore.Motore.Infrastruttura;
using Anonimizzatore.Motore.Mappa;

namespace Anonimizzatore.Motore.Documenti;

/// <summary>
/// I valori veri dentro piani ed eventi: <c>N'Rossi Srl'</c> → <c>N'val_001'</c>. Negli script i valori sono pochi; qui sono i parametri con
/// cui le query sono state eseguite. Lo stesso valore ha sempre lo stesso nome (sta nella mappa del profilo), così si vede se due esecuzioni
/// usano lo stesso parametro. Restano in chiaro numeri, date, ore, stringhe vuote e di un solo carattere (<c>'S'</c>, <c>'N'</c>): non dicono
/// chi è il cliente e servono per capire filtri e intervalli.
/// </summary>
internal sealed partial class ValoriDocumento(MappaCliente mappa)
{
    public const string PasswordSegnaposto = "<password>";

    /// <summary>Al posto di un testo che contiene una password insieme ad altro: non si salva e non torna.</summary>
    public const string Rimosso = "<rimosso>";

    private readonly AnalizzatoreInfrastruttura _infrastruttura = new(mappa);

    /// <summary>Il contenuto di una stringa (senza apici) come va scritto per l'IA.</summary>
    /// <param name="nomeAccanto">La colonna o il parametro con cui la stringa si confronta, se si conosce.</param>
    public string Anonimizza(string contenuto, SqlDinamico.Dizionario dizionario, string? nomeAccanto = null)
    {
        if (contenuto.Length == 0) return contenuto;
        if (nomeAccanto is not null && NomiParlanti.Da(nomeAccanto) == Contenuto.Password) return PasswordSegnaposto;
        if (InChiaro(contenuto)) return contenuto;
        if (mappa.Contiene(Ruolo.Valore, contenuto)) return mappa.Ottieni(Ruolo.Valore, contenuto);

        // Un nome già noto resta quello che è altrove: OBJECT_ID('dbo.Ordini') → 'dbo.tbl_001'.
        if (dizionario.Cerca(contenuto) is { } noto) return noto;
        if (SqlDinamico.EUnNomeOggetto(contenuto) && contenuto.Contains('.')
            && dizionario.Sostituisci(contenuto) is var parti && parti != contenuto && parti.Split('.').All(ParteSicura))
            return parti;

        if (Segreto().IsMatch(contenuto)) return Rimosso;

        // Un indirizzo IP o una email per intero: lo stesso nome che hanno negli script.
        if (IpOEmail().IsMatch(contenuto) && _infrastruttura.Anonimizza(contenuto).Testo is var infra && NomiAnonimi.E(infra)) return infra;

        // LIKE '%Rossi%': i jolly restano, perché cambiano il modo in cui la query usa gli indici.
        var inizio = contenuto.Length - contenuto.TrimStart('%').Length;
        var fine = contenuto.Length - contenuto.TrimEnd('%').Length;
        if (inizio + fine > 0 && inizio + fine < contenuto.Length)
            return contenuto[..inizio] + Anonimizza(contenuto[inizio..^fine], dizionario) + contenuto[^fine..];

        return mappa.Ottieni(Ruolo.Valore, contenuto);
    }

    /// <summary>Vero se il contenuto di una stringa può uscire così com'è: numeri no (un codice in una stringa è un dato), date e segnaposto sì.</summary>
    public static bool InChiaro(string contenuto)
    {
        var c = contenuto.Trim();
        if (c.Length <= 1 || c.All(x => x is '%' or '_') || c is PasswordSegnaposto or Rimosso) return true;
        if (NomiAnonimi.E(c.Trim('%'))) return true;
        return FormaData().IsMatch(c) && (Ora().IsMatch(c) || DateTime.TryParseExact(
            FormaData().Match(c).Groups["d"].Value, ["yyyyMMdd", "yyyy-MM-dd", "yyyy-M-d", "yyyy/MM/dd"],
            CultureInfo.InvariantCulture, DateTimeStyles.None, out _));
    }

    private static bool ParteSicura(string parte)
    {
        var p = NomeSql.Normalizza(parte);
        return p.Length == 0 || NomiAnonimi.E(p) || ListeBase.SchemaPredefinito(p) || ListeBase.DatabaseDiSistema(p);
    }

    [GeneratedRegex(@"^(?:(?<d>\d{8}|\d{4}[-/]\d{1,2}[-/]\d{1,2})(?:[T ]\d{1,2}:\d{2}(?::\d{2}(?:[.:]\d{1,7})?)?)?|\d{1,2}:\d{2}(?::\d{2}(?:[.:]\d{1,7})?)?)(?: ?(?:Z|[+-]\d{2}:\d{2}))?$")]
    private static partial Regex FormaData();

    [GeneratedRegex(@"^\d{1,2}:")]
    private static partial Regex Ora();

    [GeneratedRegex(@"(?<![\p{L}])(?:password|passwd|pwd|secret)\b\s*[=:]|(?:^|\s)[-/][pP](?:\s|:)|\bIDENTIFIED\s+BY\b", RegexOptions.IgnoreCase)]
    private static partial Regex Segreto();

    [GeneratedRegex(@"^(?:\d{1,3}(?:\.\d{1,3}){3}|[^\s@]+@[^\s@]+\.[^\s@]+)$")]
    private static partial Regex IpOEmail();
}
