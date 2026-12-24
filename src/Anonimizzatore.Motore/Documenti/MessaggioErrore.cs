using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Anonimizzatore.Motore.Documenti;

/// <summary>
/// Il testo di un errore di SQL Server (evento <c>error_reported</c>): <c>Invalid object name 'dbo.Ordini'.</c>. Per gli errori più comuni si sa
/// che cosa c'è fra gli apici, quindi si cambia solo quello e la frase resta leggibile. Per tutti gli altri (compresi i messaggi scritti dal
/// cliente con <c>RAISERROR</c>) il testo intero diventa un valore: il numero dell'errore, che resta, dice comunque di che cosa si tratta.
/// </summary>
internal static partial class MessaggioErrore
{
    // Che cosa contengono gli apici, nell'ordine in cui compaiono. Espressione = un valore (o un pezzo di testo qualsiasi).
    private static readonly Dictionary<int, Campo[]> Noti = new()
    {
        [102] = [Campo.Espressione],
        [201] = [Campo.Modulo, Campo.Colonna],
        [207] = [Campo.Colonna],
        [208] = [Campo.TabellaConPunti],
        [245] = [Campo.Espressione],
        [515] = [Campo.Colonna, Campo.TabellaConPunti],
        [544] = [Campo.TabellaConPunti],
        [545] = [Campo.TabellaConPunti],
        [547] = [Campo.Indice, Campo.Database, Campo.TabellaConPunti, Campo.Colonna],
        [911] = [Campo.Database],
        [1205] = [],
        [1222] = [],
        [2601] = [Campo.TabellaConPunti, Campo.Indice],
        [2627] = [Campo.Indice, Campo.TabellaConPunti],
        [2628] = [Campo.TabellaConPunti, Campo.Colonna, Campo.Espressione],
        [2812] = [Campo.ProceduraConPunti],
        [3621] = [],
        [3902] = [],
        [3903] = [],
        [3930] = [],
        [4060] = [Campo.Database],
        [5701] = [Campo.Database],
        [5703] = [],
        [8114] = [],
        [8115] = [],
        [8134] = [],
        [8144] = [Campo.ProceduraConPunti],
        [8152] = [],
        [8153] = [],
        [18456] = [Campo.Login],
    };

    /// <summary>Il numero dell'errore, che sta in un altro campo dello stesso evento.</summary>
    public static int Numero(XElement valore) =>
        int.TryParse(valore.Parent?.Parent?.Elements().FirstOrDefault(e => e.Attribute("name")?.Value is "error_number" or "error")?.Value, out var n) ? n : 0;

    public static string Riscrivi(string testo, int numero, Func<Campo, string, string> nuovo)
    {
        if (Pezzi(testo, numero) is not { } pezzi) return nuovo(Campo.Espressione, testo);
        var sb = new StringBuilder();
        var ultimo = 0;
        foreach (var (campo, inizio, lunghezza) in pezzi)
        {
            sb.Append(testo, ultimo, inizio - ultimo).Append(nuovo(campo, testo.Substring(inizio, lunghezza)));
            ultimo = inizio + lunghezza;
        }
        return sb.Append(testo, ultimo, testo.Length - ultimo).ToString();
    }

    /// <summary>I pezzi da cambiare; <c>null</c> se il messaggio non è uno di quelli noti o non ha la forma attesa.</summary>
    public static IReadOnlyList<(Campo Campo, int Inizio, int Lunghezza)>? Pezzi(string testo, int numero)
    {
        if (!Noti.TryGetValue(numero, out var campi)) return null;
        var pezzi = new List<(Campo, int, int)>();
        var fine = testo.Length;

        // The duplicate key value is (Rossi, 12): sta in fondo, e può contenere apici.
        if (numero is 2601 or 2627 && testo.Contains('('))
        {
            if (ChiaveDoppia().Match(testo) is not { Success: true } chiave) return null;
            fine = chiave.Index;
            pezzi.Add((Campo.Espressione, chiave.Groups["v"].Index, chiave.Groups["v"].Length));
        }

        var trovati = 0;
        var i = 0;
        while (i < fine)
        {
            if (testo[i] is not ('\'' or '"')) { i++; continue; }
            if (trovati == campi.Length) return null;
            // Un valore può contenere apici ('L'Aquila'): finisce all'ultimo del messaggio.
            var chiude = campi[trovati] == Campo.Espressione
                ? testo.LastIndexOf(testo[i], fine - 1)
                : testo.IndexOf(testo[i], i + 1, fine - i - 1);
            if (chiude <= i) return null;
            pezzi.Insert(trovati, (campi[trovati], i + 1, chiude - i - 1));
            trovati++;
            i = chiude + 1;
        }

        // Una lingua che non usa gli apici, o un messaggio diverso da quello che conosciamo.
        return trovati == campi.Length || (numero == 547 && trovati == 3) ? pezzi : null; // 547: la colonna non c'è sempre
    }

    [GeneratedRegex(@"\((?<v>.*)\)\.?\s*$", RegexOptions.Singleline)]
    private static partial Regex ChiaveDoppia();
}
