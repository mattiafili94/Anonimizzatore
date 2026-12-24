using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Anonimizzatore.Motore.Documenti;

/// <summary>Che cosa contiene un campo (un attributo, o il testo di un elemento) di un documento XML di SQL Server.</summary>
internal enum Campo
{
    /// <summary>Numero, data, sì/no, hash, oppure una parola fissa di SQL Server (<c>PhysicalOp="Hash Match"</c>).</summary>
    Tecnico,

    Server,
    Database,
    Schema,
    Tabella,
    Indice,
    Alias,
    Colonna,
    Cursore,

    /// <summary>Un nome a più parti di procedura, funzione o altro oggetto (<c>[Vendite].[dbo].[usp_Calcola]</c>).</summary>
    Procedura,
    Funzione,
    Trigger,
    TabellaRemota,
    Oggetto,

    /// <summary>Un oggetto scritto senza parentesi quadre, con database e schema (<c>Vendite.dbo.Ordini</c>): deadlock e blocchi.</summary>
    TabellaConPunti,
    ProceduraConPunti,

    /// <summary>Il solo nome di una procedura, funzione o trigger, senza parentesi quadre (<c>object_name</c> degli eventi).</summary>
    Modulo,

    Login,
    Sessione,

    /// <summary>Il programma collegato (<c>client_app_name</c>): quelli noti restano, gli altri diventano un valore.</summary>
    Programma,

    /// <summary>Il nome di una transazione: di SQL Server (<c>user_transaction</c>) o scelto dal cliente (<c>BEGIN TRAN Nome</c>).</summary>
    Transazione,

    /// <summary>La risorsa bloccata (<c>KEY: 5:72057594047234048 (8194443284a0)</c>).</summary>
    Risorsa,

    /// <summary>Il testo di un errore, con dentro nomi e valori: vedi <see cref="MessaggioErrore"/>.</summary>
    Messaggio,

    /// <summary>T-SQL.</summary>
    Sql,

    /// <summary>Un'espressione nel formato dei piani (<c>[Vendite].[dbo].[Ordini].[Id]=[@id]</c>) o un valore.</summary>
    Espressione,

    TipoDato,

    // --- solo griglie e messaggi (vedi LettoreGriglia e LettoreMessaggi) ---

    /// <summary>Un dato, o una parola che SQL Server non usa: diventa <c>val_001</c>.</summary>
    Dato,

    /// <summary>Un percorso, un host, un URL, un indirizzo IP o email.</summary>
    Percorso,

    /// <summary>Il nome logico di un file.</summary>
    File,

    Job,
    RuoloDb,
    GruppoDisponibilita,

    /// <summary>Una password: si cancella.</summary>
    Password,

    /// <summary>Testo fatto solo di parole di SQL Server: si cambiano i nomi già in mappa e le parole della blacklist.</summary>
    Prosa,

    /// <summary>Campo che non conosciamo con un testo dentro: si toglie.</summary>
    Sconosciuto,
}

/// <summary>
/// L'elenco dei campi ammessi. È al contrario degli script: lì un nome ignoto resta in chiaro con un avviso, qui ciò che non è in elenco si
/// toglie, perché i campi sono tanti e ogni versione di SQL Server ne aggiunge.
/// </summary>
internal static partial class CampiDocumento
{
    // Attributi il cui valore è una parola fissa di SQL Server.
    private static readonly HashSet<string> ParoleFisse = new(StringComparer.Ordinal)
    {
        "ActualExecutionMode", "ActualJoinType", "AggType", "CompareOp", "ConvertIssue", "CursorActualType", "CursorConcurrency",
        "CursorRequestedType", "EstimatedExecutionMode", "EstimatedJoinType", "GrantWarningKind", "IndexKind", "LogicalOp", "PhysicalOp",
        "NonParallelPlanReason", "Operation", "OperationType", "PartitioningType", "ScanDirection", "ScanType", "Scope", "SetPredicateType",
        "StatementOptmEarlyAbortReason", "StatementOptmLevel", "StatementType", "Storage", "UDXName", "Usage", "WaitType",
        "IsMemoryGrantFeedbackAdjusted", "QueryStoreStatementHintSource", "ContainsInterleavedExecutionCandidates", "Build", "Version",

        // Query Store (i nomi li sceglie ImportQueryStore.Query)
        "stato", "cattura", "ordine", "parametrizzazione", "forzatura_fallita", "categoria",

        // Eventi: i nomi di eventi e campi li decide SQL Server.
        "package", "handle",

        // Deadlock e blocchi
        "id", "victim", "lockMode", "status", "isolationlevel", "mode", "requestType", "subresource", "classid",
    };

    public static Campo Di(string elemento, string attributo, string valore)
    {
        var campo = attributo switch
        {
            "Server" or "RemoteSource" => Campo.Server,
            "database" or "Database" or "PlanGuideDB" or "TemplatePlanGuideDB" => Campo.Database,
            "Schema" => Campo.Schema,
            "Table" => Campo.Tabella,
            "Index" or "Statistics" => Campo.Indice,
            "Alias" => Campo.Alias,
            "Column" => Campo.Colonna,
            "Name" when elemento == "Column" => Campo.Colonna,
            "name" when elemento is "event" or "data" or "action" or "type" => Campo.Tecnico,
            "sessione" => Campo.Sessione,
            "procname" => Campo.ProceduraConPunti,
            "objectname" => Campo.TabellaConPunti,
            "indexname" when !Tecnico().IsMatch(valore) => Campo.Indice,
            "currentdbname" or "databaseName" => Campo.Database,
            "hostname" => Campo.Server,
            "loginname" => Campo.Login,
            "clientapp" => Campo.Programma,
            "transactionname" => Campo.Transazione,
            "waitresource" => Campo.Risorsa,
            "CursorName" => Campo.Cursore,
            "ProcName" => elemento == "UDF" ? Campo.Funzione : Campo.Procedura,
            "procedura" => Campo.Procedura,
            "funzione" => Campo.Funzione,
            "trigger" => Campo.Trigger,
            "FunctionName" => valore.Contains('[') || valore.Contains('.') ? Campo.Funzione : Campo.Tecnico,
            "RemoteObject" => Campo.TabellaRemota,
            "PlanGuideName" or "TemplatePlanGuideName" or "Assembly" or "Class" or "Method" => Campo.Oggetto,
            "testo" or "StatementText" or "ParameterizedText" or "RemoteQuery" => Campo.Sql,
            "ScalarString" or "Expression" or "ConstValue" or "ParameterCompiledValue" or "ParameterRuntimeValue" => Campo.Espressione,
            "DataType" or "ParameterDataType" => Campo.TipoDato,
            _ => Campo.Sconosciuto,
        };
        if (campo == Campo.Tecnico) return ParolaFissa().IsMatch(valore) ? Campo.Tecnico : Campo.Sconosciuto;
        if (campo != Campo.Sconosciuto) return campo;
        return Tecnico().IsMatch(valore) || (ParoleFisse.Contains(attributo) && ParolaFissa().IsMatch(valore)) ? Campo.Tecnico : Campo.Sconosciuto;
    }

    /// <summary>Tutti i campi di un documento: gli attributi e i testi fra i tag.</summary>
    public static IEnumerable<(XObject Nodo, Campo Campo, string Valore)> Elenca(XDocument documento)
    {
        foreach (var elemento in documento.Descendants())
        {
            foreach (var a in elemento.Attributes().Where(a => !a.IsNamespaceDeclaration))
                yield return (a, Di(elemento.Name.LocalName, a.Name.LocalName, a.Value), a.Value);
            foreach (var t in elemento.Nodes().OfType<XText>().Where(t => !string.IsNullOrWhiteSpace(t.Value)))
                yield return (t, DiTesto(elemento, t.Value), t.Value);
        }
    }

    /// <summary>
    /// Il testo fra i tag. Negli eventi il campo è <c>&lt;data name="statement"&gt;&lt;value&gt;...</c> (o <c>action</c>); nei deadlock sono testo le
    /// istruzioni in esecuzione. I piani non ne hanno.
    /// </summary>
    private static Campo DiTesto(XElement elemento, string valore)
    {
        var contenitore = elemento.Parent;
        var inEvento = contenitore?.Name.LocalName is "data" or "action";
        switch (elemento.Name.LocalName)
        {
            case "frame" or "inputbuf":
                return SenzaTesto().IsMatch(valore) ? Campo.Tecnico : Campo.Sql;
            // Il nome di un valore numerico: <value>3</value><text>ABORT</text>. L'elenco dei nomi è di SQL Server.
            case "text" when inEvento && Tecnico().IsMatch(contenitore!.Elements().FirstOrDefault(e => e.Name.LocalName == "value")?.Value ?? "nome"):
                return ParolaFissa().IsMatch(valore) ? Campo.Tecnico : Campo.Sconosciuto;
            case "value" when inEvento:
                break;
            default:
                return Campo.Sconosciuto;
        }

        return contenitore!.Attribute("name")?.Value switch
        {
            // Quando c'è di mezzo una password SQL Server nasconde da solo il testo: *password-------
            "statement" or "batch_text" or "sql_text" or "options_text" => TestoNascosto().IsMatch(valore) ? Campo.Tecnico : Campo.Sql,
            "database_name" or "source_database_name" => Campo.Database,
            "server_instance_name" or "client_hostname" or "server_name" => Campo.Server,
            "username" or "nt_username" or "server_principal_name" or "session_nt_username" or "session_server_principal_name" => Campo.Login,
            "client_app_name" or "application_name" => Campo.Programma,
            "object_name" => Campo.Modulo,
            "message" => Campo.Messaggio,
            "wait_resource" or "resource_description" => Campo.Risorsa,
            "plan_handle" or "parameterized_plan_handle" or "sql_handle" or "options" or "attach_activity_id" or "attach_activity_id_xfer" or "activity_id"
                => Esadecimale().IsMatch(valore) ? Campo.Tecnico : Campo.Sconosciuto,
            _ => Tecnico().IsMatch(valore) ? Campo.Tecnico : Campo.Sconosciuto,
        };
    }

    [GeneratedRegex(@"^\s*(?:unknown|Proc \[Database Id = \d+ Object Id = -?\d+\])\s*$")]
    private static partial Regex SenzaTesto();

    [GeneratedRegex(@"^\*[A-Za-z ]+-{5,}$")]
    private static partial Regex TestoNascosto();

    // Anche un GUID con il numero di sequenza: DB6C57EB-ACB0-0648-2005-73452C375F1A-3.
    [GeneratedRegex(@"^[0-9A-Fa-f\-]+$")]
    private static partial Regex Esadecimale();

    // Numeri (anche 1.2e-05, 16.0.4100.1), 0x..., sì/no, date e ore.
    [GeneratedRegex(@"^\s*(?:|true|false|[-+]?\d[\d.]*(?:[eE][-+]?\d+)?|0x[0-9A-Fa-f]*|\d{4}-\d\d-\d\d(?:[T ][\d:.]+(?:Z|[+-]\d\d:\d\d)?)?)\s*$")]
    private static partial Regex Tecnico();

    [GeneratedRegex(@"^[A-Za-z0-9_ ,:()/.*\-]{0,80}$")]
    private static partial Regex ParolaFissa();
}
