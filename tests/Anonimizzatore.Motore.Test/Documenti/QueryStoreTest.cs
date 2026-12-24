using System.Xml.Linq;
using Anonimizzatore.Motore.Anonimizzazione;
using Anonimizzatore.Motore.Controllo;
using Anonimizzatore.Motore.Documenti;
using Anonimizzatore.Motore.Legenda;
using Anonimizzatore.Motore.Lettura;
using Anonimizzatore.Motore.Mappa;
using Anonimizzatore.Motore.Test.Anonimizzazione;

namespace Anonimizzatore.Motore.Test.Documenti;

/// <summary>L'esempio è il risultato vero della query su un SQL Server di prova, con un database e dati INVENTATI.</summary>
public class QueryStoreTest
{
    private static readonly string Dati = Aiuti.LeggiEsempio(Path.Combine("piani", "query-store-acme.xml"));

    [Fact]
    public void LaQueryETSqlValidoEDiSolaLettura()
    {
        var letto = LettoreScript.Leggi(ImportQueryStore.Query);
        Assert.True(letto.Valido, string.Join("; ", letto.Errori.Select(e => e.Message)));
        // Scrive solo nelle sue due variabili tabella.
        Assert.DoesNotMatch(@"(?im)^\s*(?:UPDATE|DELETE|MERGE|CREATE|ALTER|DROP|EXEC|TRUNCATE)\b", ImportQueryStore.Query);
        Assert.All(ImportQueryStore.Query.Split('\n').Where(r => r.StartsWith("INSERT", StringComparison.Ordinal)), r => Assert.StartsWith("INSERT @", r));
    }

    [Fact]
    public void NonRestaNessunNomeENessunValore()
    {
        var mappa = new MappaCliente();
        var risultato = AnonimizzatoreScript.Anonimizza([Dati], Aiuti.NuovoProfilo(), mappa);
        var testo = risultato.Script[0].Testo!;

        Assert.Equal(TipoDocumento.QueryStore, risultato.Script[0].Tipo);
        Assert.Empty(risultato.Script[0].Avvisi);
        foreach (var originale in (string[])["GestionaleAcme", "vendite", "Clienti", "Ordini", "OrdiniAperti", "usp_RiepilogoCliente", "fn_CalcolaSconto", "Impresa", "Borgo", "insoluto", "Anna"])
            Assert.DoesNotMatch($@"(?i)(?<![\p{{L}}\d]){originale}(?![\p{{L}}\d])", testo);
        Assert.False(ControlloAntiFuga.Verifica([Dati], risultato, mappa, Aiuti.NuovoProfilo()).RichiedeConferma);
    }

    [Fact]
    public void UnaCellaSuUnaRigaSiConfrontaRigaPerRiga()
    {
        Assert.DoesNotContain('\n', Dati.Trim());
        var esito = AnonimizzatoreScript.Anonimizza([Dati], Aiuti.NuovoProfilo(), new MappaCliente()).Script[0];
        Assert.True(esito.Testo!.Count(c => c == '\n') > 100);
        Assert.Equal(esito.OriginaleACapo!.Split('\n').Length, esito.Testo.Split('\n').Length);
    }

    [Fact]
    public void TempiAtteseEStrutturaRestanoIdentici()
    {
        var prima = XDocument.Parse(Dati).Descendants().ToList();
        var dopo = XDocument.Parse(Aiuti.Anon(Dati)).Descendants().ToList();

        Assert.Equal(prima.Select(e => e.Name), dopo.Select(e => e.Name));
        for (var i = 0; i < prima.Count; i++)
            if (prima[i].Name.LocalName is "Piano" or "Attesa")
                Assert.Equal(prima[i].Attributes().Select(a => a.ToString()), dopo[i].Attributes().Select(a => a.ToString()));
    }

    [Fact]
    public void IlTestoPerLIaIniziaConIlRiassunto()
    {
        var mappa = new MappaCliente();
        var testo = TestoPerIA.Componi(AnonimizzatoreScript.Anonimizza([Dati], Aiuti.NuovoProfilo(), mappa), mappa).Testo;
        var riassunto = testo[..testo.IndexOf("<QueryStore", StringComparison.Ordinal)];

        Assert.Contains("-- Query Store di db_01, SQL Server 17.0.5075.4", riassunto);
        // Due esecuzioni della stessa procedura: 107,3 ms in tutto, 53,6 di media (i decimali con il punto, in ogni lingua di Windows).
        Assert.Contains("| 9 | [sch_01].[usp_001] | 2 | 107.3 | 53.6 |", riassunto);
        Assert.All(riassunto.Split('\n').Where(r => !string.IsNullOrWhiteSpace(r)), r => Assert.StartsWith("--", r));
    }

    [Fact]
    public void ProceduraFunzioneETrigger()
    {
        var mappa = new MappaCliente();
        var testo = Aiuti.Anon("""
            <QueryStore database="Zq"><Query id="1" procedura="[zq].[zqCalcola]" testo="SELECT 1"/><Query id="2" funzione="[zq].[zqSconto]" testo="SELECT 2"/>
            <Query id="3" trigger="[zq].[zqStorico]" testo="SELECT 3"/></QueryStore>
            """, mappa);
        Assert.DoesNotContain("zq", testo, StringComparison.OrdinalIgnoreCase);
        Assert.Equal([Ruolo.Procedura, Ruolo.Funzione, Ruolo.Trigger], mappa.Voci.Where(v => v.Originale.Length > 2).Select(v => v.Ruolo));
    }

    [Theory]
    [InlineData("<QueryStore stato=\"OFF\" />", "spento")]
    [InlineData("<QueryStore stato=\"READ_WRITE\" />", "@Giorni")]
    [InlineData("<QueryStore stato=\"READ_WRITE\"><Query id=\"1\" testo=\"SELECT 1\"><Piano id=\"1\" piano_illeggibile=\"1\" /></Query></QueryStore>", "troppo annidati")]
    public void DiceCheCosaManca(string dati, string atteso)
    {
        var mappa = new MappaCliente();
        var risultato = AnonimizzatoreScript.Anonimizza([dati], Aiuti.NuovoProfilo(), mappa);
        Assert.Contains(risultato.Script[0].Avvisi, a => a.Messaggio.Contains(atteso));
        Assert.NotEmpty(TestoPerIA.Componi(risultato, mappa).Testo);
    }

    [Fact]
    public void UnRisultatoTagliatoDaSsmsNonSiRestituisce()
    {
        var esito = AnonimizzatoreScript.Anonimizza([Dati[..(Dati.Length / 2)]], Aiuti.NuovoProfilo(), new MappaCliente()).Script[0];
        Assert.Null(esito.Testo);
        Assert.Contains("2 MB", esito.Avvisi[0].Messaggio);
    }

    [Fact]
    public void UnPianoLasciatoInChiaroSiVede()
    {
        var mappa = new MappaCliente();
        var testo = Aiuti.Anon(Dati, mappa).Replace($"[{mappa.Trova(Ruolo.Procedura, "usp_RiepilogoCliente")}]", "[usp_RiepilogoCliente]");
        var esito = ControlloAntiFuga.Verifica([Dati], new RisultatoAnonimizzazione([new ScriptAnonimizzato(testo, []) { Tipo = TipoDocumento.QueryStore }]), mappa, Aiuti.NuovoProfilo());
        Assert.True(esito.RichiedeConferma);
    }
}
