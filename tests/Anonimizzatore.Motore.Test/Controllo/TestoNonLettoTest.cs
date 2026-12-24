using Anonimizzatore.Motore.Anonimizzazione;
using Anonimizzatore.Motore.Controllo;
using Anonimizzatore.Motore.Mappa;
using Anonimizzatore.Motore.Profili;

namespace Anonimizzatore.Motore.Test.Controllo;

/// <summary>Testi che il motore non sa leggere, del tutto o in parte: la copia si ferma e chiede conferma. Nomi inventati.</summary>
public class TestoNonLettoTest
{
    private static EsitoControllo Controlla(string testo)
    {
        var profilo = new Profilo { Nome = "Prova" };
        var mappa = new MappaCliente();
        return ControlloAntiFuga.Verifica([testo], AnonimizzatoreScript.Anonimizza([testo], profilo, mappa), mappa, profilo);
    }

    [Theory]
    [InlineData("SELECT * FROM dbo.ZqOrdini;\n\\\nDELETE FROM dbo.ZqRighe;", 2)]
    [InlineData("SELECT * FROM dbo.ZqOrdini;\nPRINT 'non chiusa;\nDELETE FROM dbo.ZqRighe;", 2)]
    public void Un_testo_letto_solo_in_parte_blocca_la_copia(string testo, int riga)
    {
        var fuga = Assert.Single(Controlla(testo).Fughe, f => f.Tipo == TipoFuga.TestoTagliato);
        Assert.Equal(GravitaFuga.Bloccante, fuga.Gravita);
        Assert.Equal(riga, fuga.Riga);
    }

    [Theory]
    [InlineData("Buongiorno, sul server ZQSQL01 la tabella ZqOrdini è lenta: che cosa controllo?")]
    [InlineData("$cred = New-Object PSCredential('zq_admin', (ConvertTo-SecureString 'ZqSegreta1!' -AsPlainText -Force))")]
    [InlineData("{ \"ConnectionStrings\": { \"Zq\": \"Server=ZQSQL01;Password=ZqSegreta1!;\" } }")]
    public void Un_testo_che_non_e_TSql_blocca_la_copia(string testo)
    {
        var esito = Controlla(testo);
        Assert.True(esito.RichiedeConferma);
        Assert.Contains(esito.Fughe, f => f.Tipo == TipoFuga.NonTSql);
        Assert.DoesNotContain(esito.Fughe, f => f.Messaggio.Contains("ZqSegreta1!"));
    }

    [Theory]
    [InlineData("SELECT * FORM dbo.ZqOrdini WHERE")]
    [InlineData("FROM dbo.ZqOrdini AS o JOIN dbo.ZqRighe AS r ON r.Id = o.Id")]
    [InlineData(";WITH x AS (SELECT 1 AS a) SELECT FROM x WHERE")]
    [InlineData("(@P1 int)SELECT * FROM dbo.ZqOrdini WHERE Id = @P1")]
    [InlineData("-- nota\nSELECT * FROM dbo.ZqOrdini WHERE (")]
    public void Uno_script_con_un_errore_o_un_pezzo_di_script_non_si_confonde_con_altro(string testo) =>
        Assert.DoesNotContain(Controlla(testo).Fughe, f => f.Tipo is TipoFuga.NonTSql or TipoFuga.TestoTagliato);
}
