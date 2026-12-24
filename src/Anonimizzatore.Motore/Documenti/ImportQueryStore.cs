using System.Globalization;
using System.Text;
using System.Xml.Linq;
using Anonimizzatore.Motore.Anonimizzazione;
using Anonimizzatore.Motore.Classificazione;

namespace Anonimizzatore.Motore.Documenti;

/// <summary>
/// Query Store. L'app non si collega al server: dà una <see cref="Query"/> di sola lettura da eseguire in SSMS; il risultato è una sola cella
/// XML da incollare. Tutto sta negli attributi e i piani sono quelli di SQL Server, così si legge come un piano di esecuzione
/// (<see cref="DocumentoXml"/>, <see cref="CampiDocumento"/>).
/// </summary>
/// <remarks>Provata su SQL Server 2019 e 2025. Usa solo colonne che esistono già nel 2019.</remarks>
public static class ImportQueryStore
{
    public const string Query = """
        -- Anonimizzatore T-SQL: le query più pesanti di Query Store (solo lettura, non modifica niente).
        -- 1) Eseguila nel database del cliente (non in master).  2) Nel risultato c'è una sola cella: fai clic per aprirla,
        --    poi Ctrl+A e Ctrl+C.  3) Incollala nell'app, in un riquadro di Anonimizza.
        SET NOCOUNT ON;

        DECLARE @Giorni  int = 7,               -- quanti giorni indietro guardare
                @Quante  int = 10,              -- quante query prendere
                @Ordina  varchar(20) = 'durata';  -- durata, cpu, letture oppure esecuzioni (totali del periodo)

        DECLARE @Da datetimeoffset = DATEADD(DAY, -@Giorni, SYSDATETIMEOFFSET());

        DECLARE @Piani TABLE (plan_id bigint PRIMARY KEY, query_id bigint, esecuzioni bigint, annullate bigint, errori bigint,
            durata float, durata_max float, cpu float, cpu_max float, letture float, letture_fisiche float, scritture float,
            righe float, memoria float, dop_max bigint, prima datetimeoffset, ultima datetimeoffset);

        -- Medie per intervallo: per sommarle vanno moltiplicate per le esecuzioni. Tempi in microsecondi, memoria in pagine da 8 KB.
        INSERT @Piani
        SELECT s.plan_id, p.query_id, SUM(s.count_executions),
               SUM(CASE WHEN s.execution_type = 3 THEN s.count_executions ELSE 0 END),
               SUM(CASE WHEN s.execution_type = 4 THEN s.count_executions ELSE 0 END),
               SUM(s.avg_duration * s.count_executions), MAX(s.max_duration),
               SUM(s.avg_cpu_time * s.count_executions), MAX(s.max_cpu_time),
               SUM(s.avg_logical_io_reads * s.count_executions), SUM(s.avg_physical_io_reads * s.count_executions),
               SUM(s.avg_logical_io_writes * s.count_executions), SUM(s.avg_rowcount * s.count_executions),
               MAX(s.max_query_max_used_memory), MAX(s.max_dop), MIN(s.first_execution_time), MAX(s.last_execution_time)
        FROM sys.query_store_runtime_stats AS s
        JOIN sys.query_store_runtime_stats_interval AS i ON i.runtime_stats_interval_id = s.runtime_stats_interval_id
        JOIN sys.query_store_plan AS p ON p.plan_id = s.plan_id
        JOIN sys.query_store_query AS q ON q.query_id = p.query_id
        JOIN sys.query_store_query_text AS t ON t.query_text_id = q.query_text_id
        WHERE i.end_time > @Da AND q.is_internal_query = 0 AND t.query_sql_text NOT LIKE N'%query[_]store[_]%' -- non questa query
        GROUP BY s.plan_id, p.query_id;

        DECLARE @Query TABLE (query_id bigint PRIMARY KEY, posto int, piani int);

        INSERT @Query
        SELECT TOP (@Quante) query_id,
               ROW_NUMBER() OVER (ORDER BY SUM(CASE @Ordina WHEN 'cpu' THEN cpu WHEN 'letture' THEN letture WHEN 'esecuzioni' THEN esecuzioni ELSE durata END) DESC, query_id),
               COUNT(*)
        FROM @Piani
        GROUP BY query_id
        ORDER BY 2;

        -- L'XML non ammette i caratteri di controllo: nel testo delle query diventano spazi.
        DECLARE @Vietati nvarchar(40) = N'', @n int = 1;
        WHILE @n < 32
        BEGIN
            IF @n NOT IN (9, 10, 13) SET @Vietati += NCHAR(@n);
            SET @n += 1;
        END;

        SELECT (
            SELECT 1 AS [@formato], DB_NAME() AS [@database], CAST(SERVERPROPERTY('ProductVersion') AS varchar(30)) AS [@versione_sql],
                   o.actual_state_desc AS [@stato], o.query_capture_mode_desc AS [@cattura], @Ordina AS [@ordine],
                   CONVERT(varchar(33), @Da, 126) AS [@dal], CONVERT(varchar(33), SYSDATETIMEOFFSET(), 126) AS [@al],
                   (
                       SELECT q.query_id AS [@id], CONVERT(varchar(20), qq.query_hash, 1) AS [@query_hash], q.piani AS [@piani_usati],
                              CASE WHEN ob.type IN ('P', 'PC') THEN QUOTENAME(OBJECT_SCHEMA_NAME(qq.object_id)) + N'.' + QUOTENAME(ob.name) END AS [@procedura],
                              CASE WHEN ob.type IN ('FN', 'IF', 'TF') THEN QUOTENAME(OBJECT_SCHEMA_NAME(qq.object_id)) + N'.' + QUOTENAME(ob.name) END AS [@funzione],
                              CASE WHEN ob.type = 'TR' THEN QUOTENAME(OBJECT_SCHEMA_NAME(qq.object_id)) + N'.' + QUOTENAME(ob.name) END AS [@trigger],
                              qq.query_parameterization_type_desc AS [@parametrizzazione],
                              TRANSLATE(t.query_sql_text COLLATE Latin1_General_BIN2, @Vietati, SPACE(LEN(@Vietati + N'.') - 1)) AS [@testo],
                              (
                                  SELECT x.plan_id AS [@id], CONVERT(varchar(20), p.query_plan_hash, 1) AS [@plan_hash], x.esecuzioni AS [@esecuzioni],
                                         NULLIF(x.annullate, 0) AS [@annullate], NULLIF(x.errori, 0) AS [@interrotte_da_errore],
                                         CAST(x.durata / 1000 AS decimal(18, 1)) AS [@durata_totale_ms],
                                         CAST(x.durata / 1000 / x.esecuzioni AS decimal(18, 3)) AS [@durata_media_ms],
                                         CAST(x.durata_max / 1000 AS decimal(18, 3)) AS [@durata_max_ms],
                                         CAST(x.cpu / 1000 AS decimal(18, 1)) AS [@cpu_totale_ms],
                                         CAST(x.cpu / 1000 / x.esecuzioni AS decimal(18, 3)) AS [@cpu_media_ms],
                                         CAST(x.cpu_max / 1000 AS decimal(18, 3)) AS [@cpu_max_ms],
                                         CAST(x.letture AS decimal(18, 0)) AS [@letture_logiche_totali],
                                         CAST(x.letture / x.esecuzioni AS decimal(18, 1)) AS [@letture_logiche_medie],
                                         CAST(x.letture_fisiche / x.esecuzioni AS decimal(18, 1)) AS [@letture_fisiche_medie],
                                         CAST(x.scritture / x.esecuzioni AS decimal(18, 1)) AS [@scritture_medie],
                                         CAST(x.righe / x.esecuzioni AS decimal(18, 1)) AS [@righe_medie],
                                         CAST(x.memoria * 8 AS decimal(18, 0)) AS [@memoria_max_kb], x.dop_max AS [@parallelismo_max],
                                         CONVERT(varchar(33), x.prima, 126) AS [@prima_esecuzione], CONVERT(varchar(33), x.ultima, 126) AS [@ultima_esecuzione],
                                         p.compatibility_level AS [@compatibilita], NULLIF(CAST(p.is_forced_plan AS int), 0) AS [@piano_forzato],
                                         NULLIF(p.last_force_failure_reason_desc, N'NONE') AS [@forzatura_fallita],
                                         CASE WHEN TRY_CONVERT(xml, p.query_plan) IS NULL THEN 1 END AS [@piano_illeggibile],
                                         (
                                             SELECT w.wait_category_desc AS [@categoria], SUM(w.total_query_wait_time_ms) AS [@ms]
                                             FROM sys.query_store_wait_stats AS w
                                             JOIN sys.query_store_runtime_stats_interval AS i ON i.runtime_stats_interval_id = w.runtime_stats_interval_id
                                             WHERE w.plan_id = x.plan_id AND i.end_time > @Da
                                             GROUP BY w.wait_category_desc
                                             ORDER BY SUM(w.total_query_wait_time_ms) DESC
                                             FOR XML PATH('Attesa'), TYPE
                                         ),
                                         TRY_CONVERT(xml, p.query_plan)
                                  FROM (SELECT TOP (3) * FROM @Piani AS y WHERE y.query_id = q.query_id ORDER BY y.durata DESC) AS x -- al massimo 3 piani per query
                                  JOIN sys.query_store_plan AS p ON p.plan_id = x.plan_id
                                  ORDER BY x.durata DESC
                                  FOR XML PATH('Piano'), TYPE
                              )
                       FROM @Query AS q
                       JOIN sys.query_store_query AS qq ON qq.query_id = q.query_id
                       JOIN sys.query_store_query_text AS t ON t.query_text_id = qq.query_text_id
                       LEFT JOIN sys.objects AS ob ON ob.object_id = qq.object_id
                       ORDER BY q.posto
                       FOR XML PATH('Query'), TYPE
                   )
            FROM sys.database_query_store_options AS o
            FOR XML PATH('QueryStore'), TYPE
        ) AS QueryStore;
        """;

    /// <summary>Che cosa manca nei dati, detto a chi li ha incollati.</summary>
    internal static IEnumerable<Avviso> Avvisi(XDocument documento)
    {
        var radice = documento.Root!;
        if (!radice.Elements("Query").Any())
            yield return new Avviso(radice.Attribute("stato")?.Value is "OFF"
                ? "Query Store è spento in questo database: non ci sono query da analizzare."
                : "Non c'è nessuna query nel periodo scelto: prova ad aumentare @Giorni.");

        var illeggibili = radice.Descendants("Piano").Count(p => p.Attribute("piano_illeggibile") is not null);
        if (illeggibili > 0)
            yield return new Avviso($"Piani che SQL Server non ha potuto dare come XML (troppo annidati): {illeggibili}. Restano i loro tempi.");
    }

    /// <summary>
    /// La tabella da leggere per prima: una riga per query, dalla più pesante. Sono commenti <c>--</c>, come la legenda. Si ricava dal testo
    /// già anonimizzato, quindi non può contenere altro.
    /// </summary>
    internal static string Riassunto(string anonimizzato)
    {
        var radice = AnonimizzatoreDocumenti.LeggiXml(anonimizzato).Root!;
        string V(string nome) => radice.Attribute(nome)?.Value ?? "?";

        var sb = new StringBuilder();
        sb.AppendLine($"-- Query Store di {V("database")}, SQL Server {V("versione_sql")}, dal {Giorno(V("dal"))} al {Giorno(V("al"))}: " +
                      $"le query più pesanti per {V("ordine")}. Tempi, letture ed esecuzioni sono quelli veri.");
        sb.AppendLine("-- Totali del periodo, sommando i piani elencati (al massimo 3 per query). Più piani per la stessa query: confrontali.");
        sb.AppendLine("-- | query id | in | esecuzioni | durata tot. ms | durata media ms | CPU tot. ms | letture logiche tot. | piani usati | attesa principale |");
        sb.AppendLine("-- | --- | --- | --- | --- | --- | --- | --- | --- | --- |");
        foreach (var query in radice.Elements("Query"))
        {
            var piani = query.Elements("Piano").ToList();
            var esecuzioni = piani.Sum(p => Numero(p, "esecuzioni"));
            var durata = piani.Sum(p => Numero(p, "durata_totale_ms"));
            var attesa = piani.Elements("Attesa").GroupBy(a => a.Attribute("categoria")?.Value)
                .Select(g => (Categoria: g.Key, Ms: g.Sum(a => Numero(a, "ms")))).OrderByDescending(a => a.Ms).FirstOrDefault();
            var dove = query.Attribute("procedura") ?? query.Attribute("funzione") ?? query.Attribute("trigger");

            sb.AppendLine("-- | " + string.Join(" | ",
                query.Attribute("id")?.Value, dove?.Value ?? "query diretta", Scrivi(esecuzioni), Scrivi(durata),
                Scrivi(esecuzioni > 0 ? Math.Round(durata / esecuzioni, 1) : 0), Scrivi(piani.Sum(p => Numero(p, "cpu_totale_ms"))),
                Scrivi(piani.Sum(p => Numero(p, "letture_logiche_totali"))), query.Attribute("piani_usati")?.Value,
                attesa.Ms > 0 ? $"{attesa.Categoria} {Scrivi(attesa.Ms)} ms" : "nessuna") + " |");
        }
        return sb.ToString().TrimEnd();
    }

    private static decimal Numero(XElement elemento, string attributo) =>
        decimal.TryParse(elemento.Attribute(attributo)?.Value, NumberStyles.Number, CultureInfo.InvariantCulture, out var n) ? n : 0;

    private static string Scrivi(decimal n) => n.ToString("0.###", CultureInfo.InvariantCulture);

    private static string Giorno(string data) => data.Length >= 16 ? data[..16].Replace('T', ' ') : data;
}
