using System.Text;
using System.Text.RegularExpressions;
using Anonimizzatore.Motore.Classificazione;

namespace Anonimizzatore.Motore.Documenti;

/// <summary>
/// Le espressioni dei piani (<c>ScalarString</c>, valori dei parametri): somigliano a T-SQL ma non lo sono
/// (<c>[Vendite].[dbo].[Ordini].[Id] as [o].[Id]=[@id]</c>), quindi non le legge ScriptDom. Qui si dividono in stringhe, nomi a più parti e
/// resto (parole chiave, funzioni di SQL Server, numeri, simboli), che non si tocca.
/// </summary>
internal static partial class EspressionePiano
{
    /// <summary>Una parte di un nome, con le sue parentesi se c'erano.</summary>
    public readonly record struct Parte(string Testo)
    {
        public bool TraParentesi => Testo.StartsWith('[');
        public string Nome => Mappa.NomeSql.Normalizza(Testo);
    }

    /// <param name="nomi">Riscrive un nome a più parti; il secondo argomento dice se è chiamato come una funzione.</param>
    /// <param name="stringa">Riscrive il contenuto di una stringa; il secondo argomento è il nome con cui si confronta.</param>
    public static string Riscrivi(string testo, Func<IReadOnlyList<Parte>, bool, IReadOnlyList<string>> nomi, Func<string, string?, string> stringa)
    {
        var sb = new StringBuilder(testo.Length);
        var ultimo = 0;
        string? precedente = null; // l'ultimo nome incontrato, finché in mezzo c'è solo un confronto
        foreach (Match m in Pezzo().Matches(testo))
        {
            var fra = testo[ultimo..m.Index];
            if (!SoloConfronto().IsMatch(fra)) precedente = null;
            sb.Append(fra);
            ultimo = m.Index + m.Length;

            if (m.Groups["s"].Success)
            {
                var contenuto = m.Groups["s"].Value.Replace("''", "'");
                sb.Append(m.Groups["n"].Value).Append('\'').Append(stringa(contenuto, precedente ?? NomeDopo(testo, ultimo)).Replace("'", "''"));
                if (m.Groups["fine"].Length > 0) sb.Append('\'');
                precedente = null;
            }
            else if (m.Groups["x"].Success)
            {
                var password = (precedente ?? NomeDopo(testo, ultimo)) is { } nome && NomiParlanti.Da(nome) == Contenuto.Password;
                sb.Append(password ? "0x00" : m.Value);
                precedente = null;
            }
            else
            {
                var parti = Dividi(m.Value);
                var nuove = nomi(parti, ChiamataDiFunzione().IsMatch(testo, ultimo));
                var k = 0;
                sb.Append(SostituisciParti(m.Value, _ => nuove[k++]));

                if (parti.Count > 1 || parti[0].TraParentesi || parti[0].Testo.StartsWith('@')) precedente = parti[^1].Nome;
                else if (!m.Value.Equals("like", StringComparison.OrdinalIgnoreCase)) precedente = null;
            }
        }
        return sb.Append(testo, ultimo, testo.Length - ultimo).ToString();
    }

    /// <summary>Sostituisce ogni parte di un nome; i punti restano quelli che erano, anche doppi (<c>[Vendite]..[Ordini]</c>).</summary>
    public static string SostituisciParti(string nome, Func<string, string> parte) => Parti().Replace(nome, m => parte(m.Value));

    /// <summary>I nomi delle parti di un nome completo (<c>[Vendite].[dbo].[usp_Calcola]</c>).</summary>
    public static IReadOnlyList<Parte> Dividi(string nome) => [.. Parti().Matches(nome).Select(p => new Parte(p.Value))];

    private static string? NomeDopo(string testo, int da) =>
        DopoIlValore().Match(testo, da) is { Success: true } m ? Mappa.NomeSql.Normalizza(Parti().Matches(m.Groups["c"].Value)[^1].Value) : null;

    private const string UnaParte = @"(?:\[(?:[^\]]|\]\])*\]|""(?:[^""]|"""")*""|[\p{L}_#@][\w#$@]*)";

    // Una stringa può essere tagliata (senza l'apice finale). Fra due punti la parte può mancare: [Vendite]..[Ordini].
    [GeneratedRegex(@"(?<![\w@#$])(?<n>[Nn]?)'(?<s>(?:[^']|'')*)(?<fine>'|$)|(?<x>0x[0-9A-Fa-f]+)|" + UnaParte + @"(?:\.+" + UnaParte + ")*")]
    private static partial Regex Pezzo();

    [GeneratedRegex(UnaParte)]
    private static partial Regex Parti();

    [GeneratedRegex(@"\G\s*\(")]
    private static partial Regex ChiamataDiFunzione();

    [GeneratedRegex(@"^[\s=<>!(),\d]*$")]
    private static partial Regex SoloConfronto();

    [GeneratedRegex(@"\G\s*[=<>!]+\s*(?<c>" + UnaParte + @"(?:\.+" + UnaParte + ")*)")]
    private static partial Regex DopoIlValore();
}
