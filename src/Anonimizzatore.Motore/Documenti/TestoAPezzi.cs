using System.Text;

namespace Anonimizzatore.Motore.Documenti;

/// <summary>Un tratto di una griglia o di un messaggio, con ciò che contiene. I tratti che non sono in elenco restano come sono.</summary>
/// <param name="Riga">Riga (da 1) in cui inizia.</param>
internal readonly record struct Pezzo(int Inizio, int Lunghezza, Campo Campo, int Riga)
{
    public int Fine => Inizio + Lunghezza;
}

/// <summary>
/// Un testo che non è né T-SQL né XML, diviso nei pezzi da cambiare. Tutto il resto (spazi, tabulazioni, numeri, date) torna identico.
/// </summary>
internal sealed class TestoAPezzi
{
    private readonly string _testo;

    /// <param name="pezzi">Anche non in ordine; non si devono sovrapporre.</param>
    public TestoAPezzi(string testo, IEnumerable<(int Inizio, int Fine, Campo Campo)> pezzi, IReadOnlyList<Classificazione.Avviso> avvisi)
    {
        _testo = testo;
        Avvisi = avvisi;

        var riga = 1;
        var fino = 0;
        var ordinati = new List<Pezzo>();
        foreach (var (inizio, fine, campo) in pezzi.Where(p => p.Fine > p.Inizio).OrderBy(p => p.Inizio))
        {
            riga += testo.AsSpan(fino, inizio - fino).Count('\n');
            fino = inizio;
            ordinati.Add(new Pezzo(inizio, fine - inizio, campo, riga));
        }
        Pezzi = ordinati;
    }

    public IReadOnlyList<Pezzo> Pezzi { get; }
    public IReadOnlyList<Classificazione.Avviso> Avvisi { get; }

    public string Valore(Pezzo p) => _testo.Substring(p.Inizio, p.Lunghezza);

    public static TestoAPezzi Leggi(string testo, TipoDocumento tipo) =>
        tipo == TipoDocumento.Griglia ? LettoreGriglia.Leggi(testo) : LettoreMessaggi.Leggi(testo);

    /// <summary>Il testo con un valore nuovo per ogni pezzo, nello stesso ordine.</summary>
    public string Ricomponi(IEnumerable<string> valori)
    {
        var sb = new StringBuilder(_testo.Length);
        var ultimo = 0;
        foreach (var (p, valore) in Pezzi.Zip(valori))
        {
            sb.Append(_testo, ultimo, p.Inizio - ultimo).Append(valore);
            ultimo = p.Fine;
        }
        return sb.Append(_testo, ultimo, _testo.Length - ultimo).ToString();
    }
}
