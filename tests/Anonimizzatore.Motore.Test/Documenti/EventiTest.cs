using System.Xml.Linq;
using Anonimizzatore.Motore.Anonimizzazione;
using Anonimizzatore.Motore.Controllo;
using Anonimizzatore.Motore.Deanonimizzazione;
using Anonimizzatore.Motore.Documenti;
using Anonimizzatore.Motore.Legenda;
using Anonimizzatore.Motore.Lettura;
using Anonimizzatore.Motore.Mappa;
using Anonimizzatore.Motore.Test.Anonimizzazione;

namespace Anonimizzatore.Motore.Test.Documenti;

/// <summary>Gli esempi sono risultati veri delle due query su un SQL Server 2019 di prova, con un database e dati INVENTATI.</summary>
public class EventiTest
{
    private static readonly string Eventi = Aiuti.LeggiEsempio(Path.Combine("eventi", "eventi-acme.xml"));
    private static readonly string Deadlock = Aiuti.LeggiEsempio(Path.Combine("eventi", "deadlock-acme.xml"));

    private static readonly string[] Veri =
    [
        "GestionaleAcme", "Acme", "acme_web", "vendite", "Clienti", "Ordini", "OrdiniAperti", "Fatture", "usp_CorreggiCliente", "usp_CorreggiOrdine",
        "usp_RiepilogoCliente", "usp_CaricaRighe", "PC-ACME-07", "Portale", "Impresa", "Borgo", "Inventato", "Sospeso", "Doppione", "Segreta", "finta.example",
    ];

    private static void NienteDiVero(string testo)
    {
        foreach (var vero in Veri) Assert.DoesNotMatch($@"(?i)(?<![\p{{L}}\d]){vero}(?![\p{{L}}\d])", testo);
    }

    private static string Uno(string xml, MappaCliente? mappa = null) => Aiuti.Anon(xml, mappa ?? new MappaCliente());

    private static string Evento(string campo, string valore, string altri = "") =>
        $"<event name=\"prova\" package=\"sqlserver\" timestamp=\"2026-12-24T10:00:00.000Z\">{altri}<data name=\"{campo}\"><value>{valore}</value></data></event>";

    private static string ValoreDi(string xml) => XDocument.Parse(xml).Descendants("value").Last().Value;

    // --- le query ---

    [Theory]
    [InlineData(ImportEventi.QueryEventi)]
    [InlineData(ImportEventi.QueryDeadlock)]
    public void LeQuerySonoValideEDiSolaLettura(string query)
    {
        var letto = LettoreScript.Leggi(query);
        Assert.True(letto.Valido, string.Join("; ", letto.Errori.Select(e => e.Message)));
        // Scrivono solo nella loro variabile tabella (direttamente o attraverso la CTE Classifica).
        Assert.DoesNotMatch(@"(?im)^\s*(?:DELETE|MERGE|CREATE|ALTER|DROP|EXEC|TRUNCATE)\b", query);
        Assert.All(query.Split('\n').Select(r => r.Trim()).Where(r => r.StartsWith("INSERT", StringComparison.Ordinal)), r => Assert.StartsWith("INSERT @Eventi", r));
        Assert.All(query.Split('\n').Select(r => r.Trim()).Where(r => r.StartsWith("UPDATE", StringComparison.Ordinal)), r => Assert.Matches("^UPDATE (?:@Eventi|Classifica)", r));
    }

    // --- riconoscimento ---

    [Theory]
    [InlineData("<EventiEstesi sessione=\"x\"/>", TipoDocumento.ExtendedEvents)]
    [InlineData("<Deadlock sessione=\"system_health\"/>", TipoDocumento.Deadlock)]
    [InlineData("<deadlock><victim-list/></deadlock>", TipoDocumento.Deadlock)]
    [InlineData("<deadlock-list><deadlock victim=\"process1\"/></deadlock-list>", TipoDocumento.Deadlock)]
    [InlineData("<event name=\"xml_deadlock_report\"/>", TipoDocumento.Deadlock)]
    [InlineData("<events><event name=\"xml_deadlock_report\"/><event name=\"rpc_completed\"/></events>", TipoDocumento.ExtendedEvents)]
    [InlineData("<RingBufferTarget truncated=\"0\"/>", TipoDocumento.ExtendedEvents)]
    [InlineData("<blocked-process-report monitorLoop=\"1\"/>", TipoDocumento.ExtendedEvents)]
    public void Riconosce(string testo, TipoDocumento atteso) => Assert.Equal(atteso, Riconoscitore.Riconosci(testo));

    // --- i due esempi ---

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void NonRestaNessunNomeENessunValore(bool deadlock)
    {
        var dati = deadlock ? Deadlock : Eventi;
        var mappa = new MappaCliente();
        var risultato = AnonimizzatoreScript.Anonimizza([dati], Aiuti.NuovoProfilo(), mappa);

        Assert.Equal(deadlock ? TipoDocumento.Deadlock : TipoDocumento.ExtendedEvents, risultato.Script[0].Tipo);
        NienteDiVero(TestoPerIA.Componi(risultato, mappa).Testo);
        Assert.DoesNotContain("<rimosso>", risultato.Script[0].Testo!.Replace("&lt;rimosso&gt;", "<rimosso>"));
        var esito = ControlloAntiFuga.Verifica([dati], risultato, mappa, Aiuti.NuovoProfilo());
        Assert.False(esito.RichiedeConferma, string.Join("\n", esito.Fughe.Select(f => f.Messaggio)));
        Assert.DoesNotContain(mappa.Voci, v => v.Originale.Contains("Segreta"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void StrutturaENumeriRestanoIdentici(bool deadlock)
    {
        var dati = deadlock ? Deadlock : Eventi;
        var prima = XDocument.Parse(dati).Descendants().ToList();
        var dopo = XDocument.Parse(Uno(dati)).Descendants().ToList();

        Assert.Equal(prima.Select(e => e.Name), dopo.Select(e => e.Name));
        for (var i = 0; i < prima.Count; i++)
        {
            foreach (var a in prima[i].Attributes().Where(a => a.Name.LocalName is "timestamp" or "waittime" or "spid" or "id" or "mode" or "lockMode" or "sqlhandle" or "waitresource"))
                Assert.Equal(a.Value, dopo[i].Attribute(a.Name)!.Value);
            if (prima[i].Name == "value" && decimal.TryParse(prima[i].Value, out _)) Assert.Equal(prima[i].Value, dopo[i].Value);
        }
    }

    [Fact]
    public void IlRiassuntoDeiDeadlockDiceChiTieneECheCosaAspetta()
    {
        var mappa = new MappaCliente();
        var testo = TestoPerIA.Componi(AnonimizzatoreScript.Anonimizza([Deadlock], Aiuti.NuovoProfilo(), mappa), mappa).Testo;
        var riassunto = testo[..testo.IndexOf("\n<Deadlock", StringComparison.Ordinal)];
        string N(Ruolo ruolo, string nome) => mappa.Trova(ruolo, nome)!;
        var (db, sch, ordini, clienti) = (N(Ruolo.Database, "GestionaleAcme"), N(Ruolo.Schema, "vendite"), N(Ruolo.Tabella, "Ordini"), N(Ruolo.Tabella, "Clienti"));

        Assert.Contains("-- Deadlock 2 (2026-12-24 13:14:45):", riassunto);
        Assert.Contains($"(VITTIMA), read committed (2), in {db}.{sch}.{N(Ruolo.Procedura, "usp_CorreggiOrdine")} riga 1: UPDATE {sch}.{clienti} SET", riassunto);
        Assert.Contains($"ha: X su keylock {db}.{sch}.{ordini} (PK_{ordini}); aspetta: X su keylock {db}.{sch}.{clienti} (PK_{clienti})", riassunto);
        Assert.All(riassunto.Split('\n').Where(r => !string.IsNullOrWhiteSpace(r)), r => Assert.StartsWith("--", r));
    }

    [Fact]
    public void IlRiassuntoDegliEventiRaggruppaLeQuery()
    {
        var mappa = new MappaCliente();
        var testo = TestoPerIA.Componi(AnonimizzatoreScript.Anonimizza([Eventi], Aiuti.NuovoProfilo(), mappa), mappa).Testo;
        var righe = testo[..testo.IndexOf("\n<EventiEstesi", StringComparison.Ordinal)].Split('\n');

        // La stessa query con parametri diversi, tre volte.
        Assert.Contains(righe, r => r.StartsWith("-- | rpc_completed", StringComparison.Ordinal) && r.Contains("| 3 |") && r.Contains("SELECT TOP (?) o.Id"));
        Assert.Contains(righe, r => r.Contains("ferma da") && r.Contains("ms su KEY:"));
        Assert.Contains(righe, r => r.Contains("| 208 | 16 |") && r.Contains("Invalid object name"));
        Assert.All(righe.Where(r => !string.IsNullOrWhiteSpace(r)), r => Assert.StartsWith("--", r));
    }

    [Fact]
    public void LoStessoValoreHaLoStessoNomeInUnoScriptEInUnEvento()
    {
        var mappa = new MappaCliente();
        var esiti = AnonimizzatoreScript.Anonimizza(["SELECT * FROM vendite.Clienti WHERE Citta = N'Borgo Finto'", Eventi], Aiuti.NuovoProfilo(), mappa).Script;
        var valore = mappa.Trova(Ruolo.Valore, "Borgo Finto")!;
        Assert.Contains($"N'{valore}'", esiti[0].Testo);
        Assert.Contains($"@Citta=N'{valore}'", esiti[1].Testo);
        Assert.Contains(mappa.Trova(Ruolo.Tabella, "Clienti")!, esiti[1].Testo);
    }

    [Fact]
    public void LaRispostaDellIaTornaConINomiVeri()
    {
        var mappa = new MappaCliente();
        Uno(Deadlock, mappa);
        var risposta = $"In {mappa.Trova(Ruolo.Procedura, "usp_CorreggiOrdine")} aggiorna prima {mappa.Trova(Ruolo.Tabella, "Clienti")}, poi {mappa.Trova(Ruolo.Tabella, "Ordini")}.";
        Assert.Equal("In usp_CorreggiOrdine aggiorna prima Clienti, poi Ordini.", new DeAnonimizzatore(mappa).DeAnonimizza(risposta).Testo);
    }

    // --- campo per campo ---

    [Theory]
    [InlineData("client_app_name", "Microsoft SQL Server Management Studio - Query", "Microsoft SQL Server Management Studio - Query")]
    [InlineData("client_app_name", "Zq Portale", "val_001")]
    [InlineData("client_hostname", @"ZQSRV\ZQIST", @"srv_01\srv_02")]
    [InlineData("server_principal_name", @"ZQDOM\zqmario", @"dom_01\usr_001")]
    [InlineData("username", "sa", "sa")]
    [InlineData("nt_username", @"NT AUTHORITY\SYSTEM", @"NT AUTHORITY\SYSTEM")]
    [InlineData("database_name", "master", "master")]
    [InlineData("object_name", "usp Zq-Carica", "usp_001")]
    [InlineData("object_name", "sp_executesql", "sp_executesql")]
    [InlineData("wait_resource", "KEY: 5:72057594047234048 (8194443284a0)", "KEY: 5:72057594047234048 (8194443284a0)")]
    [InlineData("wait_resource", "APPLICATION: 5:0:[Zq lock]:(8c2a1f3e)", "APPLICATION: 5:0:[val_001]:(8c2a1f3e)")]
    [InlineData("wait_resource", "zq qualcosa", "<rimosso>")]
    [InlineData("statement", "*password------------", "*password------------")]
    [InlineData("statement", "exec sp_execute 1,@E='Zq Rossi'", "exec sp_execute 1,@E='val_001'")]
    [InlineData("statement", "exec zq.zqCambia @Password=N'Zq1!'", "exec sch_01.usp_001 @Password=N'<password>'")]
    [InlineData("campo_nuovo", "Zq Rossi", "<rimosso>")]
    [InlineData("campo_nuovo", "12345", "12345")]
    public void Campi(string campo, string valore, string atteso)
    {
        var mappa = new MappaCliente();
        var evento = Evento(campo, valore);
        var risultato = AnonimizzatoreScript.Anonimizza([evento], Aiuti.NuovoProfilo(), mappa);
        Assert.Equal(atteso, ValoreDi(risultato.Script[0].Testo!));
        Assert.False(ControlloAntiFuga.Verifica([evento], risultato, mappa, Aiuti.NuovoProfilo()).RichiedeConferma);
    }

    [Theory]
    [InlineData(208, "Invalid object name 'zq.zqFatture'.", "Invalid object name 'sch_01.tbl_001'.")]
    [InlineData(208, "Il nome di oggetto 'zq.zqFatture' non è valido.", "Il nome di oggetto 'sch_01.tbl_001' non è valido.")]
    [InlineData(245, "Conversion failed when converting the varchar value 'L'Aquila Zq' to data type int.", "Conversion failed when converting the varchar value 'val_001' to data type int.")]
    [InlineData(2627, "Violation of PRIMARY KEY constraint 'PK_zqT'. Cannot insert duplicate key in object 'dbo.zqT'. The duplicate key value is (Zq (D'Este), 3).",
        "Violation of PRIMARY KEY constraint 'PK_tbl_001'. Cannot insert duplicate key in object 'dbo.tbl_001'. The duplicate key value is (val_001).")]
    [InlineData(547, "The INSERT statement conflicted with the CHECK constraint \"CK_zq\". The conflict occurred in database \"zqDb\", table \"dbo.zqT\".", null)]
    [InlineData(18456, @"Login failed for user 'ZQDOM\zqmario'.", @"Login failed for user 'dom_01\usr_001'.")]
    [InlineData(208, "Nome «zq.zqFatture» non valido.", "val_001")] // apici che non conosciamo
    [InlineData(2628, "String or binary data would be truncated in table 'zqDb.dbo.zqT', column 'Note'. Truncated value: 'Zq d'Este'.",
        "String or binary data would be truncated in table 'db_01.dbo.tbl_001', column 'Note'. Truncated value: 'val_001'.")]
    [InlineData(50000, "Fido superato per Zq Rossi", "val_001")]
    [InlineData(99999, "Un errore di zqDb che non conosciamo", "val_001")]
    public void MessaggiDiErrore(int numero, string messaggio, string? atteso)
    {
        var mappa = new MappaCliente();
        var evento = Evento("message", new XText(messaggio).ToString(), $"<data name=\"error_number\"><value>{numero}</value></data>");
        var risultato = AnonimizzatoreScript.Anonimizza([evento], Aiuti.NuovoProfilo(), mappa);
        var nuovo = ValoreDi(risultato.Script[0].Testo!);
        if (atteso is not null) Assert.Equal(atteso, nuovo);
        if (numero != 547) Assert.DoesNotContain("zq", nuovo, StringComparison.OrdinalIgnoreCase);
        else Assert.Contains("table \"dbo.tbl_001\"", nuovo);
        Assert.False(ControlloAntiFuga.Verifica([evento], risultato, mappa, Aiuti.NuovoProfilo()).RichiedeConferma);
    }

    [Fact]
    public void NomiConSpaziTrattiniEPuntiNeiDeadlock()
    {
        var mappa = new MappaCliente();
        var testo = Uno("<deadlock><resource-list><keylock objectname=\"Zq-Web.zq vendite.Zq Righe.2026\" indexname=\"1\" mode=\"X\"/></resource-list></deadlock>", mappa);
        Assert.Contains("objectname=\"db_01.sch_01.tbl_001\" indexname=\"1\"", testo);
        Assert.Equal("Zq Righe.2026", mappa.TrovaOriginale("tbl_001")!.Originale);
    }

    [Fact]
    public void PiuEventiCopiatiInsiemeSiLeggono()
    {
        var testo = Uno(Evento("statement", "SELECT 1 FROM zqA") + "\n" + Evento("statement", "SELECT 2 FROM zqB"));
        Assert.Contains("tbl_001", testo);
        Assert.Contains("tbl_002", testo);
    }

    [Fact]
    public void GliIndirizziInterniDiSqlServerSiTolgono()
    {
        var testo = Uno("<deadlock><process-list><process id=\"process1a\"><stackFrames><frame id=\"00\" pdb=\"SqlDK.pdb\"/></stackFrames></process></process-list></deadlock>");
        Assert.DoesNotContain("stackFrames", testo);
    }

    [Theory]
    [InlineData("<EventiEstesi eventi_trovati=\"0\"/>", "@Ore")]
    [InlineData("<Deadlock eventi_trovati=\"0\"/>", "@Giorni")]
    [InlineData("<EventiEstesi eventi_trovati=\"3\" eventi_illeggibili=\"3\"/>", "come XML: 3")]
    public void DiceCheCosaManca(string dati, string atteso)
    {
        var mappa = new MappaCliente();
        var risultato = AnonimizzatoreScript.Anonimizza([dati], Aiuti.NuovoProfilo(), mappa);
        Assert.Contains(risultato.Script[0].Avvisi, a => a.Messaggio.Contains(atteso));
        Assert.NotEmpty(TestoPerIA.Componi(risultato, mappa).Testo);
    }

    // --- controllo finale ---

    [Theory]
    [InlineData("Invalid object name 'sch_01.", "Oggetto Sfuggito non valido '")]
    [InlineData("<value>SQLCMD</value>", "<value>Zeta Impianti</value>")]
    [InlineData("<value>OK</value>", "<value>testo sfuggito</value>")]
    [InlineData("waitresource=\"KEY: ", "waitresource=\"Zeta ")]
    public void IlControlloTrovaCioCheSfugge(string giusto, string sbagliato)
    {
        var mappa = new MappaCliente();
        var testo = Uno(Eventi, mappa).Replace("<text>OK</text>", "<value>OK</value>");
        Assert.Contains(giusto, testo);
        var risultato = new RisultatoAnonimizzazione([new ScriptAnonimizzato(testo.Replace(giusto, sbagliato), []) { Tipo = TipoDocumento.ExtendedEvents }]);
        Assert.Contains(ControlloAntiFuga.Verifica([Eventi], risultato, mappa, Aiuti.NuovoProfilo()).Fughe, f => f.Gravita == GravitaFuga.Bloccante);
    }

    // --- raggruppamento ---

    [Theory]
    [InlineData("SELECT * FROM zqT WHERE Id = 5 AND n = N'x''y'", "SELECT * FROM tbl_001 WHERE Id = ? AND n = ?")]
    [InlineData("exec sp_executesql N'SELECT 1 FROM zqT WHERE a=@a',N'@a int',@a=5", "SELECT ? FROM tbl_001 WHERE a=@a")]
    [InlineData("declare @p1 int\nset @p1=1\nexec sp_prepexec @p1 output,N'@a int',N'SELECT a FROM zqT WHERE a=@a',@a=5", "SELECT a FROM tbl_001 WHERE a=@a")]
    [InlineData("exec zq.zqCarica @Id=5,@Nome=N'Zq Rossi'", "exec sch_01.usp_001")]
    [InlineData("EXEC [zq].[zqCarica] 5;", "exec [sch_01].[usp_001]")]
    [InlineData("*password-----", "testo nascosto da SQL Server")]
    public void LeQuerySiRaggruppanoAMenoDeiValori(string testo, string atteso)
    {
        var mappa = new MappaCliente();
        var evento = Evento("statement", testo).Replace("\"prova\"", "\"rpc_completed\"");
        var riassunto = TestoPerIA.Componi(AnonimizzatoreScript.Anonimizza([evento], Aiuti.NuovoProfilo(), mappa), mappa).Testo;
        Assert.Contains(riassunto.Split('\n'), r => r.StartsWith("-- | rpc_completed", StringComparison.Ordinal) && r.TrimEnd().EndsWith($"| {atteso} |", StringComparison.Ordinal));
    }
}
