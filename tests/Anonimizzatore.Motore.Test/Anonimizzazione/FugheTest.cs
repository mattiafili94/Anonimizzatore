using System.Text.RegularExpressions;
using Anonimizzatore.Motore.Anonimizzazione;
using Anonimizzatore.Motore.Controllo;
using Anonimizzatore.Motore.Lettura;
using Anonimizzatore.Motore.Mappa;
using static Anonimizzatore.Motore.Test.Anonimizzazione.Aiuti;

namespace Anonimizzatore.Motore.Test.Anonimizzazione;

/// <summary>
/// Fughe trovate nella revisione del 24/12/2026. In <c>Esempi/fughe.txt</c> ogni riga è uno script a sé, con nomi INVENTATI riconoscibili:
/// tutti i nomi da nascondere contengono "Zq", tutte le password sono "Segreta" più una cifra. Per provare un caso nuovo basta una riga.
/// </summary>
public class FugheTest
{
    public static TheoryData<string> Casi => [.. LeggiEsempio("fughe.txt").Split('\n').Select(r => r.TrimEnd('\r')).Where(r => r.Length > 0)];

    [Theory]
    [MemberData(nameof(Casi))]
    public void Nessun_nome_e_nessuna_password_escono(string sql)
    {
        var mappa = new MappaCliente();
        var risultato = AnonimizzatoreScript.Anonimizza([sql], NuovoProfilo(), mappa);
        var testo = risultato.Script[0].Testo!;

        Assert.DoesNotMatch(new Regex(@"Zq|Segreta\d", RegexOptions.IgnoreCase), testo);
        Assert.Equal(LettoreScript.Leggi(sql).Valido, LettoreScript.Leggi(testo).Valido);
        Assert.False(ControlloAntiFuga.Verifica([sql], risultato, mappa, NuovoProfilo()).RichiedeConferma);
        Assert.DoesNotContain(mappa.Voci, v => v.Originale.Contains("Segreta")); // le password non si salvano mai

        // Le password non tornano; tutto il resto sì.
        if (!sql.Contains("Segreta")) Assert.Equal(sql, RipristinaPerProva(testo, mappa), ignoreCase: true);
    }

    // --- nomi nelle stringhe ---

    [Fact]
    public void Un_nome_nella_stringa_e_lo_stesso_nome_nel_codice_diventano_uguali()
    {
        Assert.Equal("""
            IF OBJECT_ID(N'[sch_01].[tbl_001]', 'U') IS NOT NULL DROP TABLE sch_01.tbl_001;
            EXEC sp_rename 'sch_01.tbl_001.Importo', 'Totale', 'COLUMN';
            """, Anon("""
            IF OBJECT_ID(N'[Vendite].[Ordini]', 'U') IS NOT NULL DROP TABLE Vendite.Ordini;
            EXEC sp_rename 'Vendite.Ordini.Importo', 'Totale', 'COLUMN';
            """));
    }

    [Theory]
    [InlineData("SELECT 1 WHERE OBJECT_ID('tempdb..#appoggio') IS NOT NULL;")]
    [InlineData("SELECT DB_ID('master'), SCHEMA_ID('dbo'), OBJECT_ID('sys.objects');")]
    [InlineData("SELECT * FROM sys.databases WHERE name NOT IN ('master', 'tempdb');")]
    [InlineData("SELECT 1 WHERE CURRENT_TIMESTAMP = '2026-01-01' AND SYSTEM_USER = 'sa';")]
    [InlineData("SELECT Nome FROM dbo.Log WHERE name = 'Mario';")] // non è una vista di sistema: è un dato
    public void I_nomi_di_sistema_e_i_dati_nelle_stringhe_restano(string sql) =>
        Assert.Equal(sql, Anon(sql));

    [Fact]
    public void Il_tipo_di_oggetto_dipende_dalla_vista_di_sistema()
    {
        Assert.Equal(
            "SELECT 1 FROM sys.schemas s JOIN sys.tables t ON t.schema_id = s.schema_id WHERE s.name = 'sch_01' AND t.name = 'tbl_001';",
            Anon("SELECT 1 FROM sys.schemas s JOIN sys.tables t ON t.schema_id = s.schema_id WHERE s.name = 'Vendite' AND t.name = 'Ordini';"));
    }

    [Fact]
    public void Un_like_su_un_nome_si_segnala()
    {
        var esito = AnonimizzatoreScript.Anonimizza(["SELECT * FROM sys.tables WHERE name LIKE 'Ordini%';"], NuovoProfilo(), new MappaCliente()).Script[0];
        Assert.Contains("LIKE", Assert.Single(esito.Avvisi).Messaggio);
    }

    // --- righe SQLCMD e modalità di riserva ---

    [Theory]
    [InlineData("SELECT '/* x'\n")]
    [InlineData("-- vedi /* sotto\n")]
    [InlineData("SELECT 1 AS [a/*b]\n")]
    public void Un_inizio_di_commento_finto_non_nasconde_le_righe_sqlcmd(string prima)
    {
        var testo = Anon(prima + ":setvar DbPassword Segreta1\n:connect SRVX -U mario -P Segreta1\n");

        Assert.Contains(":setvar DbPassword <password>\n:connect srv_01 -U usr_001 -P <password>\n", testo);
    }

    [Theory]
    [InlineData("EXEC sp_addlogin 'mario', 'Segreta1'", "EXEC sp_addlogin 'usr_001', '<password>'")]
    [InlineData("EXEC sp_addlinkedsrvlogin @rmtsrvname = N'SRVX', @rmtpassword = 'Segreta1'",
        "EXEC sp_addlinkedsrvlogin @rmtsrvname = N'srv_01', @rmtpassword = '<password>'")]
    [InlineData("CREATE CREDENTIAL Cloud WITH IDENTITY = 'mario', SECRET = 'Segreta1'",
        "CREATE CREDENTIAL obj_001 WITH IDENTITY = 'usr_001', SECRET = '<password>'")]
    [InlineData("DECLARE @AppPwd nvarchar(50) = N'Segreta1', @DbName sysname = 'Vendite'",
        "DECLARE @AppPwd nvarchar(50) = N'<password>', @DbName sysname = 'db_01'")]
    public void In_modalita_di_riserva_le_procedure_e_le_variabili_valgono_come_negli_script_validi(string sql, string atteso) =>
        Assert.StartsWith(atteso, Anon(sql + "\nSELEC FROM WHERE x"));

    // --- righe di comando ---

    [Theory]
    [InlineData("powershell -File x.ps1 -Path 10")]
    [InlineData("powershell Get-ChildItem -Properties Name")]
    public void Un_opzione_di_powershell_non_si_scambia_per_una_di_sqlcmd(string comando) =>
        Assert.Equal($"EXEC xp_cmdshell '{comando}'", Anon($"EXEC xp_cmdshell '{comando}'"));

    [Fact]
    public void La_query_di_sqlcmd_si_anonimizza_come_uno_script()
    {
        Assert.Equal("EXEC xp_cmdshell 'sqlcmd -S srv_01 -Q \"SELECT Id FROM dbo.tbl_001\"'",
            Anon("EXEC xp_cmdshell 'sqlcmd -S SRVX -Q \"SELECT Id FROM dbo.Ordini\"'"));
    }

    // --- controllo anti-fuga ---

    [Theory]
    [InlineData("EXEC xp_cmdshell 'sqlcmd -S srv_01 -PSegreta1'")]
    [InlineData("EXEC dbo.usp_001 @AppPassword = 'Segreta1'")]
    public void L_antifuga_vede_anche_le_password_attaccate_e_quelle_nelle_variabili(string testo)
    {
        var esito = ControlloAntiFuga.Verifica([testo], new RisultatoAnonimizzazione([new ScriptAnonimizzato(testo, [])]),
            new MappaCliente(), NuovoProfilo());

        Assert.True(esito.RichiedeConferma);
        Assert.DoesNotContain(esito.Fughe, f => f.Messaggio.Contains("Segreta1"));
    }

    // --- commenti nel SQL dinamico ---

    [Theory]
    [InlineData("EXEC('SELECT 1 /* l''ordine */ FROM dbo.Ordini')")]
    [InlineData("EXEC('SELECT 1 FROM dbo.Ordini -- l''ultima riga')")]
    [InlineData("EXEC('EXEC(''SELECT 1 FROM dbo.Ordini -- l''''ultima'')')")]
    [InlineData("EXEC('SELECT 1 -- nota\r\nFROM dbo.Ordini')")]
    public void I_commenti_dentro_il_sql_dinamico_tornano_identici(string sql)
    {
        var mappa = new MappaCliente();
        Assert.Equal(sql, RipristinaPerProva(Anon(sql, mappa), mappa));
    }

    [Fact]
    public void I_commenti_tolti_si_contano_solo_tra_quelli_del_testo_inviato()
    {
        var mappa = new MappaCliente();
        for (var i = 0; i < 5; i++) Anon($"-- vecchio {i}\nSELECT 1;", mappa);
        var inviato = Anon("-- uno\nSELECT 1;\n-- due\nSELECT 2;", mappa); // c006 e c007

        var esito = new Motore.Deanonimizzazione.DeAnonimizzatore(mappa).DeAnonimizza("/* c006 */\nSELECT 1;", inviato);

        Assert.Equal([7], esito.Commenti!.Persi);
        Assert.Contains("1 commento", Assert.Single(esito.Avvisi).Messaggio);
    }
}
