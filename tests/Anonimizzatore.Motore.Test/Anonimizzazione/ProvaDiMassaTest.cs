using System.Diagnostics;
using Anonimizzatore.Motore.Anonimizzazione;
using Anonimizzatore.Motore.Controllo;
using Anonimizzatore.Motore.Deanonimizzazione;
using Anonimizzatore.Motore.Lettura;
using Anonimizzatore.Motore.Mappa;
using static Anonimizzatore.Motore.Test.Anonimizzazione.Aiuti;

namespace Anonimizzatore.Motore.Test.Anonimizzazione;

/// <summary>
/// Difetti trovati provando l'app su circa 19.000 script, piani ed eventi pubblici (24/12/2026). Gli esempi qui sono INVENTATI e riproducono solo la
/// forma che dava il problema; i casi di fuga (password e nomi in istruzioni rare) sono in <c>Esempi/fughe.txt</c>.
/// </summary>
public class ProvaDiMassaTest
{
    [Fact]
    public void Tante_righe_di_commento_in_una_stringa_non_bloccano_l_app()
    {
        var commenti = string.Concat(Enumerable.Repeat("-- riga di commento\r\n   ", 60));
        var tempo = Stopwatch.StartNew();
        Anon($"SET @testo = N'{commenti}!';");
        Assert.True(tempo.Elapsed < TimeSpan.FromSeconds(20));
    }

    // --- nomi di SQL Server che non vanno cambiati ---

    [Theory]
    [InlineData("SELECT databases.name FROM sys.databases;")]
    [InlineData("SELECT objects.name FROM sys.objects objects JOIN sys.columns ON columns.object_id = objects.object_id;")]
    [InlineData("SELECT * FROM sys.types WHERE name IN ('varchar', 'datetime2');")]
    [InlineData("SELECT TYPE_ID('int');")]
    [InlineData("SELECT * FROM sys.dm_xe_sessions WHERE name = 'system_health';")]
    [InlineData("EXEC sp_MSforeachdb @command1 = 'USE [?]', @replacechar = '?';")]
    [InlineData("EXEC sp_getapplock @Resource = 'x', @LockMode = 'Exclusive', @LockOwner = 'Session';")]
    [InlineData("EXECUTE dbo.IndexOptimize @Databases = 'USER_DATABASES', @LogToTable = 'Y'; EXEC master.dbo.sp_WhoIsActive; EXEC sp_BlitzFirst;")]
    [InlineData("SELECT * FROM SSISDB.catalog.executions;")]
    [InlineData("DECLARE @JobCategory nvarchar(50) = 'Database Maintenance';")]
    [InlineData("INSERT BULK dbo.Log (Id int NOT NULL, TIMESTAMP);")]
    public void I_nomi_di_sistema_restano(string sql) => Assert.Equal(sql, Anon(sql));

    [Fact]
    public void Le_colonne_di_OPENJSON_e_i_metodi_di_XML_restano()
    {
        Assert.Equal("""
            SELECT j.Citta, a.Dati.value('(/ordine/righe/text())[1]', 'int'), x.n.value('@id', 'int')
            FROM dbo.tbl_001 AS a
            CROSS APPLY a.Dati.nodes('//ordine/data/riga') AS x(n)
            CROSS APPLY OPENJSON(a.Extra) WITH (Citta nvarchar(50) '$.citta') AS j;
            """, Anon("""
            SELECT j.Citta, a.Dati.value('(/ordine/righe/text())[1]', 'int'), x.n.value('@id', 'int')
            FROM dbo.Ordini AS a
            CROSS APPLY a.Dati.nodes('//ordine/data/riga') AS x(n)
            CROSS APPLY OPENJSON(a.Extra) WITH (Citta nvarchar(50) '$.citta') AS j;
            """));
    }

    [Fact]
    public void Un_percorso_dopo_un_espressione_XPath_si_nasconde_lo_stesso()
    {
        var testo = Anon(@"PRINT 'uso (/a/b/text())[1] e poi \\SRVACME\Archivio\x.txt';");
        Assert.Contains("(/a/b/text())[1]", testo);
        Assert.DoesNotContain("SRVACME", testo);
    }

    // --- variabili con un nome parlante ---

    [Fact]
    public void Il_SQL_in_una_variabile_che_parla_di_utenti_resta_SQL()
    {
        Assert.Equal("DECLARE @user_sql nvarchar(max) = N'SELECT Id FROM dbo.tbl_001';",
            Anon("DECLARE @user_sql nvarchar(max) = N'SELECT Id FROM dbo.Clienti';"));
        var lungo = "DECLARE @user_perm nvarchar(max) = N'\r\nSELECT Id\r\nFROM dbo.Clienti';";
        Assert.Equal(lungo.Replace("Clienti", "tbl_001"), Anon(lungo));
    }

    [Fact]
    public void Il_proprietario_di_un_job_e_un_login() =>
        Assert.Equal("DECLARE @JobOwner sysname = 'usr_001';", Anon("DECLARE @JobOwner sysname = 'mrossi';"));

    [Fact]
    public void L_alias_dichiarato_in_un_altro_pezzo_di_SQL_resta()
    {
        Assert.Equal("SET @a = N'SELECT 1 FROM dbo.tbl_001 AS ordprec'; SET @b = N'SELECT ordprec.Id';",
            Anon("SET @a = N'SELECT 1 FROM dbo.Ordini AS ordprec'; SET @b = N'SELECT ordprec.Id';"));
    }

    // --- siti pubblici ---

    [Fact]
    public void I_siti_di_documentazione_restano_e_gli_altri_no()
    {
        var mappa = new MappaCliente();
        var r = AnonimizzatoreScript.Anonimizza(
            ["PRINT 'https://learn.microsoft.com/sql/x'; PRINT 'http://schemas.microsoft.com/sqlserver/2004/07/showplan'; PRINT 'https://portale.acme.it';"],
            NuovoProfilo(), mappa).Script[0];
        Assert.Contains("https://learn.microsoft.com/sql/x", r.Testo);
        Assert.Contains("http://schemas.microsoft.com/sqlserver/2004/07/showplan", r.Testo);
        Assert.DoesNotContain("acme", r.Testo);
        Assert.Empty(r.Avvisi);
    }

    // --- modalità di riserva ---

    [Fact]
    public void In_modalita_di_riserva_le_funzioni_di_sistema_non_sono_tabelle()
    {
        var testo = Anon("SELECT * FROM STRING_SPLIT(@x, ',') JOIN dbo.Ordini o ON; ALTER DATABASE SCOPED CONFIGURATION SET MAXDOP = 1; SELECT * FROM inserted;");
        Assert.Contains("FROM STRING_SPLIT(", testo);
        Assert.Contains("DATABASE SCOPED CONFIGURATION", testo);
        Assert.Contains("FROM inserted", testo);
        Assert.Contains("dbo.tbl_001", testo);
    }

    // --- identificatori mai visti ---

    [Fact]
    public void Un_nome_che_nessuna_regola_riconosce_si_nasconde_e_si_segnala()
    {
        var r = AnonimizzatoreScript.Anonimizza(["ALTER FEDERATION FedAcme DROP AT (LOW k = 1)"], NuovoProfilo(), new MappaCliente()).Script[0];
        Assert.DoesNotContain("Acme", r.Testo);
        Assert.Contains(r.Avvisi, a => a.Messaggio.Contains("FedAcme"));
    }

    // --- ripristino ---

    [Theory]
    [InlineData("EXEC('SELECT 1 FROM dbo.[L''Ordine] WHERE a = ''[L''''Ordine]''');")]
    [InlineData("SELECT 1 FROM dbo.[L'Ordine]; PRINT 'x'; SELECT 2 FROM dbo.[L'Ordine];")]
    [InlineData("SELECT 1 FROM dbo.[Voce Ordine]; RAISERROR('Errore su Voce Ordine alla riga 3', 16, 1);")]
    [InlineData(@"BACKUP DATABASE Vendite TO DISK = 'D:\L''Aquila\x.bak';")]
    [InlineData("SELECT 1 FROM [Ordini ]; EXEC sp_help 'Ordini ';")]
    public void Apostrofi_spazi_e_parentesi_tornano_identici(string sql)
    {
        var mappa = new MappaCliente();
        var testo = AnonimizzatoreScript.Anonimizza([sql], NuovoProfilo(), mappa).Script[0].Testo!;
        Assert.NotEqual(sql, testo);
        Assert.Equal(sql, new DeAnonimizzatore(mappa).DeAnonimizza(testo).Testo);
    }

    [Fact]
    public void Un_nome_con_spazi_in_un_SQL_nuovo_dell_IA_riceve_le_parentesi()
    {
        var mappa = new MappaCliente();
        AnonimizzatoreScript.Anonimizza(["SELECT 1 FROM dbo.[Voce Ordine];"], NuovoProfilo(), mappa);
        var r = new DeAnonimizzatore(mappa);
        Assert.Equal("EXEC('SELECT * FROM dbo.[Voce Ordine]')", r.DeAnonimizza("EXEC('SELECT * FROM dbo.tbl_001')").Testo);
        Assert.Equal("L'indice su [Voce Ordine] manca, l'altro c'è.", r.DeAnonimizza("L'indice su tbl_001 manca, l'altro c'è.").Testo);
    }

    [Fact]
    public void Un_piano_restituito_dall_IA_resta_XML_valido_con_la_sua_codifica()
    {
        const string piano = """
            <?xml version="1.0" encoding="utf-8"?>
            <ShowPlanXML xmlns="http://schemas.microsoft.com/sqlserver/2004/07/showplan" Version="1.6"><BatchSequence><Batch><Statements><StmtSimple StatementText="SELECT 1 -- a &lt; b &amp; c&#xD;&#xA;FROM dbo.[R&amp;D] WHERE Nome = N'x &lt; y'" StatementId="1"/></Statements></Batch></BatchSequence></ShowPlanXML>
            """;
        var mappa = new MappaCliente();
        var testo = AnonimizzatoreScript.Anonimizza([piano], NuovoProfilo(), mappa).Script[0].Testo!;
        Assert.DoesNotContain("R&amp;D", testo);
        var tornato = new DeAnonimizzatore(mappa).DeAnonimizza(testo).Testo;
        Assert.StartsWith("<?xml version=\"1.0\" encoding=\"utf-8\"?>", tornato);
        Assert.True(System.Xml.Linq.XNode.DeepEquals(System.Xml.Linq.XDocument.Parse(piano), System.Xml.Linq.XDocument.Parse(tornato)));
    }

    // --- controllo anti-fuga: allarmi inutili ---

    [Theory]
    [InlineData("SET @s = 'ALTER LOGIN x WITH PASSWORD = ''' + @pwd + '''';")]
    [InlineData("SELECT * FROM sys.sql_modules WHERE definition LIKE '%PASSWORD = 0x%';")]
    [InlineData("SELECT CONVERT(xml, N'<ShowPlanXML xmlns=\"http://schemas.microsoft.com/sqlserver/2004/07/showplan\"/>');")]
    public void Il_codice_che_compone_password_o_piani_non_blocca_la_copia(string sql)
    {
        var mappa = new MappaCliente();
        var r = AnonimizzatoreScript.Anonimizza([sql], NuovoProfilo(), mappa);
        Assert.False(ControlloAntiFuga.Verifica([sql], r, mappa, NuovoProfilo()).RichiedeConferma);
    }

    [Fact]
    public void Un_pezzo_di_piano_con_dati_dentro_una_stringa_blocca_ancora()
    {
        const string sql = "SET @x = N'<RelOp NodeId=\"0\"><Object Database=\"[Vendite]\" Table=\"[Clienti]\"/></RelOp>';";
        var mappa = new MappaCliente();
        var r = AnonimizzatoreScript.Anonimizza([sql], NuovoProfilo(), mappa);
        Assert.True(LettoreScript.Leggi(sql).Valido);
        Assert.Contains(ControlloAntiFuga.Verifica([sql], r, mappa, NuovoProfilo()).Fughe, f => f.Tipo == TipoFuga.DocumentoNonLetto);
    }
}
