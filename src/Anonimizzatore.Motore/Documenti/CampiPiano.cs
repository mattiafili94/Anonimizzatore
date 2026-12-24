using System.Text.RegularExpressions;

namespace Anonimizzatore.Motore.Documenti;

/// <summary>Che cosa contiene un attributo di un piano di esecuzione o del risultato di Query Store.</summary>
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

    /// <summary>T-SQL.</summary>
    Sql,

    /// <summary>Un'espressione nel formato dei piani (<c>[Vendite].[dbo].[Ordini].[Id]=[@id]</c>) o un valore.</summary>
    Espressione,

    TipoDato,

    /// <summary>Attributo che non conosciamo con un testo dentro: si toglie.</summary>
    Sconosciuto,
}

/// <summary>
/// L'elenco dei campi ammessi. È al contrario degli script: lì un nome ignoto resta in chiaro con un avviso, qui ciò che non è in elenco si
/// toglie, perché i campi sono tanti e ogni versione di SQL Server ne aggiunge.
/// </summary>
internal static partial class CampiPiano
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

    // Numeri (anche 1.2e-05, 16.0.4100.1), 0x..., sì/no, date e ore.
    [GeneratedRegex(@"^\s*(?:|true|false|[-+]?\d[\d.]*(?:[eE][-+]?\d+)?|0x[0-9A-Fa-f]*|\d{4}-\d\d-\d\d(?:[T ][\d:.]+(?:Z|[+-]\d\d:\d\d)?)?)\s*$")]
    private static partial Regex Tecnico();

    [GeneratedRegex(@"^[A-Za-z0-9_ ,:()/.\-]{0,80}$")]
    private static partial Regex ParolaFissa();
}
