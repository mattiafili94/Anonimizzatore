using System.Xml.Linq;
using Anonimizzatore.Motore.Anonimizzazione;
using Anonimizzatore.Motore.Controllo;
using Anonimizzatore.Motore.Documenti;
using Anonimizzatore.Motore.Legenda;
using Anonimizzatore.Motore.Mappa;
using Anonimizzatore.Motore.Profili;
using Anonimizzatore.Motore.Test.Anonimizzazione;

namespace Anonimizzatore.Motore.Test.Documenti;

public class PianoEsecuzioneTest
{
    private static readonly string Piano = Aiuti.LeggiEsempio(Path.Combine("piani", "ordini-acme.sqlplan"));

    /// <summary>Un piano minimo attorno a un pezzo di XML inventato.</summary>
    private static string Avvolgi(string istruzioni) =>
        "<ShowPlanXML xmlns=\"http://schemas.microsoft.com/sqlserver/2004/07/showplan\" Version=\"1.5\" Build=\"15.0.1\"><BatchSequence><Batch><Statements>" +
        istruzioni + "</Statements></Batch></BatchSequence></ShowPlanXML>";

    private static string Query(string sql) => Avvolgi($"<StmtSimple StatementText=\"{System.Security.SecurityElement.Escape(sql)}\" StatementType=\"SELECT\" />");

    private static string TestoQuery(string xml) =>
        XDocument.Parse(xml).Descendants().Single(e => e.Name.LocalName == "StmtSimple").Attribute("StatementText")!.Value;

    private static IEnumerable<(string Nome, string Valore)> Attributi(string xml) =>
        XDocument.Parse(xml).Descendants().Attributes().Select(a => (a.Name.LocalName, a.Value));

    [Theory]
    [InlineData("GestionaleAcme")]
    [InlineData("vendite")]
    [InlineData("Ordini")]
    [InlineData("Clienti")]
    [InlineData("Fatture")]
    [InlineData("RigheOrdine")]
    [InlineData("Zeta")]
    [InlineData("Omega")]
    [InlineData("Borgo")]
    [InlineData("insoluto")]
    [InlineData("Delta")]
    [InlineData("fn_CalcolaSconto")]
    [InlineData("Segreta")]
    [InlineData("A3F2")]
    public void NelPianoNonRestaNessunNomeONessunValore(string originale)
    {
        var testo = Aiuti.Anon(Piano);
        Assert.DoesNotMatch($@"(?i)(?<![\p{{L}}\d]){originale}(?![\p{{L}}\d])", testo);
    }

    [Fact]
    public void StrutturaNumeriEOperatoriRestanoIdentici()
    {
        var prima = XDocument.Parse(Piano).Descendants().ToList();
        var dopo = XDocument.Parse(Aiuti.Anon(Piano)).Descendants().ToList();

        Assert.Equal(prima.Select(e => e.Name), dopo.Select(e => e.Name));
        string[] cambiano = ["StatementText", "CampoFuturo", "Database", "Schema", "Table", "Index", "Statistics", "Expression", "ScalarString",
            "FunctionName", "ConstValue", "ParameterCompiledValue", "ParameterRuntimeValue"];
        for (var i = 0; i < prima.Count; i++)
            Assert.Equal(
                prima[i].Attributes().Where(a => !cambiano.Contains(a.Name.LocalName)).Select(a => a.ToString()),
                dopo[i].Attributes().Where(a => !cambiano.Contains(a.Name.LocalName)).Select(a => a.ToString()));
    }

    [Fact]
    public void ValoriDateENumeri()
    {
        var mappa = new MappaCliente();
        var testo = Aiuti.Anon(Piano, mappa);
        var attributi = Attributi(testo).ToList();

        var borgo = mappa.Trova(Ruolo.Valore, "Borgo Finto");
        Assert.NotNull(borgo);
        Assert.Contains($"N'{borgo}'", TestoDi(attributi, "StatementText"));
        Assert.Contains(("ConstValue", $"N'{borgo}'"), attributi);
        Assert.Contains($"N'%{mappa.Trova(Ruolo.Valore, "insoluto")}%'", TestoDi(attributi, "ScalarString"));
        Assert.Contains("o.Stato = 'S'", TestoDi(attributi, "StatementText"));
        Assert.Contains("'20260101'", TestoDi(attributi, "StatementText"));
        Assert.Contains(("ParameterCompiledValue", "'2026-01-01'"), attributi);
        Assert.Contains(("ParameterCompiledValue", "(1250.50)"), attributi);
        // Compilato con un valore, eseguito con un altro: la differenza si deve vedere.
        Assert.NotEqual(mappa.Trova(Ruolo.Valore, "Zeta Impianti Srl"), mappa.Trova(Ruolo.Valore, "Omega Trasporti Spa"));

        static string TestoDi(List<(string Nome, string Valore)> a, string nome) => string.Join("\n", a.Where(x => x.Nome == nome).Select(x => x.Valore));
    }

    [Fact]
    public void LaPasswordNonEntraNellaMappa()
    {
        var mappa = new MappaCliente();
        var testo = Aiuti.Anon(Piano, mappa);

        Assert.Contains(("ParameterCompiledValue", "'<password>'"), Attributi(testo));
        Assert.DoesNotContain(mappa.Voci, v => v.Originale.Contains("Segreta"));
    }

    [Fact]
    public void ScriptEPianoUsanoGliStessiNomi()
    {
        const string script = """
            CREATE VIEW vendite.Clienti AS SELECT Id FROM vendite.Anagrafica;
            GO
            SELECT * FROM GestionaleAcme.vendite.Ordini WHERE Citta = N'Borgo Finto' AND Altro = N'testo comune';
            """;
        var mappa = new MappaCliente();
        var esiti = AnonimizzatoreScript.Anonimizza([script, Piano], Aiuti.NuovoProfilo(), mappa).Script;

        Assert.Equal([TipoDocumento.Sql, TipoDocumento.PianoEsecuzione], esiti.Select(e => e.Tipo));
        var vista = mappa.Trova(Ruolo.Vista, "Clienti");
        Assert.NotNull(vista); // lo dice lo script, e il piano gli crede
        Assert.Null(mappa.Trova(Ruolo.Tabella, "Clienti"));
        Assert.Contains($"Table=\"[{vista}]\"", esiti[1].Testo);
        Assert.Contains($"[{mappa.Trova(Ruolo.Tabella, "Ordini")}]", esiti[1].Testo);
        Assert.Contains($"{mappa.Trova(Ruolo.Tabella, "Ordini")} WHERE Citta = N'{mappa.Trova(Ruolo.Valore, "Borgo Finto")}'", esiti[0].Testo);
        Assert.Contains("N'testo comune'", esiti[0].Testo); // negli script un valore mai visto resta com'è
    }

    [Fact]
    public void UnaMappaGiaPienaDaiStessiNomiAlPiano()
    {
        var mappa = new MappaCliente();
        Aiuti.Anon("SELECT 1 FROM vendite.Fornitori; SELECT 1 FROM vendite.Ordini;", mappa);
        var ordini = mappa.Trova(Ruolo.Tabella, "Ordini");

        Assert.Contains($"Table=\"[{ordini}]\"", Aiuti.Anon(Piano, mappa));
    }

    [Fact]
    public void RianonimizzareNonCambiaNiente()
    {
        var mappa = new MappaCliente();
        var primo = Aiuti.Anon(Piano, mappa);
        var voci = mappa.Voci.Count;

        Assert.Equal(primo, Aiuti.Anon(Piano, mappa));
        Assert.Equal(voci, mappa.Voci.Count);
    }

    [Fact]
    public void LaRispostaDellIaTornaConINomiVeri()
    {
        var mappa = new MappaCliente();
        Aiuti.Anon(Piano, mappa);
        string N(Ruolo r, string o) => mappa.Trova(r, o)!;

        var risposta = $"""
            Lo scan su `{N(Ruolo.Tabella, "Ordini")}` pesa l'86%. Il parametro è stato compilato con {N(Ruolo.Valore, "Zeta Impianti Srl")}.
            CREATE INDEX IX_Nuovo ON {N(Ruolo.Schema, "vendite")}.{N(Ruolo.Tabella, "Clienti")} (Citta) WHERE Citta = N'{N(Ruolo.Valore, "Borgo Finto")}';
            """;
        Assert.Equal("""
            Lo scan su `Ordini` pesa l'86%. Il parametro è stato compilato con Zeta Impianti Srl.
            CREATE INDEX IX_Nuovo ON vendite.Clienti (Citta) WHERE Citta = N'Borgo Finto';
            """, Aiuti.RipristinaPerProva(risposta, mappa));
    }

    [Fact]
    public void AvvisaDeiCampiToltiEDellaQueryTagliata()
    {
        var esito = AnonimizzatoreScript.Anonimizza([Piano], Aiuti.NuovoProfilo(), new MappaCliente()).Script[0];

        Assert.Contains(esito.Avvisi, a => a.Messaggio.Contains("CampoFuturo"));
        Assert.Contains(esito.Avvisi, a => a.Messaggio.Contains("tagliato"));
        Assert.Contains("CampoFuturo=\"&lt;rimosso&gt;\"", esito.Testo);
        Assert.DoesNotContain(esito.Avvisi, a => a.Messaggio.Contains("Errore di sintassi"));
    }

    [Theory]
    [InlineData("SELECT 1 FROM zq.Tab WHERE a = N'Zq vero'")]
    [InlineData("IF EXISTS (SELECT 1 FROM zq.Tab WHERE a = 'Zq vero')")]
    [InlineData("BEGIN\r\nSELECT 1 FROM zq.Tab WHERE a = 'Zq vero'\r\n")]
    [InlineData("END\r\nSELECT 1 FROM zq.Tab WHERE a = 'Zq vero'\r\n")]
    [InlineData("END;\r\nEND;\r\nSELECT 1 FROM zq.Tab WHERE a = 'Zq vero'\r\n")]
    [InlineData("EXEC zq.Calcola @nome = N'Zq vero', @giorno = '20260101'")]
    [InlineData("SELECT 1 FROM zq.Tab WHERE a = N'Zq ve")]
    [InlineData("SELECT 1 FROM zq.Tab WHERE a = N'Zq ''vero'' x' AND a IN (SELECT a FROM [Zq")]
    [InlineData("EXEC('SELECT 1 FROM zq.Tab WHERE a = ''Zq vero''')")]
    [InlineData("SELECT 1 FROM zq.Tab -- zq commento")]
    [InlineData("SELECT 1 FROM zq.Tab /* zq comm")]
    public void ItaPezziDiQuery(string sql)
    {
        var testo = TestoQuery(Aiuti.Anon(Query(sql)));
        Assert.DoesNotContain("zq", testo, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("RETURN", testo); // ciò che si aggiunge per leggere un pezzo non deve restare
    }

    [Fact]
    public void LaBlacklistValeAncheNelPiano()
    {
        var piano = Avvolgi("<StmtSimple StatementText=\"SELECT CodiceZeta FROM dbo.Log\" StatementType=\"SELECT\"><QueryPlan><RelOp><OutputList>" +
                            "<ColumnReference Database=\"[Prova]\" Schema=\"[dbo]\" Table=\"[Log]\" Column=\"CodiceZeta\" /></OutputList></RelOp></QueryPlan></StmtSimple>");
        Assert.DoesNotContain("Zeta", Aiuti.Anon(piano, profilo: Aiuti.NuovoProfilo("Zeta")));
    }

    [Fact]
    public void GliAltriXmlNonSiRestituiscono()
    {
        string[] testi =
        [
            "<deadlock><process-list><process id=\"p1\" loginname=\"zq\" /></process-list></deadlock>",
            "<event name=\"rpc_completed\"><data name=\"statement\"><value>exec zq</value></data></event>",
            "<ordini><ordine cliente=\"zq\" /></ordini>",
            Piano[..(Piano.Length / 2)],
        ];
        var esiti = AnonimizzatoreScript.Anonimizza(testi, Aiuti.NuovoProfilo(), new MappaCliente()).Script;

        Assert.All(esiti, e => Assert.Null(e.Testo));
        Assert.All(esiti, e => Assert.NotEmpty(e.Avvisi));
        Assert.Equal([TipoDocumento.Deadlock, TipoDocumento.ExtendedEvents, TipoDocumento.XmlSconosciuto, TipoDocumento.PianoEsecuzione], esiti.Select(e => e.Tipo));
        Assert.Contains("tagliato", esiti[3].Avvisi[0].Messaggio);
    }

    [Fact]
    public void UnDtdNonSiLegge()
    {
        var esito = AnonimizzatoreScript.Anonimizza(["<!DOCTYPE x [<!ENTITY a SYSTEM \"file:///etc/passwd\">]><ShowPlanXML>&a;</ShowPlanXML>"],
            Aiuti.NuovoProfilo(), new MappaCliente()).Script[0];
        Assert.Null(esito.Testo);
    }

    // --- controllo finale ---

    private static EsitoControllo Controlla(string testo, MappaCliente mappa, TipoDocumento tipo = TipoDocumento.PianoEsecuzione) =>
        ControlloAntiFuga.Verifica([Piano], new RisultatoAnonimizzazione([new ScriptAnonimizzato(testo, []) { Tipo = tipo }]), mappa, Aiuti.NuovoProfilo());

    [Fact]
    public void IlControlloApprovaIlPianoAnonimizzato()
    {
        var mappa = new MappaCliente();
        var esito = Controlla(Aiuti.Anon(Piano, mappa), mappa);
        Assert.False(esito.RichiedeConferma, string.Join("\n", esito.Fughe.Select(f => f.Messaggio)));
    }

    [Theory]
    [InlineData("Table=\"[{T:Ordini}]\"", "Table=\"[Ordini]\"")]
    [InlineData("Database=\"[{D:GestionaleAcme}]\"", "Database=\"[GestionaleAcme]\"")]
    [InlineData("N'{V:Borgo Finto}'", "N'Paese Sfuggito'")]
    [InlineData("&lt;rimosso&gt;", "Zeta Impianti")]
    [InlineData("<NestedLoops", "<NestedLoops Extra=\"nome sfuggito\"")]
    [InlineData("</NestedLoops>", "testo sfuggito</NestedLoops>")]
    [InlineData("</NestedLoops>", "")]
    public void IlControlloTrovaCioCheSfugge(string giusto, string sbagliato)
    {
        var mappa = new MappaCliente();
        var testo = Aiuti.Anon(Piano, mappa);
        giusto = giusto.Replace("{T:Ordini}", mappa.Trova(Ruolo.Tabella, "Ordini")).Replace("{D:GestionaleAcme}", mappa.Trova(Ruolo.Database, "GestionaleAcme"))
            .Replace("{V:Borgo Finto}", mappa.Trova(Ruolo.Valore, "Borgo Finto"));
        Assert.Contains(giusto, testo);

        Assert.True(Controlla(testo.Replace(giusto, sbagliato), mappa).RichiedeConferma);
    }

    [Theory]
    [InlineData("Piano di ieri:\n")]
    [InlineData("SELECT 1 OPTION (USE PLAN N'")]
    public void UnPezzoDiPianoInUnoScriptBloccaLaCopia(string davanti)
    {
        var mappa = new MappaCliente();
        var testo = davanti + Piano;
        var risultato = AnonimizzatoreScript.Anonimizza([testo], Aiuti.NuovoProfilo(), mappa);
        var esito = ControlloAntiFuga.Verifica([testo], risultato, mappa, Aiuti.NuovoProfilo());
        Assert.Contains(esito.Fughe, f => f.Tipo == TipoFuga.DocumentoNonLetto && f.Gravita == GravitaFuga.Bloccante);
    }

    [Fact]
    public void IlTestoPerLIaDiceCheEUnPiano()
    {
        var mappa = new MappaCliente();
        var testo = TestoPerIA.Componi(AnonimizzatoreScript.Anonimizza([Piano], Aiuti.NuovoProfilo(), mappa), mappa).Testo;
        Assert.Contains("-- Piano di esecuzione", testo);
        Assert.Contains("val_001", testo[..testo.IndexOf("<ShowPlanXML", StringComparison.Ordinal)]);
    }
}
