using Anonimizzatore.Motore.Anonimizzazione;
using Anonimizzatore.Motore.Controllo;
using Anonimizzatore.Motore.Deanonimizzazione;
using Anonimizzatore.Motore.Documenti;
using Anonimizzatore.Motore.Legenda;
using Anonimizzatore.Motore.Mappa;
using Anonimizzatore.Motore.Profili;
using Anonimizzatore.Motore.Test.Anonimizzazione;

namespace Anonimizzatore.Motore.Test.Documenti;

/// <summary>
/// Griglie e messaggi. I file di <c>Esempi/messaggi</c> sono output veri di un SQL Server 2019 di prova, con database e dati INVENTATI.
/// </summary>
public class GriglieEMessaggiTest
{
    private static readonly string[] File = ["errori-en.txt", "errori-it.txt", "errorlog.txt", "storico-job.txt", "whoisactive.txt"];
    public static TheoryData<string> Esempi => [.. File];

    // Colonne escluse: nel profilo di base restano in chiaro.
    private static readonly string[] Veri =
    [
        "Acme", "GestionaleAcme", "SRVACME01", "NASACME", "ACMEDOM", "acme_web", "acme_vecchio", "svc_acme", "mario", "finto", "Ordini", "Righe", "ArchivioAcme",
        "usp_InserisciOrdine", "usp_Manca", "NonEsiste", "Rossi", "Bianchi", "Verdi", "Impresa", "Inventata", "NomeDavvero", "Notturno", "Carica", "DatiAcme", "copie",
        "10.20.30.40", "PC-ACME-07",
    ];

    private static (ScriptAnonimizzato Script, EsitoControllo Controllo) Anon(string testo, MappaCliente mappa, Profilo? profilo = null)
    {
        profilo ??= new Profilo { Nome = "Prova" };
        var r = AnonimizzatoreScript.Anonimizza([testo], profilo, mappa);
        return (r.Script[0], ControlloAntiFuga.Verifica([testo], r, mappa, profilo));
    }

    private static string Uno(string testo)
    {
        var (script, controllo) = Anon(testo, new MappaCliente());
        Assert.False(controllo.RichiedeConferma, string.Join("; ", controllo.Fughe.Select(f => f.Messaggio)));
        return script.Testo!;
    }

    // --- esempi interi ---

    [Theory, MemberData(nameof(Esempi))]
    public void NessunNomeVeroETornaIdentico(string file)
    {
        var originale = Aiuti.LeggiEsempio(Path.Combine("messaggi", file));
        var mappa = new MappaCliente();
        var (script, controllo) = Anon(originale, mappa);

        Assert.Equal(file == "whoisactive.txt" ? TipoDocumento.Griglia : TipoDocumento.Messaggi, script.Tipo);
        foreach (var vero in Veri) Assert.DoesNotMatch($@"(?i)(?<![\p{{L}}\d]){System.Text.RegularExpressions.Regex.Escape(vero)}(?![\p{{L}}\d])", script.Testo!);
        Assert.False(controllo.RichiedeConferma, string.Join("; ", controllo.Fughe.Select(f => f.Messaggio)));
        // Le maiuscole sono quelle della prima volta che si è visto il nome (qui «2 righe» dopo la tabella Righe). Un nome con spazi o trattini torna tra parentesi quadre, come nel codice.
        static string SenzaQuadre(string t) => t.Replace("[", "").Replace("]", "").ToLowerInvariant();
        Assert.Equal(SenzaQuadre(originale), SenzaQuadre(new DeAnonimizzatore(mappa).DeAnonimizza(script.Testo!).Testo));
        Assert.Equal(script.Testo, Anon(originale, mappa).Script.Testo); // nomi stabili
    }

    [Fact]
    public void StessiNomiDegliScript()
    {
        var mappa = new MappaCliente();
        var r = AnonimizzatoreScript.Anonimizza(
            ["Table 'vOrdini'. Scan count 1, logical reads 3.\nTable 'Ordini'. Scan count 1, logical reads 30.", "CREATE VIEW dbo.vOrdini AS SELECT * FROM dbo.Ordini"],
            new Profilo { Nome = "Prova" }, mappa);
        Assert.Contains("Table 'vw_001'. Scan", r.Script[0].Testo);
        Assert.Contains("Table 'tbl_001'. Scan", r.Script[0].Testo);
        Assert.Equal("CREATE VIEW dbo.vw_001 AS SELECT * FROM dbo.tbl_001", r.Script[1].Testo);
    }

    // --- riconoscimento ---

    [Theory]
    [InlineData("SELECT\tId,\tNome\nFROM\tdbo.Ordini")]
    [InlineData("\t\tId int,\n\t\tNome varchar(20)")]
    [InlineData("Id\tint\tNOT NULL,\nNome\tvarchar(20)\tNULL,")]
    [InlineData("-- Msg 547, Level 16, State 0\nUPDATE dbo.Ordini SET a = 1")]
    [InlineData("BACKUP DATABASE Vendite TO DISK = 'x'")]
    [InlineData("DBCC CHECKDB('Vendite')")]
    [InlineData("@a\tint\n@b\tint")]
    public void UnoScriptRestaUnoScript(string testo) => Assert.Equal(TipoDocumento.Sql, Riconoscitore.Riconosci(testo));

    [Fact]
    public void GliEsempiDiScriptNonSiConfondono() =>
        Assert.All(Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "Esempi"), "*.sql", SearchOption.AllDirectories),
            f => Assert.Equal(TipoDocumento.Sql, Riconoscitore.Riconosci(System.IO.File.ReadAllText(f))));

    // --- messaggi ---

    [Theory]
    [InlineData("Invalid object name 'dbo.ZqOrdini'.", "Invalid object name 'dbo.tbl_001'.")]
    [InlineData("Cannot open database \"ZqDb\" requested by the login. The login failed.", "Cannot open database \"db_01\" requested by the login. The login failed.")]
    [InlineData("Login failed for user 'ZQDOM\\mario'.", "Login failed for user 'dom_01\\usr_001'.")]
    [InlineData("Login failed for user 'NT AUTHORITY\\SYSTEM'.", "Login failed for user 'NT AUTHORITY\\SYSTEM'.")]
    [InlineData("Incorrect syntax near the keyword 'FROM'.", "Incorrect syntax near the keyword 'FROM'.")]
    [InlineData("Conversion failed when converting the varchar value 'L'Aquila' to data type int.", "Conversion failed when converting the varchar value 'val_001' to data type int.")]
    [InlineData("Starting up database 'master'.", "Starting up database 'master'.")]
    [InlineData("The table zq_vendite is full.", "The table tbl_001 is full.")]
    [InlineData("The mail of mario@zq.example was refused.", "The mail of mail_001@example.invalid was refused.")]
    [InlineData("Violation of UNIQUE KEY constraint 'UQ_ZqCliente'. The duplicate key value is (backup, 12, <NULL>).",
        "Violation of UNIQUE KEY constraint 'uq_001'. The duplicate key value is (val_001, 12, <NULL>).")]
    [InlineData("L'entità server 'zq_web' esiste già.", "L'entità server 'usr_001' esiste già.")]
    public void UnMessaggio(string messaggio, string atteso) =>
        Assert.Equal("Msg 1, Level 16, State 1, Line 1\n" + atteso, Uno("Msg 1, Level 16, State 1, Line 1\n" + messaggio));

    [Theory]
    [InlineData("Msg 50000, Level 16, State 1, Line 1\nOrdine numero 5 in ritardo", "Msg 50000, Level 16, State 1, Line 1\nval_001")]
    [InlineData("2026-12-20 02:00:12.10 spid51  Error: 50000, Severity: 16, State: 1.\n2026-12-20 02:00:12.10 spid51  Database in ritardo\n2026-12-20 02:00:13.10 spid51  Clearing tempdb database.",
        "2026-12-20 02:00:12.10 spid51  Error: 50000, Severity: 16, State: 1.\n2026-12-20 02:00:12.10 spid51  val_001\n2026-12-20 02:00:13.10 spid51  Clearing tempdb database.")]
    [InlineData("LogDate\tProcessInfo\tText\n2026-12-20\tspid51\tError: 50000, Severity: 16, State: 1.\n2026-12-20\tspid51\tDatabase in ritardo",
        "LogDate\tProcessInfo\tText\n2026-12-20\tspid51\tError: 50000, Severity: 16, State: 1.\n2026-12-20\tspid51\tval_001")]
    public void IlTestoDiUnErroreDelClienteDiventaUnValore(string testo, string atteso) => Assert.Equal(atteso, Uno(testo));

    [Fact]
    public void UnaPasswordNonEntraInMappa()
    {
        var mappa = new MappaCliente();
        var (script, controllo) = Anon("Msg 1, Level 16, State 1, Line 1\nCannot connect, password=ZqSegreta1 is wrong.", mappa);
        Assert.Contains("password=<password> is", script.Testo);
        Assert.False(controllo.RichiedeConferma);
        Assert.DoesNotContain(mappa.Voci, v => v.Originale.Contains("Segreta"));
    }

    [Fact]
    public void UnTestoInFormatoTabellaDaUnAvviso() =>
        Assert.Contains(Anon("Changed database context to 'ZqDb'.\nNome       Citta\n---------- ----------\nZqMario    ZqRoma", new MappaCliente()).Script.Avvisi,
            a => a.Messaggio.Contains("Results to Grid") && a.Riga == 3);

    // --- griglie ---

    [Theory]
    [InlineData("name\tdatabase_id\nZqDb\t5", "name\tdatabase_id\ndb_01\t5")]
    [InlineData("jobname\tlast_run_message\nZq notturno\tThe job succeeded.", "jobname\tlast_run_message\njob_001\tThe job succeeded.")]
    [InlineData("statement\tequality_columns\n[ZqDb].[dbo].[ZqOrdini]\t[Id]", "statement\tequality_columns\n[db_01].[dbo].[tbl_001]\t[Id]")]
    [InlineData("wait_info\tblk\n(2x: 1/3ms)PAGELATCH_UP:ZqDb:1(PFS)\t5", "wait_info\tblk\n(2x: 1/3ms)PAGELATCH_UP:db_01:1(PFS)\t5")]
    [InlineData("login_name\tstatus\nsa\tsleeping\nZQDOM\\mario\tZqMoroso", "login_name\tstatus\nsa\tsleeping\ndom_01\\usr_001\tval_001")]
    [InlineData("command\tcmd\nBACKUP DATABASE\tEXEC dbo.usp_Zq", "command\tcmd\nBACKUP DATABASE\tEXEC dbo.usp_001")]
    [InlineData("Finding\tDetails\nHeaps\tThe [ZqDb] database has 2 heaps.", "Finding\tDetails\nHeaps\tThe [db_01] database has 2 heaps.")]
    [InlineData("utente\tPassword\nzq\t1234", "utente\tPassword\nusr_001\t<password>")]
    [InlineData("spid\ttext\n5\t\"SELECT 1\nFROM dbo.ZqOrdini\"", "spid\ttext\n5\t\"SELECT 1\nFROM dbo.tbl_001\"")]
    public void UnaCella(string griglia, string atteso) => Assert.Equal(atteso, Uno(griglia));

    [Fact]
    public void ITestiDiUnaColonnaIgnotaDiventanoValoriConUnAvviso()
    {
        var (script, _) = Anon("Cognome\timporto\tdata\nbackup\t12,50\t2026-01-01\nZqRossi\tNULL\tNULL", new MappaCliente());
        Assert.Equal("Cognome\timporto\tdata\nval_001\t12,50\t2026-01-01\nval_002\tNULL\tNULL", script.Testo);
        Assert.Contains(script.Avvisi, a => a.Messaggio.Contains("Cognome"));
    }

    [Fact]
    public void SenzaIntestazioniTuttiITestiDiventanoValori()
    {
        var (script, _) = Anon("58\tsuspended\tZqMario\n59\trunning\tZqLuigi", new MappaCliente());
        Assert.Equal("58\tval_001\tval_002\n59\tval_003\tval_004", script.Testo);
        Assert.Contains(script.Avvisi, a => a.Messaggio.Contains("Copy with Headers"));
    }

    [Fact]
    public void DueGriglieUnaSottoLAltra() =>
        Assert.Equal("name\tdatabase_id\ndb_01\t5\n\njob_name\tenabled\tnota\njob_001\t1\tval_001",
            Uno("name\tdatabase_id\nZqDb\t5\n\njob_name\tenabled\tnota\nZqJob\t1\tZqNota"));

    [Fact]
    public void IPianiDentroLeCelleSiTolgono()
    {
        var (script, _) = Anon("session_id\tquery_plan\n5\t<ShowPlanXML xmlns=\"x\"><a Table=\"ZqOrdini\"/></ShowPlanXML>", new MappaCliente());
        Assert.Equal("session_id\tquery_plan\n5\t<rimosso>", script.Testo);
        Assert.Contains(script.Avvisi, a => a.Messaggio.Contains("piano"));
    }

    [Fact]
    public void LaBlacklistValeAncheQui()
    {
        var profilo = new Profilo { Nome = "Prova" };
        profilo.Blacklist.Add("server");
        var (script, controllo) = Anon("Finding\tDetails\nBackup\tThe server is slow.", new MappaCliente(), profilo);
        Assert.Equal("Finding\tDetails\nBackup\tThe txt_001 is slow.", script.Testo);
        Assert.False(controllo.RichiedeConferma);
    }

    // --- controllo e testo per l'IA ---

    [Fact]
    public void IlControlloFermaUnNomeRimasto()
    {
        var profilo = new Profilo { Nome = "Prova" };
        const string testo = "Msg 1, Level 16, State 1, Line 1\nThe value 'ZqRossi' is wrong.";
        var finto = new RisultatoAnonimizzazione([new ScriptAnonimizzato(testo, []) { Tipo = TipoDocumento.Messaggi }]);
        Assert.True(ControlloAntiFuga.Verifica([testo], finto, new MappaCliente(), profilo).RichiedeConferma);
    }

    [Fact]
    public void IlTestoPerLIaDiceCheCosE()
    {
        var mappa = new MappaCliente();
        var r = AnonimizzatoreScript.Anonimizza(["name\tdatabase_id\nZqDb\t5"], new Profilo { Nome = "Prova" }, mappa);
        var testo = TestoPerIA.Componi(r, mappa).Testo;
        Assert.Contains("griglia di risultati", testo);
        Assert.Contains("name\tdatabase_id", testo);
        Assert.Contains("db_01: database", testo);
    }
}
