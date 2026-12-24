using Anonimizzatore.Motore.Mappa;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Anonimizzatore.Motore.Classificazione;

// Nomi scritti dentro una stringa: OBJECT_ID('dbo.Ordini'), sp_rename 'dbo.Ordini', sys.databases.name = 'Vendite'.
// La stringa da sola non dice che cosa contiene: lo dice la funzione, la procedura o la colonna con cui è usata.
public sealed partial class Classificatore
{
    // --- funzioni predefinite ---

    private static readonly HashSet<string> FunzioniDatabase = new(NomeSql.Confronto)
        { "DB_ID", "HAS_DBACCESS", "DATABASEPROPERTYEX", "DATABASEPROPERTY" };

    private static readonly HashSet<string> FunzioniOggetto = new(NomeSql.Confronto)
        { "OBJECT_ID", "COL_LENGTH", "IDENT_CURRENT", "IDENT_SEED", "IDENT_INCR" };

    private static readonly HashSet<string> FunzioniLogin = new(NomeSql.Confronto)
        { "SUSER_ID", "SUSER_SID" };

    private static readonly HashSet<string> FunzioniUtenteORuolo = new(NomeSql.Confronto)
        { "USER_ID", "DATABASE_PRINCIPAL_ID" };

    private static readonly HashSet<string> FunzioniMembro = new(NomeSql.Confronto)
        { "IS_MEMBER", "IS_ROLEMEMBER", "IS_SRVROLEMEMBER" };

    // Il primo argomento è una password o una passphrase scritta in chiaro.
    private static readonly HashSet<string> FunzioniPassword = new(NomeSql.Confronto)
        { "PWDCOMPARE", "PWDENCRYPT", "ENCRYPTBYPASSPHRASE", "DECRYPTBYPASSPHRASE" };

    private void ArgomentiFunzione(FunctionCall chiamata)
    {
        if (chiamata.CallTarget is not null || chiamata.FunctionName?.Value is not { } funzione) return;
        var argomenti = chiamata.Parameters;
        if (argomenti.Count == 0 || argomenti[0] is not StringLiteral primo) return;

        if (funzione.Equals("QUOTENAME", StringComparison.OrdinalIgnoreCase)) OggettoInStringa(primo, null);
        else if (FunzioniPassword.Contains(funzione)) NascondiSegreto(primo, TipoSegreto.Password);
        else if (FunzioniDatabase.Contains(funzione)) StringaConRuolo(primo, Ruolo.Database);
        else if (FunzioniOggetto.Contains(funzione))
            OggettoInStringa(primo, argomenti.Count > 1 && argomenti[1] is StringLiteral tipo
                && funzione.Equals("OBJECT_ID", StringComparison.OrdinalIgnoreCase) ? RuoloDaTipo(tipo.Value) : null);
        else if (FunzioniLogin.Contains(funzione)) StringaConRuolo(primo, Ruolo.Login);
        else if (FunzioniUtenteORuolo.Contains(funzione)) PrincipaleInStringa(primo);
        else if (FunzioniMembro.Contains(funzione))
        {
            StringaConRuolo(primo, Ruolo.RuoloDb);
            if (argomenti.Count > 1 && argomenti[1] is StringLiteral membro)
                if (funzione.Equals("IS_SRVROLEMEMBER", StringComparison.OrdinalIgnoreCase)) StringaConRuolo(membro, Ruolo.Login);
                else PrincipaleInStringa(membro);
        }
        else if (funzione.Equals("SCHEMA_ID", StringComparison.OrdinalIgnoreCase)) StringaConRuolo(primo, Ruolo.Schema);
        else if (funzione.Equals("TYPE_ID", StringComparison.OrdinalIgnoreCase)) OggettoInStringa(primo, Ruolo.Oggetto);
        else if (funzione.Equals("FILE_ID", StringComparison.OrdinalIgnoreCase)
                 || funzione.Equals("FILE_IDEX", StringComparison.OrdinalIgnoreCase)) StringaConRuolo(primo, Ruolo.File);
        else if (funzione.Equals("FILEGROUP_ID", StringComparison.OrdinalIgnoreCase)) StringaConRuolo(primo, Ruolo.Oggetto);
        else if (funzione.Equals("HAS_PERMS_BY_NAME", StringComparison.OrdinalIgnoreCase)
                 && argomenti.Count > 1 && argomenti[1] is StringLiteral classe)
            switch (classe.Value.ToUpperInvariant())
            {
                case "OBJECT": OggettoInStringa(primo, null); break;
                case "DATABASE": StringaConRuolo(primo, Ruolo.Database); break;
                case "SCHEMA": StringaConRuolo(primo, Ruolo.Schema); break;
            }
    }

    private static readonly HashSet<string> ParolePassword = new(NomeSql.Confronto) { "PASSWORD", "OLD_PASSWORD", "MEDIAPASSWORD", "PWD", "SECRET" };

    /// <summary>
    /// <c>PASSWORD = '...'</c>, <c>SECRET = '...'</c>, <c>[Password] = N'...'</c> ovunque compaiano. Lo si guarda nei token e non nell'albero, così vale
    /// per ogni istruzione, anche rara (<c>OPEN MASTER KEY</c>, <c>BACKUP SERVICE MASTER KEY</c>, <c>COPY INTO</c>...).
    /// </summary>
    internal static void SegretiNeiToken(IList<TSqlParserToken> token, Action<int> trovato)
    {
        var eParola = false;   // l'ultimo token era una delle parole
        var eUguale = false;   // ... seguita da "="
        for (var i = 0; i < token.Count; i++)
        {
            var t = token[i];
            if (t.TokenType is TSqlTokenType.WhiteSpace or TSqlTokenType.SingleLineComment or TSqlTokenType.MultilineComment) continue;
            if (eUguale && (t.TokenType == TSqlTokenType.HexLiteral
                            || (t.TokenType is TSqlTokenType.AsciiStringLiteral or TSqlTokenType.UnicodeStringLiteral && t.Text.TrimStart('N', 'n').Length > 2)))
                trovato(i);
            eUguale = eParola && t.TokenType == TSqlTokenType.EqualsSign;
            eParola = t.TokenType is TSqlTokenType.Identifier or TSqlTokenType.QuotedIdentifier && ParolePassword.Contains(NomeSql.Normalizza(t.Text));
        }
    }

    /// <summary>Il secondo argomento di <c>OBJECT_ID</c> (<c>'U'</c>, <c>'P'</c>...): che tipo di oggetto è.</summary>
    private static Ruolo? RuoloDaTipo(string tipo) => tipo.Trim().ToUpperInvariant() switch
    {
        "U" => Ruolo.Tabella,
        "V" => Ruolo.Vista,
        "P" or "PC" => Ruolo.Procedura,
        "FN" or "IF" or "TF" or "FS" or "FT" => Ruolo.Funzione,
        "TR" or "TA" => Ruolo.Trigger,
        "SO" or "SQ" or "TT" => Ruolo.Oggetto,
        "PK" => Ruolo.PrimaryKey,
        "F" => Ruolo.ForeignKey,
        "D" => Ruolo.Default,
        "C" => Ruolo.Check,
        "UQ" => Ruolo.Unique,
        _ => null,
    };

    // --- stringhe con un ruolo ---

    /// <summary>Una stringa che è per intero un nome con il ruolo dato; decide da sé se è di sistema.</summary>
    private void StringaConRuolo(StringLiteral s, Ruolo ruolo) => Stringa(s, ruolo, DiSistema(ruolo, s.Value));

    internal static bool DiSistema(Ruolo ruolo, string nome) => ruolo switch
    {
        Ruolo.Database => ListeBase.DatabaseDiSistema(nome),
        Ruolo.Server or Ruolo.LinkedServer => ListeBase.ServerLocale(nome),
        Ruolo.Schema => ListeBase.SchemaPredefinito(nome),
        Ruolo.Login or Ruolo.Utente or Ruolo.RuoloDb => ListeBase.PrincipaleDiSistema(nome),
        Ruolo.Oggetto => OggettoPredefinito(nome),
        _ => ListeBase.OggettoDiSistema(ruolo, nome, null),
    };

    /// <summary>
    /// Una stringa che contiene un nome di oggetto, anche a più parti (<c>'Vendite.dbo.Ordini'</c>). Senza ruolo vale quello già noto
    /// di quel nome, altrimenti tabella.
    /// </summary>
    private void OggettoInStringa(StringLiteral s, Ruolo? ruolo) => NomeAPiuParti(s, ultimaDiTabella: null, ruolo);

    /// <param name="ultimaDiTabella">Se c'è, l'ultima parte è una colonna o un indice (<c>'dbo.Ordini.Data'</c>) e quella prima una tabella.</param>
    private void NomeAPiuParti(StringLiteral s, Ruolo? ultimaDiTabella, Ruolo? ruolo)
    {
        if (s.FirstTokenIndex < 0 || _trovati.ContainsKey(s.FirstTokenIndex) || NomeInStringa.Dividi(s.Value) is not { } testi) return;

        var nomi = testi.Select(t => NomeSql.Normalizza(t)).ToList();
        var oggetto = nomi.Count - (ultimaDiTabella is null ? 1 : 2);
        var schema = oggetto >= 1 ? nomi[oggetto - 1] : null;
        var inDbSistema = oggetto >= 2 && ListeBase.DatabaseCentraleDiSistema(nomi[oggetto - 2]);

        var parti = new List<ParteDiNome>();
        for (var i = 0; i < nomi.Count; i++)
        {
            if (nomi[i].Length == 0) { parti.Add(new ParteDiNome(testi[i], null)); continue; }
            var r = (i - oggetto) switch
            {
                1 => ultimaDiTabella!.Value,
                0 when nomi[i].StartsWith('#') => Ruolo.Temporanea,
                0 => ruolo ?? _conoscenza.RuoloNoto(nomi[i]) ?? Ruolo.Tabella,
                -1 => Ruolo.Schema,
                -2 => Ruolo.Database,
                _ => Ruolo.LinkedServer,
            };
            var sistema = SoloSimboli(nomi[i]) ? true
                : i == oggetto ? inDbSistema || (r == Ruolo.Oggetto && OggettoPredefinito(nomi[i])) || ListeBase.OggettoDiSistema(r, nomi[i], schema)
                : i < oggetto && (DiSistema(r, nomi[i]) || (i == oggetto - 1 && i > 0 && ListeBase.SchemaDiSistemaIn(nomi[i - 1])));
            var apici = NomeInStringa.Apici(testi[i].TrimStart());
            parti.Add(new ParteDiNome(testi[i],
                new NomeTrovato(s.FirstTokenIndex, r, apici == QuoteType.NotQuoted ? testi[i] : nomi[i], apici, sistema)));
        }
        _nomiInStringa.TryAdd(s.FirstTokenIndex, new NomeInStringa(s.FirstTokenIndex, parti));
    }

    // --- procedure di sistema con argomenti particolari ---

    /// <summary><c>sp_rename 'dbo.Ordini.Data', 'DataOrdine', 'COLUMN'</c>: il terzo argomento dice che cosa si rinomina.</summary>
    private void Rinomina(ExecutableProcedureReference chiamata)
    {
        if (ValoreParametro(chiamata, "@objname", 0) is not StringLiteral vecchio) return;
        var nuovo = ValoreParametro(chiamata, "@newname", 1) as StringLiteral;
        var tipo = (ValoreParametro(chiamata, "@objtype", 2) as StringLiteral)?.Value.ToUpperInvariant();

        Ruolo ruoloNuovo;
        switch (tipo)
        {
            case "COLUMN": ruoloNuovo = Ruolo.Colonna; NomeAPiuParti(vecchio, Ruolo.Colonna, null); break;
            case "INDEX" or "STATISTICS": ruoloNuovo = Ruolo.Indice; NomeAPiuParti(vecchio, Ruolo.Indice, null); break;
            case "DATABASE": ruoloNuovo = Ruolo.Database; StringaConRuolo(vecchio, Ruolo.Database); break;
            case "USERDATATYPE": ruoloNuovo = Ruolo.Oggetto; OggettoInStringa(vecchio, Ruolo.Oggetto); break;
            default:
                var nome = NomeInStringa.Dividi(vecchio.Value) is { } parti ? NomeSql.Normalizza(parti[^1]) : "";
                ruoloNuovo = _conoscenza.RuoloNoto(nome) ?? _conoscenza.RuoloVincolo(nome) ?? Ruolo.Tabella;
                OggettoInStringa(vecchio, ruoloNuovo);
                break;
        }
        if (nuovo is not null) StringaConRuolo(nuovo, ruoloNuovo);
    }

    /// <summary>
    /// <c>sp_addextendedproperty 'MS_Description', 'testo', 'SCHEMA', 'dbo', 'TABLE', 'Ordini', 'COLUMN', 'Data'</c>: coppie
    /// tipo-nome. Il testo è un commento salvato nel database: si nasconde come i commenti, e torna nel ripristino.
    /// </summary>
    private void ProprietaEstesa(ExecutableProcedureReference chiamata, bool conValore)
    {
        if (conValore && ValoreParametro(chiamata, "@value", 1) is StringLiteral testo) StringaConRuolo(testo, Ruolo.Termine);
        for (var livello = 0; livello < 3; livello++)
        {
            var posizione = (conValore ? 2 : 1) + livello * 2;
            if (ValoreParametro(chiamata, $"@level{livello}type", posizione) is not StringLiteral tipo
                || ValoreParametro(chiamata, $"@level{livello}name", posizione + 1) is not StringLiteral nome) continue;
            StringaConRuolo(nome, tipo.Value.ToUpperInvariant() switch
            {
                "SCHEMA" => Ruolo.Schema,
                "USER" => Ruolo.Utente,
                "TABLE" => Ruolo.Tabella,
                "VIEW" => Ruolo.Vista,
                "PROCEDURE" => Ruolo.Procedura,
                "FUNCTION" => Ruolo.Funzione,
                "TRIGGER" => Ruolo.Trigger,
                "COLUMN" => Ruolo.Colonna,
                "PARAMETER" => Ruolo.Parametro,
                "INDEX" => Ruolo.Indice,
                "CONSTRAINT" => _conoscenza.RuoloVincolo(nome.Value) ?? Ruolo.Check,
                _ => Ruolo.Oggetto,
            });
        }
    }

    // --- confronti: WHERE name = 'Vendite' ---

    // Le viste di sistema che hanno una colonna "name", e che cosa contiene.
    private static readonly Dictionary<string, Ruolo> VisteConNome = new(NomeSql.Confronto)
    {
        ["databases"] = Ruolo.Database, ["sysdatabases"] = Ruolo.Database,
        ["tables"] = Ruolo.Tabella, ["external_tables"] = Ruolo.Tabella, ["synonyms"] = Ruolo.Tabella,
        ["objects"] = Ruolo.Tabella, ["all_objects"] = Ruolo.Tabella, ["sysobjects"] = Ruolo.Tabella,
        ["views"] = Ruolo.Vista, ["procedures"] = Ruolo.Procedura, ["triggers"] = Ruolo.Trigger,
        ["schemas"] = Ruolo.Schema, ["servers"] = Ruolo.LinkedServer,
        ["server_principals"] = Ruolo.Login, ["sql_logins"] = Ruolo.Login, ["syslogins"] = Ruolo.Login,
        ["database_principals"] = Ruolo.Utente, ["sysusers"] = Ruolo.Utente,
        ["sysjobs"] = Ruolo.Job, ["sysjobs_view"] = Ruolo.Job,
        ["database_files"] = Ruolo.File, ["master_files"] = Ruolo.File, ["sysfiles"] = Ruolo.File,
        ["indexes"] = Ruolo.Indice, ["stats"] = Ruolo.Indice,
        ["key_constraints"] = Ruolo.PrimaryKey, ["foreign_keys"] = Ruolo.ForeignKey,
        ["check_constraints"] = Ruolo.Check, ["default_constraints"] = Ruolo.Default,
        ["availability_groups"] = Ruolo.GruppoDisponibilita,
        ["filegroups"] = Ruolo.Oggetto, ["data_spaces"] = Ruolo.Oggetto, ["partition_schemes"] = Ruolo.Oggetto,
        ["partition_functions"] = Ruolo.Oggetto, ["sequences"] = Ruolo.Oggetto, ["types"] = Ruolo.Oggetto,
        ["table_types"] = Ruolo.Oggetto, ["certificates"] = Ruolo.Oggetto, ["credentials"] = Ruolo.Oggetto,
        ["symmetric_keys"] = Ruolo.Oggetto, ["asymmetric_keys"] = Ruolo.Oggetto, ["endpoints"] = Ruolo.Oggetto,
        ["assemblies"] = Ruolo.Oggetto, ["server_event_sessions"] = Ruolo.Oggetto, ["dm_xe_sessions"] = Ruolo.Oggetto,
        ["service_queues"] = Ruolo.Oggetto, ["server_audits"] = Ruolo.Oggetto, ["sysoperators"] = Ruolo.Oggetto,
        ["sysschedules"] = Ruolo.Oggetto, ["sysproxies"] = Ruolo.Oggetto,
    };

    // Colonne che dicono da sole che cosa contengono (INFORMATION_SCHEMA e msdb).
    private static readonly Dictionary<string, Ruolo> ColonneConNome = new(NomeSql.Confronto)
    {
        ["TABLE_NAME"] = Ruolo.Tabella, ["REFERENCED_ENTITY_NAME"] = Ruolo.Tabella,
        ["VIEW_NAME"] = Ruolo.Vista, ["ROUTINE_NAME"] = Ruolo.Procedura, ["SPECIFIC_NAME"] = Ruolo.Procedura,
        ["TABLE_SCHEMA"] = Ruolo.Schema, ["ROUTINE_SCHEMA"] = Ruolo.Schema, ["CONSTRAINT_SCHEMA"] = Ruolo.Schema,
        ["SPECIFIC_SCHEMA"] = Ruolo.Schema, ["VIEW_SCHEMA"] = Ruolo.Schema, ["SCHEMA_NAME"] = Ruolo.Schema,
        ["TABLE_CATALOG"] = Ruolo.Database, ["ROUTINE_CATALOG"] = Ruolo.Database, ["CONSTRAINT_NAME"] = Ruolo.Check,
        ["job_name"] = Ruolo.Job, ["login_name"] = Ruolo.Login, ["original_login_name"] = Ruolo.Login,
        ["loginame"] = Ruolo.Login, ["host_name"] = Ruolo.Server,
    };

    // Funzioni che restituiscono un nome: DB_NAME() = 'Vendite'.
    private static readonly Dictionary<string, Ruolo> FunzioniConNome = new(NomeSql.Confronto)
    {
        ["DB_NAME"] = Ruolo.Database, ["ORIGINAL_DB_NAME"] = Ruolo.Database,
        ["OBJECT_NAME"] = Ruolo.Tabella, ["SCHEMA_NAME"] = Ruolo.Schema, ["OBJECT_SCHEMA_NAME"] = Ruolo.Schema,
        ["SUSER_NAME"] = Ruolo.Login, ["SUSER_SNAME"] = Ruolo.Login, ["ORIGINAL_LOGIN"] = Ruolo.Login,
        ["USER_NAME"] = Ruolo.Utente, ["HOST_NAME"] = Ruolo.Server, ["FILEGROUP_NAME"] = Ruolo.Oggetto,
    };

    /// <summary>Le tabelle di una SELECT: serve a capire di quale vista di sistema è una colonna <c>name</c>.</summary>
    private sealed record Ambito(int Inizio, int Fine, Dictionary<string, string> Tabelle);

    private readonly List<Ambito> _ambiti = [];

    private void ApriAmbito(QuerySpecification query)
    {
        if (query.FromClause is null) return;
        var tabelle = new Dictionary<string, string>(NomeSql.Confronto);
        foreach (var t in query.FromClause.TableReferences) Raccogli(t, tabelle);
        _ambiti.Add(new Ambito(query.FirstTokenIndex, query.LastTokenIndex, tabelle));
    }

    private static void Raccogli(TableReference? tabella, Dictionary<string, string> tabelle)
    {
        switch (tabella)
        {
            case JoinTableReference join:
                Raccogli(join.FirstTableReference, tabelle);
                Raccogli(join.SecondTableReference, tabelle);
                break;
            case JoinParenthesisTableReference parentesi:
                Raccogli(parentesi.Join, tabelle);
                break;
            case NamedTableReference { SchemaObject.BaseIdentifier: { } nome } t:
                // Solo le viste di sistema contano: una tabella del cliente che si chiama "views" non dice nulla.
                var schema = t.SchemaObject.SchemaIdentifier?.Value;
                var diSistema = ListeBase.OggettoDiSistema(Ruolo.Tabella, nome.Value, schema)
                                || (t.SchemaObject.DatabaseIdentifier is { } db && ListeBase.DatabaseCentraleDiSistema(db.Value));
                tabelle.TryAdd(t.Alias?.Value ?? nome.Value, diSistema ? nome.Value : "");
                break;
        }
    }

    private Ruolo? RuoloDelValore(ScalarExpression? espressione)
    {
        switch (espressione)
        {
            case ParenthesisExpression p: return RuoloDelValore(p.Expression);
            case GlobalVariableExpression g:
                return g.Name.Equals("@@SERVERNAME", StringComparison.OrdinalIgnoreCase) ? Ruolo.Server : null;
            case ParameterlessCall { ParameterlessCallType: ParameterlessCallType.SystemUser }: return Ruolo.Login;
            case ParameterlessCall { ParameterlessCallType: ParameterlessCallType.User or ParameterlessCallType.CurrentUser
                or ParameterlessCallType.SessionUser }: return Ruolo.Utente; // non CURRENT_TIMESTAMP, che è una data
            case FunctionCall { FunctionName: { } f, CallTarget: null } chiamata:
                if (f.Value.Equals("SERVERPROPERTY", StringComparison.OrdinalIgnoreCase)
                    && chiamata.Parameters is [StringLiteral proprieta])
                    return proprieta.Value.ToUpperInvariant() is "SERVERNAME" or "MACHINENAME" or "INSTANCENAME" or "COMPUTERNAMEPHYSICALNETBIOS"
                        ? Ruolo.Server : null;
                return FunzioniConNome.TryGetValue(f.Value, out var r) ? r : null;
            case ColumnReferenceExpression { MultiPartIdentifier: { Identifiers.Count: > 0 } mp } colonna:
                return RuoloDellaColonna(mp.Identifiers, colonna.FirstTokenIndex);
            default: return null;
        }
    }

    private Ruolo? RuoloDellaColonna(IList<Identifier> parti, int posizione)
    {
        var nome = parti[^1].Value;
        if (ColonneConNome.TryGetValue(nome, out var diretto)) return diretto;
        if (NomiParlanti.Ruolo(NomiParlanti.DaColonna(nome)) is { } parlante) return parlante;
        if (!nome.Equals("name", StringComparison.OrdinalIgnoreCase)) return null;

        // Dalla SELECT più interna verso l'esterno: gli ambiti si aprono dall'esterno all'interno.
        for (var i = _ambiti.Count - 1; i >= 0; i--)
        {
            var a = _ambiti[i];
            if (posizione < a.Inizio || posizione > a.Fine) continue;
            if (parti.Count == 1)
            {
                foreach (var vista in a.Tabelle.Values)
                    if (VisteConNome.TryGetValue(vista, out var r)) return r;
            }
            else if (a.Tabelle.TryGetValue(parti[^2].Value, out var vista))
            {
                return VisteConNome.TryGetValue(vista, out var r) ? r : null;
            }
        }
        return null;
    }

    private void Confronto(BooleanComparisonExpression confronto)
    {
        if (confronto.ComparisonType is not (BooleanComparisonType.Equals or BooleanComparisonType.NotEqualToBrackets
            or BooleanComparisonType.NotEqualToExclamation)) return;
        ConfrontoCon(confronto.FirstExpression, [confronto.SecondExpression]);
        ConfrontoCon(confronto.SecondExpression, [confronto.FirstExpression]);
    }

    private void ConfrontoCon(ScalarExpression? espressione, IEnumerable<ScalarExpression?> valori)
    {
        var letterali = valori.OfType<StringLiteral>().Where(s => s.Value.Length > 0).ToList();
        if (letterali.Count == 0 || RuoloDelValore(espressione) is not { } ruolo) return;
        foreach (var s in letterali)
            StringaConRuolo(s, ruolo switch
            {
                Ruolo.Tabella => _conoscenza.RuoloNoto(s.Value) ?? Ruolo.Tabella,
                Ruolo.Utente => _conoscenza.RuoloPrincipale(s.Value),
                Ruolo.Check => _conoscenza.RuoloVincolo(s.Value) ?? Ruolo.Check,
                _ => ruolo,
            });
    }

    /// <summary><c>name LIKE 'Vend%'</c>: un pezzo di nome non si può sostituire; si avvisa.</summary>
    private void Somiglianza(LikePredicate like)
    {
        if (like.SecondExpression is StringLiteral s && s.Value.Any(char.IsLetter) && RuoloDelValore(like.FirstExpression) is not null)
            _avvisi.Add(new Avviso($"Il filtro LIKE '{s.Value}' cerca una parte di un nome ed è rimasto in chiaro: controllalo.", s.StartLine));
    }
}
