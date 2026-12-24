using System.Text.RegularExpressions;

namespace Anonimizzatore.Motore.Documenti;

/// <summary>Che cosa è stato incollato.</summary>
public enum TipoDocumento
{
    /// <summary>Uno script T-SQL (tutto ciò che non è XML).</summary>
    Sql,

    /// <summary>Un piano di esecuzione (<c>.sqlplan</c>, showplan XML).</summary>
    PianoEsecuzione,

    /// <summary>Le query più pesanti di Query Store, estratte con <see cref="ImportQueryStore.Query"/>: testi, tempi, attese e piani.</summary>
    QueryStore,

    /// <summary>Il grafo di un deadlock (<c>.xdl</c>, <c>xml_deadlock_report</c>).</summary>
    Deadlock,

    /// <summary>Eventi di Extended Events.</summary>
    ExtendedEvents,

    /// <summary>La griglia dei risultati copiata da SSMS (celle separate da tabulazioni): <c>sp_WhoIsActive</c>, <c>sp_Blitz</c>, DMV...</summary>
    Griglia,

    /// <summary>Messaggi di SQL Server: ERRORLOG, storico dei job, errori, <c>STATISTICS IO</c>, <c>DBCC</c>.</summary>
    Messaggi,

    /// <summary>Un altro XML.</summary>
    XmlSconosciuto,
}

/// <summary>
/// Riconosce i documenti XML, le griglie e i messaggi di SQL Server. Letto come T-SQL un XML passerebbe quasi tutto in chiaro (per ScriptDom gli attributi tra
/// virgolette sono identificatori), quindi va deciso <b>prima</b> di chiamare il motore degli script.
/// </summary>
public static partial class Riconoscitore
{
    public static TipoDocumento Riconosci(string testo)
    {
        ArgumentNullException.ThrowIfNull(testo);
        if (!Inizio().IsMatch(testo)) // nessuno script T-SQL inizia con "<nome"
            return LettoreMessaggi.Riconosce(testo) ? TipoDocumento.Messaggi : LettoreGriglia.Riconosce(testo) ? TipoDocumento.Griglia : TipoDocumento.Sql;

        return PrimoElemento().Match(testo).Groups["n"].Value.ToLowerInvariant() switch
        {
            "showplanxml" => TipoDocumento.PianoEsecuzione,
            "querystore" => TipoDocumento.QueryStore,
            "deadlock" or "deadlock-list" or "textdata" => TipoDocumento.Deadlock,
            // Il report di un blocco è fatto come un deadlock, ma ha un nome suo.
            "eventiestesi" or "event" or "events" or "ringbuffertarget" or "blocked-process-report" =>
                NomeEvento().Matches(testo) is { Count: > 0 } eventi && eventi.All(e => e.Groups["n"].Value == "xml_deadlock_report")
                    ? TipoDocumento.Deadlock : TipoDocumento.ExtendedEvents,
            _ => TipoDocumento.XmlSconosciuto,
        };
    }

    /// <summary>
    /// Vero se dentro un testo che <b>non</b> è XML c'è un pezzo di piano, deadlock o evento (un piano incollato con l'intestazione della
    /// griglia, <c>USE PLAN N'&lt;ShowPlanXML...'</c>): il motore degli script non lo sa leggere e i suoi nomi resterebbero in chiaro.
    /// </summary>
    public static bool ContieneDocumento(string testo) => PezzoDiDocumento().IsMatch(testo);

    [GeneratedRegex(@"^[\s\uFEFF\u200B]*<[?!\p{L}_]")]
    private static partial Regex Inizio();

    [GeneratedRegex(@"<event\s+name\s*=\s*[""'](?<n>\w+)")]
    private static partial Regex NomeEvento();

    // Salta la dichiarazione <?xml ...?>, i commenti e il prefisso del namespace.
    [GeneratedRegex(@"^[\s\uFEFF\u200B]*(?:(?:<\?.*?\?>|<!--.*?-->)\s*)*<(?:[\w.\-]+:)?(?<n>[\w.\-]+)", RegexOptions.Singleline)]
    private static partial Regex PrimoElemento();

    [GeneratedRegex(@"<(?:[\w.\-]+:)?(?:ShowPlanXML|QueryStore|EventiEstesi|blocked-process-report|StmtSimple|QueryPlan|RelOp|deadlock(?:-list)?|process-list|executionStack|event\s+name\s*=\s*(?:""|'))", RegexOptions.IgnoreCase)]
    private static partial Regex PezzoDiDocumento();
}
