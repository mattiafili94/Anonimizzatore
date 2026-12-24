using System.Text.RegularExpressions;

namespace Anonimizzatore.Motore.Mappa;

/// <summary>
/// La forma dei nomi anonimi, in un posto solo. L'elenco dei prefissi (<c>tbl</c>, <c>srv</c>, <c>obj</c>...) si ricava da
/// <see cref="FamigliaRuolo"/>: un ruolo nuovo viene riconosciuto da solo dal ripristino, dal controllo anti-fuga, dalle stringhe
/// e dai colori degli editor.
/// </summary>
public static class NomiAnonimi
{
    // Hanno una forma propria: col_vc50_001, @v_int_001, @p_int_001, #tmp_001, mail_001@example.invalid.
    private static readonly HashSet<Ruolo> ConFormaPropria =
        [Ruolo.Colonna, Ruolo.Variabile, Ruolo.Parametro, Ruolo.Temporanea, Ruolo.Email];

    // Nel ripristino li rimette a posto AnalizzatoreInfrastruttura, prima degli altri nomi.
    private static readonly HashSet<Ruolo> Infrastruttura = [Ruolo.Cartella, Ruolo.File, Ruolo.Ip];

    private const string Tipo = @"(?:(?:dec|num)[0-9]{1,3}_[0-9]{1,3}|[a-z][a-z0-9]*)";
    private const string Numero = "[0-9]{1,9}";
    private const RegexOptions Opzioni = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled;

    /// <summary>I prefissi dei nomi fatti solo di prefisso e numero, separati da <c>|</c>: <c>srv|db|sch|tbl|...</c>.</summary>
    public static string Prefissi { get; } = Elenco(r => !ConFormaPropria.Contains(r));

    /// <summary>Espressione regolare di un nome anonimo qualsiasi, senza dire che cosa può esserci intorno.</summary>
    internal static string Forma { get; } =
        $@"(?:(?:{Prefissi})_{Numero}|col_{Tipo}_{Numero}|@[vp]_{Tipo}_{Numero}|##?tmp_{Numero}|mail_{Numero}@example\.invalid)";

    /// <summary>
    /// Un nome anonimo in una risposta dell'IA, anche dentro un nome composto (<c>FK_tbl_001_tbl_002</c>): a sinistra e a destra niente
    /// lettere o cifre, ma l'underscore va bene. Senza percorsi, IP ed email.
    /// </summary>
    internal static Regex NelTesto { get; } = new(
        @"(?<![\p{L}\p{N}@#])(?:" +
        $"(?:{Elenco(r => !ConFormaPropria.Contains(r) && !Infrastruttura.Contains(r))})_{Numero}" +
        $@"|col_{Tipo}_{Numero}|@[vp]_{Tipo}_{Numero}|##?tmp_{Numero})(?![\p{{L}}\p{{N}}])", Opzioni);

    private static readonly Regex Intero = new($"^{Forma}$", Opzioni);

    // Come lo scrive GeneratoreNomi: almeno due cifre (srv_01) o tre (tbl_001). "file_1" o "ip_4" sono nomi qualunque.
    private static readonly Regex ScrittoDaNoi = new(
        @"(?<![\p{L}\p{N}_@#$])" + Forma + @"(?<=[0-9]{2}|@example\.invalid)(?![\p{L}\p{N}_$])", Opzioni);

    private static readonly Regex SegnapostoCommento = new(@"/\* c\d{3,} \*/", RegexOptions.Compiled);

    /// <summary>Vero se il testo è per intero un nome anonimo.</summary>
    public static bool E(string nome) => Intero.IsMatch(nome);

    /// <summary>Quanti nomi con la nostra forma servono per sospettare, se la mappa del cliente non li conosce.</summary>
    private const int MinimoSconosciuti = 3;

    /// <summary>
    /// I nomi che fanno pensare a uno script <b>già anonimizzato</b> (incollato per sbaglio in Anonimizza: riceverebbe nomi nuovi e la
    /// mappa si riempirebbe di doppioni). Vuoto se non lo sembra. Basta un nome che questa mappa ha assegnato davvero; se non ne
    /// conosce nessuno (per esempio il profilo è un altro) ne servono almeno tre diversi, perché un cliente può avere una <c>fn_001</c> vera.
    /// </summary>
    public static IReadOnlyList<string> GiaPresenti(string script, MappaCliente mappa)
    {
        ArgumentNullException.ThrowIfNull(script);
        ArgumentNullException.ThrowIfNull(mappa);

        var candidati = ScrittoDaNoi.Matches(script).Select(m => m.Value)
            .Concat(SegnapostoCommento.Matches(script).Select(m => m.Value))
            .Distinct(NomeSql.Confronto).ToList();
        if (candidati.Count == 0) return [];

        // Già anonimizzato una volta come nome vero (l'utente ha detto "va bene così"): non si chiede di nuovo.
        var veri = mappa.Voci.Select(v => v.Originale).Concat(mappa.Commenti.Commenti.Select(c => c.Testo)).ToHashSet(NomeSql.Confronto);
        candidati.RemoveAll(veri.Contains);

        var assegnati = mappa.Voci.Select(v => v.Anonimo)
            .Concat(mappa.Commenti.Commenti.Select(c => Commenti.GestoreCommenti.Segnaposto(c.Numero))).ToHashSet(NomeSql.Confronto);
        return candidati.Any(assegnati.Contains) || candidati.Count >= MinimoSconosciuti ? candidati : [];
    }

    private static string Elenco(Func<Ruolo, bool> quali) =>
        string.Join("|", Enum.GetValues<Ruolo>().Where(quali).Select(FamigliaRuolo.Di).Distinct());
}
