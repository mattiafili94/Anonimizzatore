using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Anonimizzatore.Motore.Anonimizzazione;
using Anonimizzatore.Motore.Classificazione;

namespace Anonimizzatore.Motore.Documenti;

/// <summary>
/// Extended Events e deadlock. Come per Query Store l'app non si collega al server: dà due query di sola lettura da eseguire in SSMS, che
/// restituiscono una cella XML con gli eventi così come li scrive SQL Server. Si possono incollare anche eventi presi in altro modo: il grafo di
/// un deadlock (<c>.xdl</c>), la cella di un evento, il contenuto di un <c>ring_buffer</c>.
/// </summary>
/// <remarks>Provate su SQL Server 2019 e 2025.</remarks>
public static partial class ImportEventi
{
    /// <summary>Gli eventi di una sessione creata dal cliente (file oppure ring_buffer).</summary>
    public const string QueryEventi = """
        -- Anonimizzatore T-SQL: gli eventi di una sessione di Extended Events (solo lettura, non modifica niente).
        -- 1) Eseguila sul server del cliente, in qualsiasi database.  2) Nel risultato c'è una sola cella: fai clic per aprirla,
        --    poi Ctrl+A e Ctrl+C.  3) Incollala nell'app, in un riquadro di Anonimizza.
        SET NOCOUNT ON;

        DECLARE @Sessione sysname = N'',            -- nome della sessione; vuoto: l'unica che non è di SQL Server
                @Ore      int = 24,                 -- quante ore indietro guardare
                @Quanti   int = 100,                -- quanti eventi prendere al massimo
                @Ordina   varchar(20) = 'durata';   -- durata (i più lenti), cpu, letture oppure recenti

        -- La sessione: se il nome manca o è sbagliato si dice quali ci sono.
        DECLARE @Nomi nvarchar(1500), @Quante int;
        SELECT @Nomi = STRING_AGG(CAST(name AS nvarchar(max)), N', '), @Quante = COUNT(*)
        FROM sys.server_event_sessions
        WHERE name NOT IN (N'system_health', N'AlwaysOn_health', N'telemetry_xevents');

        IF @Sessione = N'' AND @Quante = 1 SET @Sessione = @Nomi;
        IF NOT EXISTS (SELECT 1 FROM sys.server_event_sessions WHERE name = @Sessione)
        BEGIN
            SET @Nomi = ISNULL(@Nomi, N'nessuna');
            RAISERROR(N'Scrivi in @Sessione il nome di una sessione di Extended Events. Su questo server: %s', 16, 1, @Nomi);
            RETURN;
        END;

        DECLARE @Da datetime2 = DATEADD(HOUR, -@Ore, SYSUTCDATETIME()), @File nvarchar(400);

        -- Prima i file della sessione (anche quelli vecchi: nome*.xel); senza file, la memoria (ring_buffer).
        SELECT @File = CAST(f.value AS nvarchar(400))
        FROM sys.server_event_sessions AS s
        JOIN sys.server_event_session_targets AS t ON t.event_session_id = s.event_session_id AND t.name = N'event_file'
        JOIN sys.server_event_session_fields AS f ON f.event_session_id = s.event_session_id AND f.object_id = t.target_id AND f.name = N'filename'
        WHERE s.name = @Sessione;
        IF @File LIKE N'%.xel' SET @File = LEFT(@File, LEN(@File) - 4);
        SET @File += N'*.xel';

        DECLARE @Eventi TABLE (n int IDENTITY PRIMARY KEY, tipo sysname, evento xml, quando datetime2, durata bigint, cpu bigint, letture bigint, posto int);
        DECLARE @Illeggibili int = 0;

        IF @File IS NOT NULL
        BEGIN
            INSERT @Eventi (tipo, evento, quando)
            SELECT object_name, TRY_CONVERT(xml, event_data), CAST(timestamp_utc AS datetime2)
            FROM sys.fn_xe_file_target_read_file(@File, NULL, NULL, NULL)
            WHERE CAST(timestamp_utc AS datetime2) > @Da AND event_data NOT LIKE N'%fn[_]xe[_]file[_]target[_]read[_]file%'; -- non questa query
        END
        ELSE
        BEGIN
            DECLARE @Memoria xml = (
                SELECT TOP (1) TRY_CONVERT(xml, t.target_data)
                FROM sys.dm_xe_sessions AS s
                JOIN sys.dm_xe_session_targets AS t ON t.event_session_address = s.address
                WHERE s.name = @Sessione AND t.target_name = N'ring_buffer');

            INSERT @Eventi (tipo, evento, quando)
            SELECT e.x.value('@name', 'sysname'), e.x.query('.'), e.x.value('@timestamp', 'datetime2')
            FROM @Memoria.nodes('/RingBufferTarget/event') AS e(x)
            WHERE e.x.value('@timestamp', 'datetime2') > @Da;
        END;

        -- Gli indirizzi interni di sqlservr.exe pesano molto e servono solo al supporto Microsoft.
        UPDATE @Eventi SET evento.modify('delete //stackFrames') WHERE tipo IN (N'xml_deadlock_report', N'blocked_process_report') AND evento IS NOT NULL;

        SELECT @Illeggibili = COUNT(*) FROM @Eventi WHERE evento IS NULL;

        UPDATE @Eventi
        SET durata = evento.value('(/event/data[@name="duration"]/value/text())[1]', 'bigint'),
            cpu = evento.value('(/event/data[@name="cpu_time"]/value/text())[1]', 'bigint'),
            letture = evento.value('(/event/data[@name="logical_reads"]/value/text())[1]', 'bigint')
        WHERE evento IS NOT NULL AND tipo <> N'error_reported' AND @Ordina <> 'recenti';

        -- Gli errori non hanno una durata: prima i più gravi.
        UPDATE @Eventi
        SET durata = g.gravita, cpu = g.gravita, letture = g.gravita
        FROM @Eventi AS e
        CROSS APPLY (SELECT e.evento.value('(/event/data[@name="severity"]/value/text())[1]', 'int') AS gravita) AS g
        WHERE e.evento IS NOT NULL AND e.tipo = N'error_reported' AND @Ordina <> 'recenti';

        -- Le query in una classifica sola; errori, blocchi, deadlock, attese... ognuno nella sua: così un tipo di evento molto frequente non
        -- toglie il posto agli altri.
        WITH Classifica AS (
            SELECT posto, ROW_NUMBER() OVER (
                       PARTITION BY CASE WHEN tipo LIKE N'%[_]completed' AND tipo NOT LIKE N'wait%' THEN N'query' ELSE tipo END
                       ORDER BY CASE @Ordina WHEN 'cpu' THEN cpu WHEN 'letture' THEN letture WHEN 'durata' THEN durata END DESC, quando DESC, n DESC) AS nuovo
            FROM @Eventi
            WHERE evento IS NOT NULL)
        UPDATE Classifica SET posto = nuovo;

        SELECT (
            SELECT 1 AS [@formato], @Sessione AS [@sessione], CAST(SERVERPROPERTY('ProductVersion') AS varchar(30)) AS [@versione_sql],
                   @Ordina AS [@ordine], CONVERT(varchar(33), @Da, 126) AS [@dal], CONVERT(varchar(33), SYSUTCDATETIME(), 126) AS [@al],
                   (SELECT COUNT(*) FROM @Eventi) AS [@eventi_trovati], NULLIF(@Illeggibili, 0) AS [@eventi_illeggibili],
                   (
                       SELECT x.evento AS [*]
                       FROM (SELECT TOP (@Quanti) evento, quando, n FROM @Eventi WHERE evento IS NOT NULL ORDER BY posto, quando DESC, n DESC) AS x
                       ORDER BY x.quando, x.n
                       FOR XML PATH(''), TYPE
                   )
            FOR XML PATH('EventiEstesi'), TYPE
        ) AS EventiEstesi;
        """;

    /// <summary>Gli ultimi deadlock, da <c>system_health</c>: c'è su tutti i server, senza preparare niente.</summary>
    public const string QueryDeadlock = """
        -- Anonimizzatore T-SQL: gli ultimi deadlock (solo lettura, non modifica niente).
        -- SQL Server li registra già da solo nella sessione system_health: non serve preparare niente. Uno appena successo compare dopo
        -- un paio di minuti.
        -- 1) Eseguila sul server del cliente, in qualsiasi database.  2) Nel risultato c'è una sola cella: fai clic per aprirla,
        --    poi Ctrl+A e Ctrl+C.  3) Incollala nell'app, in un riquadro di Anonimizza.
        SET NOCOUNT ON;

        DECLARE @Giorni int = 7,    -- quanti giorni indietro guardare (i file di system_health ne tengono di solito pochi)
                @Quanti int = 10;   -- quanti deadlock prendere al massimo, dal più recente

        DECLARE @Da datetime2 = DATEADD(DAY, -@Giorni, SYSUTCDATETIME());
        DECLARE @Eventi TABLE (n int IDENTITY PRIMARY KEY, evento xml, quando datetime2);

        INSERT @Eventi (evento, quando)
        SELECT TRY_CONVERT(xml, event_data), CAST(timestamp_utc AS datetime2)
        FROM sys.fn_xe_file_target_read_file(N'system_health*.xel', NULL, NULL, NULL)
        WHERE object_name = N'xml_deadlock_report' AND CAST(timestamp_utc AS datetime2) > @Da;

        -- Gli indirizzi interni di sqlservr.exe pesano molto e servono solo al supporto Microsoft.
        UPDATE @Eventi SET evento.modify('delete //stackFrames') WHERE evento IS NOT NULL;

        SELECT (
            SELECT 1 AS [@formato], N'system_health' AS [@sessione], CAST(SERVERPROPERTY('ProductVersion') AS varchar(30)) AS [@versione_sql],
                   'recenti' AS [@ordine], CONVERT(varchar(33), @Da, 126) AS [@dal], CONVERT(varchar(33), SYSUTCDATETIME(), 126) AS [@al],
                   (SELECT COUNT(*) FROM @Eventi) AS [@eventi_trovati],
                   (SELECT NULLIF(COUNT(*), 0) FROM @Eventi WHERE evento IS NULL) AS [@eventi_illeggibili],
                   (
                       SELECT x.evento AS [*]
                       FROM (SELECT TOP (@Quanti) evento, quando, n FROM @Eventi WHERE evento IS NOT NULL ORDER BY quando DESC, n DESC) AS x
                       ORDER BY x.quando, x.n
                       FOR XML PATH(''), TYPE
                   )
            FOR XML PATH('Deadlock'), TYPE
        ) AS Deadlock;
        """;

    private const int RigheMassime = 25;

    /// <summary>Che cosa manca nei dati, detto a chi li ha incollati.</summary>
    internal static IEnumerable<Avviso> Avvisi(XDocument documento)
    {
        var radice = documento.Root!;
        if (radice.Attribute("eventi_trovati")?.Value == "0")
            yield return new Avviso(Radice(documento, "Deadlock")
                ? "Nessun deadlock nel periodo scelto. Uno appena successo può comparire dopo un paio di minuti; per guardare più indietro aumenta @Giorni."
                : "Nessun evento nel periodo scelto: prova ad aumentare @Ore, e controlla che la sessione sia avviata.");
        if (radice.Attribute("eventi_illeggibili")?.Value is { } n)
            yield return new Avviso($"Eventi che SQL Server non ha potuto dare come XML: {n}. Non ci sono nel testo.");
    }

    private static bool Radice(XDocument documento, string nome) => documento.Root!.Name.LocalName == nome;

    /// <summary>
    /// Le tabelle da leggere per prime: deadlock, blocchi, query raggruppate, errori, attese. Sono commenti <c>--</c>, come la legenda. Si
    /// ricavano dal testo già anonimizzato, quindi non possono contenere altro.
    /// </summary>
    internal static string Riassunto(string anonimizzato)
    {
        var documento = AnonimizzatoreDocumenti.LeggiXml(anonimizzato);
        var radice = documento.Root!;
        var eventi = documento.Descendants("event").ToList();
        var sb = new StringBuilder();

        sb.Append("-- Eventi di SQL Server (Extended Events)");
        if (radice.Attribute("sessione") is { } sessione)
            sb.Append($", sessione {sessione.Value}, SQL Server {radice.Attribute("versione_sql")?.Value}, dal {Istante(radice.Attribute("dal"))} al " +
                      $"{Istante(radice.Attribute("al"))}: {eventi.Count} eventi su {radice.Attribute("eventi_trovati")?.Value} registrati");
        sb.AppendLine(". Tempi, letture e blocchi sono quelli veri; le ore sono UTC.");

        Deadlock(documento, sb);
        Blocchi(documento, sb);
        Query(eventi, sb);
        Errori(eventi, sb);
        Attese(eventi, sb);

        var altri = eventi.GroupBy(Tipo).Where(g => !EDiQuery(g.Key) && g.Key is not ("xml_deadlock_report" or "blocked_process_report" or "error_reported"
            or "wait_completed" or "wait_info")).Select(g => $"{g.Key} {g.Count()}").ToList();
        if (altri.Count > 0) sb.AppendLine("-- Altri eventi: " + string.Join(", ", altri) + ".");
        return sb.ToString().TrimEnd();
    }

    private static void Deadlock(XDocument documento, StringBuilder sb)
    {
        var numero = 0;
        foreach (var deadlock in documento.Descendants("deadlock"))
        {
            var quando = Istante(deadlock.Ancestors("event").FirstOrDefault()?.Attribute("timestamp"));
            sb.AppendLine($"-- Deadlock {++numero}{(quando.Length > 0 ? " (" + quando + ")" : "")}:");
            var vittime = deadlock.Descendants("victimProcess").Select(v => v.Attribute("id")?.Value).Append(deadlock.Attribute("victim")?.Value).ToHashSet();
            var risorse = deadlock.Elements("resource-list").Elements().ToList();
            foreach (var p in deadlock.Elements("process-list").Elements("process"))
            {
                var id = p.Attribute("id")?.Value;
                string Con(string lista, string voce) => string.Join("; ", risorse
                    .SelectMany(r => r.Elements(lista).Elements(voce).Where(x => x.Attribute("id")?.Value == id).Select(x => $"{x.Attribute("mode")?.Value} su {Risorsa(r)}"))
                    .Distinct());
                sb.AppendLine($"--   sessione {p.Attribute("spid")?.Value}{(vittime.Contains(id) ? " (VITTIMA)" : "")}, {p.Attribute("isolationlevel")?.Value}, in {InCorso(p)}");
                sb.AppendLine($"--     ha: {O(Con("owner-list", "owner"))}; aspetta: {O(Con("waiter-list", "waiter"))}");
            }
        }
    }

    private static string Risorsa(XElement risorsa) =>
        risorsa.Name.LocalName + (risorsa.Attribute("objectname") is { } o ? " " + o.Value : "") + (risorsa.Attribute("indexname") is { } i ? " (" + i.Value + ")" : "");

    /// <summary>Che cosa sta eseguendo un processo di un deadlock o di un blocco: la procedura e la riga, altrimenti il testo.</summary>
    private static string InCorso(XElement processo)
    {
        var frame = processo.Elements("executionStack").Elements("frame").FirstOrDefault(f => f.Attribute("procname")?.Value is not (null or "adhoc" or "unknown"));
        if (frame is not null) return $"{frame.Attribute("procname")!.Value} riga {frame.Attribute("line")?.Value}: {Corto(frame.Value)}";
        var testo = processo.Elements("inputbuf").Select(i => i.Value).FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));
        return testo is null ? "query non nota" : Corto(testo);
    }

    private static void Blocchi(XDocument documento, StringBuilder sb)
    {
        // Lo stesso blocco si ripete a ogni controllo del server, sempre più lungo: conta l'ultimo.
        var blocchi = documento.Descendants("blocked-process-report")
            .Select(b => (Report: b, Bloccato: b.Elements("blocked-process").Elements("process").FirstOrDefault(), Da: b.Elements("blocking-process").Elements("process").FirstOrDefault()))
            .Where(b => b.Bloccato is not null)
            .GroupBy(b => (b.Bloccato!.Attribute("spid")?.Value, b.Bloccato.Attribute("xactid")?.Value, b.Bloccato.Attribute("waitresource")?.Value))
            .Select(g => g.MaxBy(b => Numero(b.Bloccato!.Attribute("waittime")?.Value))).OrderByDescending(b => Numero(b.Bloccato!.Attribute("waittime")?.Value)).ToList();
        if (blocchi.Count == 0) return;
        sb.AppendLine("-- Blocchi, dal più lungo:");
        foreach (var (_, bloccato, da) in blocchi.Take(RigheMassime))
        {
            sb.AppendLine($"--   sessione {bloccato!.Attribute("spid")?.Value} ferma da {bloccato.Attribute("waittime")?.Value} ms su {bloccato.Attribute("waitresource")?.Value} " +
                          $"({bloccato.Attribute("lockMode")?.Value}), in {InCorso(bloccato)}");
            if (da is not null)
                sb.AppendLine($"--     la blocca la sessione {da.Attribute("spid")?.Value} ({da.Attribute("status")?.Value}, transazioni aperte {da.Attribute("trancount")?.Value}), in {InCorso(da)}");
        }
    }

    private static bool EDiQuery(string tipo) =>
        tipo is "rpc_completed" or "sql_batch_completed" or "sp_statement_completed" or "sql_statement_completed" or "module_end";

    private static void Query(List<XElement> eventi, StringBuilder sb)
    {
        var gruppi = eventi.Where(e => EDiQuery(Tipo(e)))
            .GroupBy(e => (Tipo: Tipo(e), Dove: Dato(e, "database_name"), Query: Raggruppa(Testo(e), Dato(e, "object_name"))))
            .Select(g => (g.Key, Eventi: g.ToList(), Durata: g.Sum(e => Numero(Dato(e, "duration"))))).OrderByDescending(g => g.Durata).ToList();
        if (gruppi.Count == 0) return;

        sb.AppendLine("-- Query uguali a meno dei valori, dalla più pesante. Una procedura (rpc, batch) comprende il tempo delle sue istruzioni (sp_statement): non sommarli.");
        sb.AppendLine("-- | evento | database | volte | durata tot. ms | media ms | max ms | CPU tot. ms | letture logiche | non riuscite | la più lenta (timestamp) | query |");
        sb.AppendLine("-- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |");
        foreach (var (chiave, gruppo, durata) in gruppi.Take(RigheMassime))
        {
            var lenta = gruppo.MaxBy(e => Numero(Dato(e, "duration")))!;
            sb.AppendLine("-- | " + string.Join(" | ", chiave.Tipo, O(chiave.Dove), gruppo.Count, Ms(durata), Ms(durata / gruppo.Count), Ms(Numero(Dato(lenta, "duration"))),
                Ms(gruppo.Sum(e => Numero(Dato(e, "cpu_time")))), Scrivi(gruppo.Sum(e => Numero(Dato(e, "logical_reads")))),
                gruppo.Count(e => Dato(e, "result", "text") is not (null or "OK")), lenta.Attribute("timestamp")?.Value, Corto(chiave.Query)) + " |");
        }
        if (gruppi.Count > RigheMassime) sb.AppendLine($"-- (altre {gruppi.Count - RigheMassime} query più leggere: sono nell'XML)");
    }

    private static void Errori(List<XElement> eventi, StringBuilder sb)
    {
        var gruppi = eventi.Where(e => Tipo(e) == "error_reported").GroupBy(e => (Numero: Dato(e, "error_number"), Gravita: Dato(e, "severity"), Messaggio: Dato(e, "message")))
            .OrderByDescending(g => Numero(g.Key.Gravita)).ThenByDescending(g => g.Count()).ToList();
        if (gruppi.Count == 0) return;
        sb.AppendLine("-- | errore | gravità | volte | messaggio |").AppendLine("-- | --- | --- | --- | --- |");
        foreach (var g in gruppi.Take(RigheMassime))
            sb.AppendLine($"-- | {g.Key.Numero} | {g.Key.Gravita} | {g.Count()} | {Corto(g.Key.Messaggio ?? "", 200)} |");
    }

    private static void Attese(List<XElement> eventi, StringBuilder sb)
    {
        var gruppi = eventi.Where(e => Tipo(e) is "wait_completed" or "wait_info").GroupBy(e => Dato(e, "wait_type", "text"))
            .Select(g => (g.Key, Volte: g.Count(), Ms: g.Sum(e => Numero(Dato(e, "duration"))))).OrderByDescending(g => g.Ms).ToList();
        if (gruppi.Count == 0) return;
        sb.AppendLine("-- | attesa | volte | ms |").AppendLine("-- | --- | --- | --- |");
        foreach (var (tipo, volte, ms) in gruppi.Take(RigheMassime)) sb.AppendLine($"-- | {tipo} | {volte} | {Scrivi(ms)} |");
    }

    // --- leggere un evento ---

    private static string Tipo(XElement evento) => evento.Attribute("name")?.Value ?? "?";

    private static string? Dato(XElement evento, string nome, string parte = "value") =>
        evento.Elements().FirstOrDefault(d => d.Attribute("name")?.Value == nome)?.Element(parte)?.Value is { Length: > 0 } v ? v : null;

    private static string Testo(XElement evento) => Dato(evento, "statement") ?? Dato(evento, "batch_text") ?? Dato(evento, "sql_text") ?? "";

    /// <summary>
    /// La query senza i suoi valori: <c>WHERE Id = 5</c> e <c>WHERE Id = 7</c> sono la stessa. Di <c>sp_executesql N'SELECT ...'</c> conta la query,
    /// di <c>exec usp_Calcola @Id=5</c> la procedura.
    /// </summary>
    internal static string Raggruppa(string testo, string? modulo)
    {
        if (testo.Length == 0 || testo.StartsWith('*')) return modulo ?? "testo nascosto da SQL Server";
        if (SqlInterno().Match(testo) is { Success: true } interno) testo = interno.Groups["q"].Value.Replace("''", "'");
        else if (SoloProcedura().Match(testo) is { Success: true } procedura) return "exec " + procedura.Groups["n"].Value;
        return Spazi().Replace(Valori().Replace(testo, "?"), " ").Trim();
    }

    [GeneratedRegex(@"^\s*(?:declare\s.*?)?exec(?:ute)?\s+(?:sys\.)?sp_(?:executesql|prepexec|prepare|cursoropen|cursorprepexec)\b(?:'\s*@(?:[^']|'')*'|[^'])*?'(?!\s*@)(?<q>(?:[^']|'')+)'", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex SqlInterno();

    [GeneratedRegex(@"^\s*exec(?:ute)?\s+(?<n>(?:[\w$#]+|\[[^\]]+\])(?:\.(?:[\w$#]+|\[[^\]]+\])?)*)(?:\s+(?!.*\b(?:select|insert|update|delete|exec)\b).*)?\s*;?\s*$", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex SoloProcedura();

    [GeneratedRegex(@"N?'(?:[^']|'')*'|(?<![\w@#$\]])(?:0x[0-9A-Fa-f]+|\d+(?:\.\d+)?)(?!\w)")]
    private static partial Regex Valori();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spazi();

    /// <summary>Su una riga e non troppo lungo; si taglia fra due parole, mai dentro un nome.</summary>
    private static string Corto(string testo, int massimo = 160)
    {
        testo = Spazi().Replace(testo, " ").Trim().Replace('|', '¦');
        if (testo.Length <= massimo) return testo;
        var spazio = testo.LastIndexOf(' ', massimo);
        return (spazio > 0 ? testo[..spazio] : "") + " ...";
    }

    private static string O(string? testo) => string.IsNullOrEmpty(testo) ? "-" : testo;

    private static decimal Numero(string? testo) => decimal.TryParse(testo, NumberStyles.Number, CultureInfo.InvariantCulture, out var n) ? n : 0;

    /// <summary>Le durate delle query sono in microsecondi.</summary>
    private static string Ms(decimal micro) => Scrivi(Math.Round(micro / 1000, 1));

    private static string Scrivi(decimal n) => n.ToString("0.###", CultureInfo.InvariantCulture);

    private static string Istante(XAttribute? data) => data is null ? "" : data.Value.Length >= 19 ? data.Value[..19].Replace('T', ' ') : data.Value;
}
