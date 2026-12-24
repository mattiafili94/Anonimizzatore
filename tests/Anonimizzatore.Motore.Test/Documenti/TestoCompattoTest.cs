using System.Xml.Linq;
using Anonimizzatore.Motore.Anonimizzazione;
using Anonimizzatore.Motore.Legenda;
using Anonimizzatore.Motore.Mappa;
using Anonimizzatore.Motore.Test.Anonimizzazione;

namespace Anonimizzatore.Motore.Test.Documenti;

/// <summary>Nel testo per l'IA i documenti hanno meno caratteri, ma dicono le stesse cose.</summary>
public class TestoCompattoTest
{
    private static (string Testo, string PerIA) Prepara(string dati)
    {
        var mappa = new MappaCliente();
        var risultato = AnonimizzatoreScript.Anonimizza([dati], Aiuti.NuovoProfilo(), mappa);
        return (risultato.Script[0].Testo!, TestoPerIA.Componi(risultato, mappa).Testo);
    }

    [Theory]
    [InlineData("eventi/eventi-acme.xml")]
    [InlineData("eventi/deadlock-acme.xml")]
    [InlineData("piani/query-store-acme.xml")]
    [InlineData("piani/ordini-acme.sqlplan")]
    public void SiPerdonoSoloRientriECampiVuoti(string file)
    {
        var (testo, perIA) = Prepara(Aiuti.LeggiEsempio(Path.Combine(file.Split('/'))));
        // Le righe della legenda e del riassunto sono commenti: il documento è ciò che viene dopo.
        var compatto = string.Join('\n', perIA.Split('\n').SkipWhile(r => !r.StartsWith('<')));
        Assert.True(compatto.Length < testo.Length);

        static IEnumerable<string> Contenuto(string xml) => XDocument.Parse(xml).Descendants()
            .Where(e => e.HasAttributes && !(e.Name.LocalName is "data" or "action" && string.IsNullOrWhiteSpace(e.Value) && !e.Descendants().Any(d => d.HasAttributes)))
            .Select(e => e.Name.LocalName + " " + string.Join(" ", e.Attributes()) + (e.HasElements ? "" : e.Value));
        Assert.Equal(Contenuto(testo), Contenuto(compatto));
    }

    [Fact]
    public void UnTestoLunghissimoSiSegnala()
    {
        Assert.False(new TestoUnico("SELECT 1", []).MoltoLungo);
        Assert.True(new TestoUnico(new string('x', 400_000), []).MoltoLungo);
    }
}
