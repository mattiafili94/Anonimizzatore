using Anonimizzatore.Motore.Lettura;
using Anonimizzatore.Motore.Mappa;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Anonimizzatore.Motore.Classificazione;

/// <summary>
/// Modalità di riserva, per uno script con errori di sintassi (o scritto con una sintassi che il parser non conosce):
/// niente albero, si guardano solo i token. Si riconoscono:
/// <list type="bullet">
/// <item>i nomi che il contesto rivela: l'identificatore dopo <c>FROM</c>, <c>JOIN</c>, <c>INTO</c>, <c>UPDATE</c>, <c>TABLE</c>,
/// <c>VIEW</c>, <c>PROCEDURE</c>, <c>EXEC</c>, <c>FUNCTION</c>, <c>TRIGGER</c>, <c>SCHEMA</c>, <c>DATABASE</c>, <c>USE</c>
/// (con schema, database e server davanti);</item>
/// <item>i nomi già in mappa (da altri script o da sessioni precedenti), ovunque compaiano;</item>
/// <item>le parole della blacklist (come colonne o variabili);</item>
/// <item>le password e i SID (<c>PASSWORD = '...'</c>, <c>SID = 0x...</c>, <c>SECRET</c>, <c>@pwd = '...'</c>);</item>
/// <item>gli argomenti delle procedure di sistema (<c>sp_addlogin 'mario', '...'</c>) e le variabili con un nome parlante
/// (<c>@DBName = 'Vendite'</c>), come negli script validi.</item>
/// </list>
/// Il resto (colonne mai viste, alias...) resta in chiaro: per questo il risultato porta sempre un avviso.
/// Il risultato è nello stesso formato della classificazione normale, quindi segue le stesse regole di decisione.
/// </summary>
public static class ModalitaRiserva
{
    private static readonly Dictionary<TSqlTokenType, Ruolo> Contesti = new()
    {
        [TSqlTokenType.From] = Ruolo.Tabella,
        [TSqlTokenType.Join] = Ruolo.Tabella,
        [TSqlTokenType.Into] = Ruolo.Tabella,
        [TSqlTokenType.Update] = Ruolo.Tabella,
        [TSqlTokenType.Table] = Ruolo.Tabella,
        [TSqlTokenType.References] = Ruolo.Tabella,
        [TSqlTokenType.Merge] = Ruolo.Tabella,
        [TSqlTokenType.View] = Ruolo.Vista,
        [TSqlTokenType.Procedure] = Ruolo.Procedura,
        [TSqlTokenType.Proc] = Ruolo.Procedura,
        [TSqlTokenType.Exec] = Ruolo.Procedura,
        [TSqlTokenType.Execute] = Ruolo.Procedura,
        [TSqlTokenType.Function] = Ruolo.Funzione,
        [TSqlTokenType.Trigger] = Ruolo.Trigger,
        [TSqlTokenType.Schema] = Ruolo.Schema,
        [TSqlTokenType.Database] = Ruolo.Database,
        [TSqlTokenType.Use] = Ruolo.Database,
    };

    // Con quale ruolo si riconosce un nome già in mappa quando ne esiste più d'uno con lo stesso nome (database e schema
    // "Vendite"): prima gli oggetti, poi il resto.
    private static readonly Ruolo[] PrioritaRuoli =
    [
        Ruolo.Tabella, Ruolo.Vista, Ruolo.Procedura, Ruolo.Funzione, Ruolo.Trigger, Ruolo.Schema, Ruolo.Database,
        Ruolo.LinkedServer, Ruolo.Server, Ruolo.Job, Ruolo.GruppoDisponibilita, Ruolo.Oggetto, Ruolo.Colonna, Ruolo.Alias, Ruolo.Login, Ruolo.Utente, Ruolo.RuoloDb,
    ];

    public static RisultatoClassificazione Classifica(
        ScriptLetto letto, Conoscenza conoscenza, MappaCliente mappa, Func<string, bool> inBlacklist)
    {
        var token = letto.Token;
        var noti = NomiNoti(mappa);
        var nomi = new Dictionary<int, NomeTrovato>();
        var segreti = new Dictionary<int, Segreto>();

        // Indici dei token che contano (senza spazi e commenti).
        var sig = Enumerable.Range(0, token.Count).Where(i => !Ignorabile(token[i])).ToList();

        Classificatore.SegretiNeiToken(token, i => segreti[i] = new Segreto(i, TipoSegreto.Password));

        for (var k = 0; k < sig.Count; k++)
        {
            var idx = sig[k];
            var t = token[idx];

            // SID = 0x... (le password le ha già trovate SegretiNeiToken)
            if (k + 2 < sig.Count && token[sig[k + 1]].TokenType == TSqlTokenType.EqualsSign && token[sig[k + 2]].TokenType == TSqlTokenType.HexLiteral
                && t.Text.Equals("SID", StringComparison.OrdinalIgnoreCase))
                segreti[sig[k + 2]] = new Segreto(sig[k + 2], TipoSegreto.Sid);

            // @DBName = 'Vendite', DECLARE @pwd varchar(50) = '...': il nome della variabile dice che cosa contiene la stringa.
            if (EStringa(t) && k >= 2 && token[sig[k - 1]].TokenType == TSqlTokenType.EqualsSign && VariabilePrima(token, sig, k - 2) is { } variabile)
            {
                var contenuto = NomiParlanti.Da(variabile);
                if (contenuto == Contenuto.Password) segreti.TryAdd(idx, new Segreto(idx, TipoSegreto.Password));
                else if (NomiParlanti.Ruolo(contenuto) is { } ruolo) ConRuolo(t, idx, ruolo, nomi);
            }

            // CREATE CREDENTIAL x WITH IDENTITY = 'DOMINIO\utente'
            if (EStringa(t) && k >= 2 && token[sig[k - 1]].TokenType == TSqlTokenType.EqualsSign && Parola(token, sig, k - 2, "IDENTITY"))
                ConRuolo(t, idx, Ruolo.Login, nomi);

            if (t.TokenType == TSqlTokenType.Variable)
            {
                if (t.Text.StartsWith("@@", StringComparison.Ordinal)) continue;
                if (noti.TryGetValue(t.Text, out var voceVar) && voceVar.Ruolo is Ruolo.Variabile or Ruolo.Parametro)
                    nomi.TryAdd(idx, new NomeTrovato(idx, voceVar.Ruolo, t.Text, QuoteType.NotQuoted, false));
                else if (inBlacklist(t.Text))
                    nomi.TryAdd(idx, new NomeTrovato(idx, Ruolo.Variabile, t.Text, QuoteType.NotQuoted, false));
                continue;
            }

            // Server scritto come stringa: REPLICA ON N'SRVSQL02', ADD LISTENER N'LSNVendite'
            if (t.TokenType is TSqlTokenType.AsciiStringLiteral or TSqlTokenType.UnicodeStringLiteral
                && k > 0 && ServerDaStringa(token, sig, k))
            {
                var valore = NomeDaStringa(t.Text);
                if (valore.Length > 0 && !valore.Contains("$(", StringComparison.Ordinal))
                    nomi.TryAdd(idx, new NomeTrovato(idx, Ruolo.Server, valore, QuoteType.NotQuoted, false, DaStringa: true));
                continue;
            }

            if (!EParte(t)) continue;

            // Gruppo di disponibilità: AVAILABILITY GROUP nome, SET HADR AVAILABILITY GROUP = nome
            if (EGruppoDisponibilita(token, sig, k) && !EVariabileSqlcmd(t))
            {
                var nomeGruppo = NomeSql.Normalizza(t.Text);
                nomi.TryAdd(idx, new NomeTrovato(idx, Ruolo.GruppoDisponibilita, nomeGruppo, Apici(t.Text), false));
                continue;
            }

            // Un nome a più parti: a.b.c.d (una variabile SQLCMD $(Db) ne fa parte ma non è un nome da cambiare)
            var parti = new List<int> { idx };
            var j = k;
            while (j + 2 < sig.Count && token[sig[j + 1]].TokenType == TSqlTokenType.Dot && EParte(token[sig[j + 2]]))
            {
                j += 2;
                parti.Add(sig[j]);
            }

            var precedente = k > 0 ? token[sig[k - 1]].TokenType : TSqlTokenType.EndOfFile;
            // FROM DISK = '...', FROM WINDOWS, FROM URL = '...': parole chiave, non tabelle
            if (precedente == TSqlTokenType.From && parti.Count == 1 && ParoleDopoFrom.Contains(NomeSql.Normalizza(t.Text)))
            {
                k = j;
                continue;
            }

            // CREATE LOGIN x, FOR LOGIN x, CREATE CREDENTIAL x, CREATE CERTIFICATE x
            if (parti.Count == 1 && !EVariabileSqlcmd(t) && RuoloDaParola(token, sig, k - 1) is { } daParola)
            {
                var nome = NomeSql.Normalizza(t.Text);
                nomi.TryAdd(idx, new NomeTrovato(idx, daParola, nome, Apici(t.Text), Classificatore.DiSistema(daParola, nome)));
                continue;
            }

            // FROM string_split(...), JOIN openjson(...): senza schema davanti è sempre una funzione di SQL Server. FROM inserted: in un trigger.
            // ALTER DATABASE SCOPED CONFIGURATION, CREATE DATABASE AUDIT SPECIFICATION: parole chiave.
            if (parti.Count == 1 && (
                (precedente is TSqlTokenType.From or TSqlTokenType.Join && j + 1 < sig.Count && token[sig[j + 1]].TokenType == TSqlTokenType.LeftParenthesis)
                || t.Text.ToLowerInvariant() is "inserted" or "deleted"
                || (precedente == TSqlTokenType.Database && t.Text.ToUpperInvariant() is "SCOPED" or "AUDIT" or "ENCRYPTION")))
            {
                k = j;
                continue;
            }

            if (Contesti.TryGetValue(precedente, out var ruoloUltima))
            {
                ClassificaNomeDiOggetto(token, parti, ruoloUltima, conoscenza, nomi);
                if (ruoloUltima == Ruolo.Procedura && ProcedureSicurezza.Firma(NomeSql.Normalizza(token[parti[^1]].Text)) is { } firma)
                    Argomenti(token, sig, j + 1, firma, conoscenza, nomi, segreti);
            }
            else
                foreach (var p in parti) ClassificaNomeNoto(token[p], p, noti, inBlacklist, nomi);

            k = j;
        }

        return new RisultatoClassificazione([.. nomi.Values.OrderBy(n => n.IndiceToken)], [], [.. segreti.Values.OrderBy(s => s.IndiceToken)], []);
    }

    private static Ruolo? RuoloDaParola(IList<TSqlParserToken> token, IList<int> sig, int posizione) =>
        Parola(token, sig, posizione, "LOGIN") ? Ruolo.Login
        : Parola(token, sig, posizione, "CREDENTIAL") || Parola(token, sig, posizione, "CERTIFICATE") ? Ruolo.Oggetto
        : null;

    private static bool EStringa(TSqlParserToken t) =>
        t.TokenType is TSqlTokenType.AsciiStringLiteral or TSqlTokenType.UnicodeStringLiteral;

    /// <summary>La variabile a cui si assegna un valore: <c>@x =</c>, oppure <c>@x varchar(50) =</c> in una DECLARE.</summary>
    private static string? VariabilePrima(IList<TSqlParserToken> token, IList<int> sig, int posizione)
    {
        for (var p = posizione; p >= 0 && p > posizione - 9; p--)
        {
            var t = token[sig[p]];
            if (t.TokenType == TSqlTokenType.Variable) return t.Text;
            // Tra la variabile e il segno di uguale ci può essere solo un tipo: AS varchar(50), decimal(10, 2), sys.sysname
            if (t.TokenType is not (TSqlTokenType.Identifier or TSqlTokenType.QuotedIdentifier or TSqlTokenType.As or TSqlTokenType.Dot
                or TSqlTokenType.LeftParenthesis or TSqlTokenType.RightParenthesis or TSqlTokenType.Integer or TSqlTokenType.Comma)) return null;
        }
        return null;
    }

    private static void ConRuolo(TSqlParserToken t, int indice, Ruolo ruolo, Dictionary<int, NomeTrovato> nomi)
    {
        var valore = NomeDaStringa(t.Text);
        if (string.IsNullOrWhiteSpace(valore) || valore.Contains("$(", StringComparison.Ordinal) || !Classificatore.PuoEssereUnNome(valore)) return;
        nomi.TryAdd(indice, new NomeTrovato(indice, ruolo, valore, QuoteType.NotQuoted, Classificatore.DiSistema(ruolo, valore), DaStringa: true));
    }

    /// <summary>Gli argomenti di una procedura di sistema, per posizione o per nome, fino alla fine dell'istruzione.</summary>
    private static void Argomenti(
        IList<TSqlParserToken> token, IList<int> sig, int inizio, IReadOnlyList<(string Nome, ArgSicurezza? Tipo)> firma,
        Conoscenza conoscenza, Dictionary<int, NomeTrovato> nomi, Dictionary<int, Segreto> segreti)
    {
        var posizione = 0;
        for (var k = inizio; k < sig.Count; k++)
        {
            var t = token[sig[k]];
            if (t.TokenType == TSqlTokenType.Comma) { posizione++; continue; }
            if (!EStringa(t))
            {
                // Una virgola, un valore o "@nome =": qualunque altra cosa è l'istruzione dopo.
                if (t.TokenType is TSqlTokenType.Variable or TSqlTokenType.EqualsSign or TSqlTokenType.Integer or TSqlTokenType.HexLiteral
                    or TSqlTokenType.Null or TSqlTokenType.Minus or TSqlTokenType.Default) continue;
                return;
            }

            var conNome = token[sig[k - 1]].TokenType == TSqlTokenType.EqualsSign && token[sig[k - 2]].TokenType == TSqlTokenType.Variable;
            var tipo = conNome
                ? firma.FirstOrDefault(f => f.Nome.Equals(token[sig[k - 2]].Text, StringComparison.OrdinalIgnoreCase)).Tipo
                : posizione < firma.Count ? firma[posizione].Tipo : null;
            var nome = NomeDaStringa(t.Text);
            Ruolo? ruolo = tipo switch
            {
                ArgSicurezza.Login => Ruolo.Login,
                ArgSicurezza.Utente => Ruolo.Utente,
                ArgSicurezza.Ruolo => Ruolo.RuoloDb,
                ArgSicurezza.Principale => conoscenza.RuoloPrincipale(nome),
                ArgSicurezza.Database => Ruolo.Database,
                ArgSicurezza.ServerCollegato => Ruolo.LinkedServer,
                ArgSicurezza.Host => Ruolo.Server,
                ArgSicurezza.Job => Ruolo.Job,
                ArgSicurezza.Schema => Ruolo.Schema,
                ArgSicurezza.File => Ruolo.File,
                ArgSicurezza.Altro => Ruolo.Oggetto,
                // Un nome a più parti ('dbo.Ordini') qui non si divide: ci pensa il dizionario dei nomi noti.
                ArgSicurezza.Oggetto when !nome.Contains('.') => conoscenza.RuoloComeTabella(nome),
                ArgSicurezza.Procedura when !nome.Contains('.') => Ruolo.Procedura,
                _ => null,
            };
            if (tipo == ArgSicurezza.Password) segreti.TryAdd(sig[k], new Segreto(sig[k], TipoSegreto.Password));
            else if (ruolo is { } r) ConRuolo(t, sig[k], r, nomi);
        }
    }

    // Dopo FROM non sono nomi di tabella: RESTORE ... FROM DISK, CREATE LOGIN ... FROM WINDOWS, BACKUP ... FROM URL
    private static readonly HashSet<string> ParoleDopoFrom = new(NomeSql.Confronto)
    {
        "DISK", "TAPE", "URL", "VIRTUAL_DEVICE", "WINDOWS", "CERTIFICATE", "ASYMMETRIC", "EXTERNAL", "PROVIDER",
    };

    private static bool Parola(IList<TSqlParserToken> token, IList<int> sig, int posizione, string testo) =>
        posizione >= 0 && token[sig[posizione]].Text.Equals(testo, StringComparison.OrdinalIgnoreCase);

    // La stringa dopo REPLICA ON o dopo LISTENER è il nome di un server (o di un listener, che è un nome di rete).
    private static bool ServerDaStringa(IList<TSqlParserToken> token, IList<int> sig, int k) =>
        Parola(token, sig, k - 1, "LISTENER") || (Parola(token, sig, k - 1, "ON") && Parola(token, sig, k - 2, "REPLICA"));

    // AVAILABILITY GROUP nome  /  AVAILABILITY GROUP = nome
    private static bool EGruppoDisponibilita(IList<TSqlParserToken> token, IList<int> sig, int k)
    {
        var p = k - 1;
        if (p >= 0 && token[sig[p]].TokenType == TSqlTokenType.EqualsSign) p--;
        return p >= 1 && token[sig[p]].TokenType == TSqlTokenType.Group && Parola(token, sig, p - 1, "AVAILABILITY");
    }

    private static string NomeDaStringa(string testo)
    {
        var t = testo.StartsWith('N') || testo.StartsWith('n') ? testo[1..] : testo;
        return t.Length >= 2 && t[0] == '\'' && t[^1] == '\'' ? t[1..^1].Replace("''", "'") : t;
    }

    private static void ClassificaNomeDiOggetto(
        IList<TSqlParserToken> token, List<int> parti, Ruolo ruoloUltima, Conoscenza conoscenza, Dictionary<int, NomeTrovato> nomi)
    {
        // Da destra: l'ultima parte ha il ruolo del contesto, poi schema, database, server.
        var ruoli = ruoloUltima is Ruolo.Schema or Ruolo.Database
            ? new[] { ruoloUltima }
            : new[] { ruoloUltima, Ruolo.Schema, Ruolo.Database, Ruolo.LinkedServer };

        for (var i = 0; i < parti.Count && i < ruoli.Length; i++)
        {
            var indice = parti[^(i + 1)];
            if (EVariabileSqlcmd(token[indice])) continue;
            var nome = NomeSql.Normalizza(token[indice].Text);
            var ruolo = ruoli[i];
            if (i == 0)
            {
                if (nome.StartsWith('#')) ruolo = Ruolo.Temporanea;
                else if (ruolo == Ruolo.Tabella) ruolo = conoscenza.RuoloComeTabella(nome);
            }

            var schema = i == 0 && parti.Count >= 2 ? NomeSql.Normalizza(token[parti[^2]].Text) : null;
            var sistema = ruolo switch
            {
                Ruolo.Schema => ListeBase.SchemaPredefinito(nome),
                Ruolo.Database => ListeBase.DatabaseDiSistema(nome),
                _ => ListeBase.OggettoDiSistema(ruolo, nome, schema),
            };
            nomi.TryAdd(indice, new NomeTrovato(indice, ruolo, nome, Apici(token[indice].Text), sistema));
        }
    }

    private static void ClassificaNomeNoto(
        TSqlParserToken t, int indice, IReadOnlyDictionary<string, VoceMappa> noti, Func<string, bool> inBlacklist,
        Dictionary<int, NomeTrovato> nomi)
    {
        if (EVariabileSqlcmd(t)) return;
        var nome = NomeSql.Normalizza(t.Text);
        if (nome == t.Text && Classificatore.TipoDiSistema(nome)) return; // "date" senza parentesi quasi sempre è il tipo
        if (noti.TryGetValue(nome, out var voce))
            nomi.TryAdd(indice, new NomeTrovato(indice, voce.Ruolo, nome, Apici(t.Text), false));
        else if (inBlacklist(nome))
            nomi.TryAdd(indice, new NomeTrovato(indice, nome.StartsWith('#') ? Ruolo.Temporanea : Ruolo.Colonna, nome, Apici(t.Text), false));
    }

    private static Dictionary<string, VoceMappa> NomiNoti(MappaCliente mappa)
    {
        var noti = new Dictionary<string, VoceMappa>(NomeSql.Confronto);
        foreach (var ruolo in PrioritaRuoli)
            foreach (var voce in mappa.Voci.Where(v => v.Ruolo == ruolo)) noti.TryAdd(voce.Originale, voce);
        foreach (var voce in mappa.Voci.Where(v => v.Ruolo is Ruolo.Variabile or Ruolo.Parametro or Ruolo.Temporanea)) noti.TryAdd(voce.Originale, voce);
        return noti;
    }

    private static bool Ignorabile(TSqlParserToken t) =>
        t.TokenType is TSqlTokenType.WhiteSpace or TSqlTokenType.SingleLineComment or TSqlTokenType.MultilineComment
            or TSqlTokenType.EndOfFile;

    // Una parte di un nome: un identificatore, anche tra parentesi, o una variabile SQLCMD ($(DbName)).
    private static bool EParte(TSqlParserToken t) =>
        t.TokenType is TSqlTokenType.Identifier or TSqlTokenType.QuotedIdentifier or TSqlTokenType.SqlCommandIdentifier;

    // I nomi con una variabile SQLCMD non sono nomi: il valore vero sta nella riga :setvar.
    private static bool EVariabileSqlcmd(TSqlParserToken t) =>
        t.TokenType == TSqlTokenType.SqlCommandIdentifier || t.Text.Contains("$(", StringComparison.Ordinal);

    private static QuoteType Apici(string testo) =>
        testo.StartsWith('[') ? QuoteType.SquareBracket : testo.StartsWith('"') ? QuoteType.DoubleQuote : QuoteType.NotQuoted;
}
