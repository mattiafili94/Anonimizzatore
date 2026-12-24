using Anonimizzatore.Motore.Legenda;
using Anonimizzatore.Motore.Mappa;
using static Anonimizzatore.Motore.Test.Anonimizzazione.Aiuti;

namespace Anonimizzatore.Motore.Test.Mappa;

public class NomiAnonimiTest
{
    public static TheoryData<Ruolo> Ruoli => [.. Enum.GetValues<Ruolo>()];

    [Theory]
    [MemberData(nameof(Ruoli))]
    public void Il_nome_generato_per_ogni_ruolo_si_riconosce_si_ripristina_ed_e_nella_legenda(Ruolo ruolo)
    {
        var mappa = new MappaCliente();
        var originale = ruolo switch { Ruolo.Temporanea => "#Zeta", Ruolo.Variabile or Ruolo.Parametro => "@Zeta", _ => "Zeta" };
        var anonimo = mappa.Ottieni(ruolo, originale, "varchar(50)");

        Assert.True(NomiAnonimi.E(anonimo), anonimo);
        Assert.Contains(originale, RipristinaPerProva($"vedi {anonimo} qui", mappa));
        Assert.NotEqual(GeneratoreLegenda.Genera("SELECT 1"), GeneratoreLegenda.Genera($"SELECT {anonimo}"));
    }

    [Theory]
    [InlineData("tbl_")]
    [InlineData("tabella_001")]
    [InlineData("xtbl_001")]
    [InlineData("tbl_001a")]
    public void Gli_altri_nomi_no(string nome) => Assert.False(NomiAnonimi.E(nome));

    // --- script già anonimizzati ---

    [Fact]
    public void Uno_script_gia_anonimizzato_con_la_stessa_mappa_si_riconosce()
    {
        var mappa = new MappaCliente();
        var anon = Anon("SELECT Id FROM dbo.Ordini;", mappa);

        Assert.Equal(["tbl_001"], NomiAnonimi.GiaPresenti(anon, mappa));
        Assert.Empty(NomiAnonimi.GiaPresenti("SELECT Id FROM dbo.Ordini;", mappa));
    }

    [Fact]
    public void Anche_un_solo_segnaposto_di_commento_basta()
    {
        var mappa = new MappaCliente();
        Assert.Equal(["/* c001 */"], NomiAnonimi.GiaPresenti(Anon("SELECT 1; -- nota", mappa), mappa));
    }

    [Theory]
    [InlineData("SELECT * FROM db_01.dbo.tbl_001 JOIN tbl_002 ON 1 = 1;", 3)] // un altro profilo: tre nomi con la nostra forma
    [InlineData("SELECT dbo.fn_001(file_1, ip_4) FROM dbo.tbl_001;", 0)]        // pochi: possono essere nomi veri
    [InlineData("SELECT * FROM dbo.FK_tbl_001_tbl_002_tbl_003;", 0)]
    public void Con_una_mappa_che_non_li_conosce_ne_servono_almeno_tre(string sql, int attesi) =>
        Assert.Equal(attesi, NomiAnonimi.GiaPresenti(sql, new MappaCliente()).Count);

    [Fact]
    public void Dopo_anonimizza_comunque_non_si_chiede_di_nuovo()
    {
        var mappa = new MappaCliente();
        const string sql = "SELECT * FROM db_01.dbo.tbl_001 JOIN tbl_002 ON 1 = 1;";
        Anon(sql, mappa);

        Assert.Empty(NomiAnonimi.GiaPresenti(sql, mappa));
    }
}
