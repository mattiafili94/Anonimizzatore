using Anonimizzatore.Motore.Mappa;
using Anonimizzatore.Motore.Test.Anonimizzazione;

namespace Anonimizzatore.Motore.Test.Mappa;

public class ValoriTest
{
    [Fact]
    public void MaiuscoleESpaziContano()
    {
        var mappa = new MappaCliente();
        string[] valori = ["Rossi", "ROSSI", "Rossi ", "[Rossi]"];
        Assert.Equal(4, valori.Select(v => mappa.Ottieni(Ruolo.Valore, v)).Distinct().Count());
        foreach (var v in valori)
            Assert.Equal($"x = N'{v}'", Aiuti.RipristinaPerProva($"x = N'{mappa.Trova(Ruolo.Valore, v)}'", mappa));
    }

    [Fact]
    public void UnApiceNelValoreTornaRaddoppiatoNelSql()
    {
        var mappa = new MappaCliente();
        var nome = mappa.Ottieni(Ruolo.Valore, "Bar dell'Angolo");
        Assert.Equal("WHERE a = N'Bar dell''Angolo'", Aiuti.RipristinaPerProva($"WHERE a = N'{nome}'", mappa));
        Assert.Equal("il valore Bar dell'Angolo", Aiuti.RipristinaPerProva($"il valore {nome}", mappa));
    }

    [Fact]
    public void CancellareIValoriNonToccaINomiENonRiusaINumeri()
    {
        var mappa = new MappaCliente();
        var tabella = mappa.Ottieni(Ruolo.Tabella, "Ordini");
        mappa.Ottieni(Ruolo.Valore, "Rossi");
        mappa.RimuoviValori();

        Assert.Equal(0, mappa.NumeroValori);
        Assert.Equal(tabella, mappa.Trova(Ruolo.Tabella, "Ordini"));
        // Un val_001 in una vecchia risposta dell'IA non deve mai tornare con il valore di un altro.
        Assert.Equal("val_002", mappa.Ottieni(Ruolo.Valore, "Bianchi"));
    }
}
