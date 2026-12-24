using Anonimizzatore.Motore.Anonimizzazione;

namespace Anonimizzatore.Motore.Deanonimizzazione;

/// <summary>
/// Dove sono le stringhe T-SQL in un testo libero (prosa e codice), senza leggerlo come T-SQL. Un apice apre una stringa se non segue una
/// lettera (<c>l'ordine</c> no, <c>N'...'</c> sì); una stringa mai chiusa non conta. Dentro, gli apici raddoppiati aprono e chiudono
/// un'altra stringa: è il SQL dinamico.
/// </summary>
internal sealed class StringheNelTesto
{
    private readonly string _testo;
    private readonly List<(int Inizio, int Fine, bool Libero, List<(int Da, int Profondita)> Livelli)> _stringhe = [];

    public StringheNelTesto(string testo)
    {
        _testo = testo;
        for (var i = 0; i < testo.Length; i++)
        {
            if (testo[i] == '[')
            {
                // [Quantita' ordinata]: l'apice fa parte di un nome, non apre una stringa.
                var chiusa = testo.IndexOfAny([']', '\r', '\n'], i);
                if (chiusa > 0 && testo[chiusa] == ']') i = chiusa;
                continue;
            }
            if (testo[i] != '\'' || !Apre(i)) continue;
            if (Leggi(i) is not { } fine) return; // apice mai chiuso
            i = fine;
        }
    }

    /// <summary>Quante stringhe, una dentro l'altra, contengono la posizione: 0 fuori, 1 in una stringa, 2 in una stringa del SQL dinamico...</summary>
    public int Profondita(int posizione)
    {
        if (Trova(posizione) is not { } i) return 0;
        var livelli = _stringhe[i].Livelli;
        var profondita = 1;
        foreach (var (da, p) in livelli)
        {
            if (da > posizione) break;
            profondita = p;
        }
        return Math.Clamp(profondita, 1, 8);
    }

    /// <summary>Vero se la posizione è dentro una stringa che non è SQL e non è solo un nome di oggetto.</summary>
    public bool TestoLibero(int posizione) => Trova(posizione) is { } i && _stringhe[i].Libero;

    /// <summary>Il testo di un nome come va scritto in quella posizione: un apostrofo si raddoppia una volta per ogni stringa che lo contiene.</summary>
    public string Scrivi(string nome, int posizione) =>
        nome.Contains('\'') ? nome.Replace("'", new string('\'', 1 << Profondita(posizione))) : nome;

    private int? Trova(int posizione)
    {
        int basso = 0, alto = _stringhe.Count - 1;
        while (basso <= alto)
        {
            var m = (basso + alto) / 2;
            if (posizione <= _stringhe[m].Inizio) alto = m - 1;
            else if (posizione >= _stringhe[m].Fine) basso = m + 1;
            else return m;
        }
        return null;
    }

    private bool Apre(int i)
    {
        if (i == 0 || !(char.IsLetterOrDigit(_testo[i - 1]) || _testo[i - 1] == '_')) return true;
        return _testo[i - 1] is 'N' or 'n' && (i == 1 || !(char.IsLetterOrDigit(_testo[i - 2]) || _testo[i - 2] is '_' or '\''));
    }

    private int? Leggi(int inizio)
    {
        var livelli = new List<(int, int)>();
        var profondita = 0;
        for (var i = inizio; i < _testo.Length;)
        {
            if (_testo[i] != '\'') { i++; continue; }
            var n = 0;
            while (i + n < _testo.Length && _testo[i + n] == '\'') n++;
            Apici(0, n, ref profondita);
            i += n;
            livelli.Add((i, profondita));
            if (profondita > 0) continue;

            var contenuto = _testo[(inizio + 1)..(i - 1)];
            var libero = !SqlDinamico.InizioFrammento(contenuto) && !SqlDinamico.EUnNomeOggetto(contenuto);
            _stringhe.Add((inizio, i - 1, libero, livelli));
            return i - 1;
        }
        return null;
    }

    /// <summary>Che cosa fanno <paramref name="n"/> apici di fila, visti dal SQL di un certo livello: aprire, chiudere, o valere come apici del livello dopo.</summary>
    private static void Apici(int livello, int n, ref int profondita)
    {
        if (profondita == livello)
        {
            profondita++;
            if (--n == 0) return;
        }
        if (n / 2 > 0) Apici(livello + 1, n / 2, ref profondita);
        if (n % 2 == 1) profondita = livello;
    }
}
