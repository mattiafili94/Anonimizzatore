using System.Text;
using Anonimizzatore.Motore.Mappa;
using Anonimizzatore.Motore.Profili;

namespace Anonimizzatore.Motore.Test.Profili;

public class BackupProfiliTest
{
    private const string Password = "una password di prova è";

    private static ProfiloSalvato Esempio()
    {
        var mappa = new MappaCliente();
        mappa.Ottieni(Ruolo.Tabella, "Ordini");
        return new ProfiloSalvato(new Profilo { Nome = "Cliente inventato", Blacklist = { "Zeta" } }, mappa);
    }

    [Fact]
    public void Andata_e_ritorno()
    {
        var esempio = Esempio();
        var letto = Assert.Single(BackupProfili.Leggi(BackupProfili.Crea([esempio], Password), Password));

        Assert.Equal(esempio.Profilo.Id, letto.Profilo.Id);
        Assert.Equal("Cliente inventato", letto.Profilo.Nome);
        Assert.Equal(["Zeta"], letto.Profilo.Blacklist);
        Assert.Equal("tbl_001", letto.Mappa.Ottieni(Ruolo.Tabella, "Ordini"));
    }

    [Fact]
    public void I_nomi_veri_non_si_leggono_nel_file_e_due_backup_uguali_sono_diversi()
    {
        var esempio = Esempio();
        var uno = BackupProfili.Crea([esempio], Password);

        Assert.DoesNotContain("Ordini", Encoding.UTF8.GetString(uno));
        Assert.DoesNotContain("Cliente inventato", Encoding.UTF8.GetString(uno));
        Assert.NotEqual(uno, BackupProfili.Crea([esempio], Password));
    }

    [Fact]
    public void La_stessa_lettera_accentata_scritta_in_due_modi_va_bene()
    {
        var file = BackupProfili.Crea([Esempio()], Password.Normalize(NormalizationForm.FormD));
        Assert.Single(BackupProfili.Leggi(file, Password.Normalize(NormalizationForm.FormC)));
    }

    [Fact]
    public void Password_sbagliata_o_file_modificato_non_si_aprono()
    {
        var file = BackupProfili.Crea([Esempio()], Password);
        Assert.Throws<BackupNonLeggibileException>(() => BackupProfili.Leggi(file, Password + "x"));

        foreach (var posizione in new[] { 8, 20, 30, 45, file.Length - 1 }) // iterazioni, sale, nonce, tag, dati
        {
            var rovinato = (byte[])file.Clone();
            rovinato[posizione] ^= 1;
            Assert.Throws<BackupNonLeggibileException>(() => BackupProfili.Leggi(rovinato, Password));
        }
        Assert.Throws<BackupNonLeggibileException>(() => BackupProfili.Leggi(file[..30], Password));
        Assert.Throws<BackupNonLeggibileException>(() => BackupProfili.Leggi("SELECT 1;"u8.ToArray(), Password));
    }

    [Fact]
    public void Una_password_corta_non_si_accetta() =>
        Assert.Throws<ArgumentException>(() => BackupProfili.Crea([Esempio()], "corta"));
}
