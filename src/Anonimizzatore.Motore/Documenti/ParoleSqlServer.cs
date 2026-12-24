using System.Collections.Frozen;
using System.Text.RegularExpressions;

namespace Anonimizzatore.Motore.Documenti;

/// <summary>
/// Le parole che SQL Server usa nei suoi messaggi, in inglese e in italiano (ricavate da <c>sys.messages</c>, dal registro degli errori e dai testi
/// di <c>sp_Blitz</c>). In un messaggio una parola che non è qui dentro non l'ha scritta SQL Server: è un nome o un dato del cliente.
/// Se una parola innocua diventa <c>val_NNN</c> si aggiunge a <c>ParoleSqlServer.txt</c>.
/// </summary>
internal static partial class ParoleSqlServer
{
    private static readonly FrozenSet<string> Parole = Carica();

    /// <summary>Una parola di SQL Server, un numero (anche con l'unità: <c>120ms</c>) o una sigla tecnica (<c>spid58s</c>, <c>CU32</c>).</summary>
    public static bool Nota(string parola) => Tecnica().IsMatch(parola) || Parole.Contains(parola);

    /// <summary>Vero se il testo è fatto solo di parole note.</summary>
    public static bool TutteNote(string testo) => Parola().Matches(testo).All(m => Nota(m.Value));

    private static FrozenSet<string> Carica()
    {
        using var flusso = typeof(ParoleSqlServer).Assembly.GetManifestResourceStream("ParoleSqlServer.txt")
            ?? throw new InvalidOperationException("Manca l'elenco delle parole di SQL Server.");
        using var lettore = new StreamReader(flusso);
        return lettore.ReadToEnd().Split([' ', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries).ToFrozenSet(StringComparer.OrdinalIgnoreCase);
    }

    [GeneratedRegex(@"[\p{L}\p{N}_#@$]+")]
    internal static partial Regex Parola();

    [GeneratedRegex(@"^(?:\p{L}|\d+(?:[a-z]|ms|sec|min|[kmgt]b|st|nd|rd|th|am|pm|bit)?|\d+T\d+Z?|spid\d+s?|KB\d+|CU\d+|SP\d+|x64|x86|0?x[0-9a-f]+|@@\w+)$", RegexOptions.IgnoreCase)]
    private static partial Regex Tecnica();
}
