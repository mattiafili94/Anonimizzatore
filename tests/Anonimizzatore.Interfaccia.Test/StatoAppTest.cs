using Anonimizzatore.Interfaccia.Servizi;
using Anonimizzatore.Motore.Mappa;
using Anonimizzatore.Motore.Profili;
using Anonimizzatore.Motore.SchemaDb;

namespace Anonimizzatore.Interfaccia.Test;

/// <summary>Lo stato dell'app: profili su disco, anonimizza e ripristina. Solo script e nomi INVENTATI.</summary>
public sealed class StatoAppTest : IDisposable
{
    private sealed class SenzaCifratura : IProtezioneDati
    {
        public byte[] Proteggi(byte[] dati) => dati;
        public byte[] Sblocca(byte[] datiProtetti) => datiProtetti;
    }

    private readonly string _cartella = Path.Combine(Path.GetTempPath(), "anonimizzatore-test-" + Guid.NewGuid().ToString("N"));

    private StatoApp Nuovo() => new(new OpzioniApp(_cartella, "test"), new SenzaCifratura());

    public void Dispose()
    {
        if (Directory.Exists(_cartella)) Directory.Delete(_cartella, true);
    }

    [Fact]
    public async Task Senza_profili_si_parte_vuoti()
    {
        var stato = Nuovo();
        await stato.CaricaAsync();

        Assert.True(stato.Caricato);
        Assert.Empty(stato.Profili);
        Assert.Null(stato.Corrente);
    }

    [Fact]
    public async Task Un_profilo_creato_si_ritrova_al_riavvio_ed_e_quello_in_uso()
    {
        var stato = Nuovo();
        await stato.CaricaAsync();
        Assert.Null(await stato.CreaProfiloAsync("Cliente di prova"));

        var riavviato = Nuovo();
        await riavviato.CaricaAsync();

        Assert.Equal("Cliente di prova", riavviato.Corrente?.Profilo.Nome);
    }

    [Fact]
    public async Task Il_nome_del_profilo_non_puo_essere_vuoto_ne_doppio()
    {
        var stato = Nuovo();
        await stato.CaricaAsync();
        await stato.CreaProfiloAsync("Alfa");

        Assert.NotNull(await stato.CreaProfiloAsync("  "));
        Assert.NotNull(await stato.CreaProfiloAsync("ALFA")); // il confronto non distingue maiuscole e minuscole
        Assert.Single(stato.Profili);
    }

    [Fact]
    public async Task Anonimizza_poi_Ripristina_riporta_i_nomi_veri_e_la_mappa_resta_dopo_il_riavvio()
    {
        var stato = Nuovo();
        await stato.CaricaAsync();
        await stato.CreaProfiloAsync("Cliente di prova");
        stato.Script[0] = "SELECT Id FROM Vendite.dbo.Ordini;";

        await stato.AnonimizzaAsync();

        var testo = stato.Anonimizzato!.Testo.Testo;
        Assert.Contains("tbl_001", testo);
        Assert.DoesNotContain("Ordini", testo);
        Assert.True(stato.AnonimizzatoAggiornato);

        // Dopo un riavvio la risposta dell'IA si ripristina lo stesso: la mappa è stata salvata.
        var riavviato = Nuovo();
        await riavviato.CaricaAsync();
        riavviato.RispostaIa = "Aggiungi un indice su tbl_001.";
        await riavviato.RipristinaAsync();

        Assert.Equal("Aggiungi un indice su Ordini.", riavviato.Ripristinato!.Risultato.Testo);
        Assert.Empty(riavviato.Ripristinato.Risultato.Avvisi);
    }

    [Fact]
    public async Task Se_gli_script_cambiano_il_risultato_non_e_piu_aggiornato()
    {
        var stato = Nuovo();
        await stato.CaricaAsync();
        await stato.CreaProfiloAsync("Cliente di prova");
        stato.Script[0] = "SELECT 1;";
        await stato.AnonimizzaAsync();
        Assert.True(stato.AnonimizzatoAggiornato);

        stato.Script[0] = "SELECT 2;";

        Assert.False(stato.AnonimizzatoAggiornato);
    }

    [Fact]
    public async Task Gli_script_vuoti_non_si_anonimizzano()
    {
        var stato = Nuovo();
        await stato.CaricaAsync();
        await stato.CreaProfiloAsync("Cliente di prova");
        stato.AggiungiScript();
        stato.Script[1] = "SELECT 1;";

        await stato.AnonimizzaAsync();

        Assert.Single(stato.Anonimizzato!.Risultato.Script);
    }

    [Fact]
    public async Task Rigenera_nomi_svuota_la_mappa_e_toglie_i_risultati()
    {
        var stato = Nuovo();
        await stato.CaricaAsync();
        await stato.CreaProfiloAsync("Cliente di prova");
        stato.Script[0] = "SELECT Id FROM dbo.Ordini;";
        await stato.AnonimizzaAsync();
        Assert.NotEmpty(stato.Corrente!.Mappa.Voci);

        await stato.RigeneraNomiAsync(stato.Corrente.Profilo.Id);

        Assert.Empty(stato.Corrente.Mappa.Voci);
        Assert.Null(stato.Anonimizzato);
    }

    [Fact]
    public async Task Cambiare_le_regole_del_profilo_toglie_il_risultato_gia_mostrato()
    {
        var stato = Nuovo();
        await stato.CaricaAsync();
        await stato.CreaProfiloAsync("Cliente di prova");
        stato.Script[0] = "SELECT Id FROM dbo.Ordini;";
        await stato.AnonimizzaAsync();

        var corrente = stato.Corrente!;
        corrente.Profilo.Blacklist.Add("Acme");
        await stato.SalvaAsync(corrente);

        Assert.Null(stato.Anonimizzato);
        var riavviato = Nuovo();
        await riavviato.CaricaAsync();
        Assert.Contains("Acme", riavviato.Corrente!.Profilo.Blacklist);
    }

    [Fact]
    public async Task Eliminare_il_profilo_in_uso_passa_a_un_altro_e_cancella_il_file()
    {
        var stato = Nuovo();
        await stato.CaricaAsync();
        await stato.CreaProfiloAsync("Alfa");
        await stato.CreaProfiloAsync("Beta");
        var beta = stato.Corrente!.Profilo.Id;

        await stato.EliminaAsync(beta);

        Assert.Equal("Alfa", stato.Corrente?.Profilo.Nome);
        var riavviato = Nuovo();
        await riavviato.CaricaAsync();
        Assert.Single(riavviato.Profili);
    }

    [Fact]
    public async Task Un_file_di_profilo_illeggibile_si_segnala_e_non_blocca_gli_altri()
    {
        var stato = Nuovo();
        await stato.CaricaAsync();
        await stato.CreaProfiloAsync("Alfa");
        File.WriteAllText(Path.Combine(_cartella, "profili", Guid.NewGuid() + ArchivioProfili.Estensione), "questo non è un profilo");

        var riavviato = Nuovo();
        await riavviato.CaricaAsync();

        Assert.Single(riavviato.Profili);
        Assert.Single(riavviato.ProfiliIllegibili);
    }

    private static SchemaDatabase SchemaDiProva() => ImportSchema.Leggi(string.Join("\n",
        "Tipo\tSchema\tOggetto\tNome\tPosizione\tDettaglio\tExtra1\tExtra2\tExtra3",
        "T\tdbo\tOrdini\t\t0\t\t\t\t",
        "C\tdbo\tOrdini\tId\t1\tint\tNOTNULL\tIDENTITY\t",
        "C\tdbo\tOrdini\tTotale\t2\tdecimal(18,2)\tNULLABLE\t\t",
        "PK\tdbo\tOrdini\tPK_Ordini\t1\tId\tUNIQUE\t\t")).Schema!;

    [Fact]
    public async Task Un_profilo_creato_con_lo_schema_lo_ritrova_al_riavvio_e_lo_allega_al_testo_per_l_IA()
    {
        var stato = Nuovo();
        await stato.CaricaAsync();
        await stato.CreaProfiloAsync("Cliente di prova", SchemaDiProva());
        stato.Script[0] = "SELECT Id, Totale FROM dbo.Ordini;";

        var riavviato = Nuovo();
        await riavviato.CaricaAsync();
        Assert.Single(riavviato.Corrente!.Schema!.Tabelle);

        riavviato.Script[0] = "SELECT Id, Totale FROM dbo.Ordini;";
        await riavviato.AnonimizzaAsync();

        var testo = riavviato.Anonimizzato!.Testo.Testo;
        Assert.Contains("SCHEMA", testo);
        Assert.Contains("CREATE TABLE", testo);
        Assert.DoesNotContain("Ordini", testo);
    }

    [Fact]
    public async Task Cambiare_o_togliere_lo_schema_toglie_il_risultato_e_si_salva()
    {
        var stato = Nuovo();
        await stato.CaricaAsync();
        await stato.CreaProfiloAsync("Cliente di prova");
        stato.Script[0] = "SELECT Id FROM dbo.Ordini;";
        await stato.AnonimizzaAsync();
        Assert.Null(stato.Corrente!.Schema);

        await stato.ImpostaSchemaAsync(stato.Corrente.Profilo.Id, SchemaDiProva());

        Assert.Null(stato.Anonimizzato);
        var riavviato = Nuovo();
        await riavviato.CaricaAsync();
        Assert.NotNull(riavviato.Corrente!.Schema);

        await riavviato.ImpostaSchemaAsync(riavviato.Corrente.Profilo.Id, null);
        var terzo = Nuovo();
        await terzo.CaricaAsync();
        Assert.Null(terzo.Corrente!.Schema);
    }

    [Fact]
    public async Task La_matrice_per_tipo_cambia_il_risultato()
    {
        var stato = Nuovo();
        await stato.CaricaAsync();
        await stato.CreaProfiloAsync("Cliente di prova");
        var corrente = stato.Corrente!;
        corrente.Profilo.Matrice[Ruolo.Tabella] = Trattamento.InChiaro;
        await stato.SalvaAsync(corrente);
        stato.Script[0] = "SELECT Id FROM dbo.Ordini;";

        await stato.AnonimizzaAsync();

        Assert.Contains("Ordini", stato.Anonimizzato!.Risultato.Script[0].Testo);
    }

    [Fact]
    public async Task Al_ripristino_i_commenti_tolti_sono_solo_quelli_dell_ultimo_testo_preparato()
    {
        var stato = Nuovo();
        await stato.CaricaAsync();
        await stato.CreaProfiloAsync("Cliente di prova");
        stato.Script[0] = "-- vecchio\nSELECT 1;";
        await stato.AnonimizzaAsync(); // c001
        stato.Script[0] = "-- uno\nSELECT 1;\n-- due\nSELECT 2;";
        await stato.AnonimizzaAsync(); // c002 e c003

        stato.RispostaIa = "/* c002 */\nSELECT 1;";
        await stato.RipristinaAsync();
        Assert.Equal([3], stato.Ripristinato!.Risultato.Commenti!.Persi);

        // Dopo un riavvio non si sa che cosa era stato inviato: meglio non dire nulla che contare commenti vecchi.
        var riavviato = Nuovo();
        await riavviato.CaricaAsync();
        riavviato.RispostaIa = "/* c002 */\nSELECT 1;";
        await riavviato.RipristinaAsync();
        Assert.Empty(riavviato.Ripristinato!.Risultato.Avvisi);
    }

    // --- script già anonimizzati ---

    [Fact]
    public async Task Uno_script_gia_anonimizzato_si_riconosce_prima_di_toccare_la_mappa()
    {
        var stato = Nuovo();
        await stato.CaricaAsync();
        await stato.CreaProfiloAsync("Cliente di prova");
        stato.Script[0] = "SELECT Id FROM Vendite.dbo.Ordini;";
        Assert.Empty(stato.NomiGiaAnonimi());
        await stato.AnonimizzaAsync();

        stato.Script[0] = stato.Anonimizzato!.Risultato.Script[0].Testo!;

        Assert.Equal(["db_01", "tbl_001"], stato.NomiGiaAnonimi());
    }

    // --- backup ---

    private const string Password = "password di prova";

    private async Task<(StatoApp Stato, string File)> ConBackup()
    {
        var stato = Nuovo();
        await stato.CaricaAsync();
        await stato.CreaProfiloAsync("Alfa");
        stato.Script[0] = "SELECT Id FROM dbo.Ordini;";
        await stato.AnonimizzaAsync();
        var file = Path.Combine(_cartella, "prova.anonbackup");
        await stato.CreaBackupAsync(file, Password);
        return (stato, file);
    }

    [Fact]
    public async Task Il_backup_riporta_i_profili_su_un_altro_pc()
    {
        var (_, file) = await ConBackup();
        var altroPc = new StatoApp(new OpzioniApp(Path.Combine(_cartella, "altro"), "test"), new SenzaCifratura());
        await altroPc.CaricaAsync();

        Assert.Equal(new EsitoImportBackup(1, 0, 0), await altroPc.ImportaBackupAsync(file, Password, sostituisci: false));

        Assert.Equal("Alfa", altroPc.Corrente?.Profilo.Nome);
        altroPc.RispostaIa = "SELECT Id FROM dbo.tbl_001;";
        await altroPc.RipristinaAsync();
        Assert.Equal("SELECT Id FROM dbo.Ordini;", altroPc.Ripristinato!.Risultato.Testo);
    }

    [Fact]
    public async Task I_profili_presenti_restano_come_sono_se_non_si_chiede_di_sostituirli()
    {
        var (stato, file) = await ConBackup();
        var id = stato.Corrente!.Profilo.Id;
        await stato.RinominaAsync(id, "Beta");

        Assert.Equal(new EsitoImportBackup(0, 0, 1), await stato.ImportaBackupAsync(file, Password, sostituisci: false));
        Assert.Equal("Beta", stato.Corrente!.Profilo.Nome);

        Assert.Equal(new EsitoImportBackup(0, 1, 0), await stato.ImportaBackupAsync(file, Password, sostituisci: true));
        Assert.Equal("Alfa", Assert.Single(stato.Profili).Profilo.Nome);
        Assert.Null(stato.Anonimizzato);
    }

    [Fact]
    public async Task Un_nome_gia_usato_da_un_altro_profilo_non_diventa_doppio()
    {
        var (stato, file) = await ConBackup();
        await stato.EliminaAsync(stato.Corrente!.Profilo.Id);
        await stato.CreaProfiloAsync("Alfa");

        await stato.ImportaBackupAsync(file, Password, sostituisci: false);

        Assert.Equal(["Alfa", "Alfa (backup)"], stato.Profili.Select(p => p.Profilo.Nome));
    }

    [Fact]
    public async Task Con_la_password_sbagliata_non_cambia_niente()
    {
        var (stato, file) = await ConBackup();
        await stato.EliminaAsync(stato.Corrente!.Profilo.Id);

        await Assert.ThrowsAsync<BackupNonLeggibileException>(() => stato.ImportaBackupAsync(file, "altra password", sostituisci: true));
        Assert.Empty(stato.Profili);
    }

    private const string Piano = "<ShowPlanXML xmlns=\"http://schemas.microsoft.com/sqlserver/2004/07/showplan\" Version=\"1.5\" Build=\"15.0.1\"><BatchSequence>" +
        "<Batch><Statements><StmtSimple StatementText=\"SELECT 1 FROM dbo.Ordini WHERE Citta = N'Borgo Finto'\" /></Statements></Batch></BatchSequence></ShowPlanXML>";

    [Fact]
    public async Task Un_piano_si_anonimizza_e_i_suoi_valori_restano_nel_profilo_finche_non_si_cancellano()
    {
        var stato = Nuovo();
        await stato.CaricaAsync();
        await stato.CreaProfiloAsync("Alfa");
        stato.Script[0] = Piano;
        await stato.AnonimizzaAsync();

        Assert.False(stato.Anonimizzato!.Controllo.RichiedeConferma);
        Assert.DoesNotContain("Borgo Finto", stato.Anonimizzato.Testo.Testo);

        var riavviato = Nuovo();
        await riavviato.CaricaAsync();
        Assert.Equal(1, riavviato.Corrente!.Mappa.NumeroValori);
        riavviato.RispostaIa = "WHERE Citta = N'val_001' su tbl_001";
        await riavviato.RipristinaAsync();
        Assert.Equal("WHERE Citta = N'Borgo Finto' su Ordini", riavviato.Ripristinato!.Risultato.Testo);

        await riavviato.CancellaValoriAsync(riavviato.Corrente.Profilo.Id);
        Assert.Null(riavviato.Ripristinato);

        var ancora = Nuovo();
        await ancora.CaricaAsync();
        Assert.Equal(0, ancora.Corrente!.Mappa.NumeroValori);
        Assert.Contains(ancora.Corrente.Mappa.Voci, v => v.Originale == "Ordini");
    }

    [Fact]
    public void Un_testo_aggiunto_va_nel_primo_riquadro_vuoto_o_in_uno_nuovo()
    {
        var stato = Nuovo();
        stato.AggiungiTesto("uno");
        stato.AggiungiTesto("due");
        Assert.Equal(["uno", "due"], stato.Script);
    }
}
