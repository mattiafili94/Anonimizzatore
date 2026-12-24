using Anonimizzatore.Motore.Mappa;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Anonimizzatore.Motore.Classificazione;

// Gli oggetti meno comuni: certificati, chiavi, credenziali, filegroup, partizioni, sequenze, tipi, code, sessioni di
// eventi... Hanno tutti lo stesso ruolo (Ruolo.Oggetto, obj_001). In fondo, la rete di sicurezza: gli identificatori che
// nessuna regola ha riconosciuto si segnalano, così un nome nuovo non resta mai in chiaro in silenzio.
public sealed partial class Classificatore
{
    private static readonly HashSet<string> OggettiPredefiniti = new(NomeSql.Confronto)
    {
        "PRIMARY", "DEFAULT", "NULL", "internal", "Hadr_endpoint", "Mirroring", "system_health", "AlwaysOn_health", "telemetry_xevents",
    };

    // Tipi che ScriptDom legge come "definiti dall'utente" ma sono di SQL Server.
    private static readonly HashSet<string> TipiDiSistema = new(NomeSql.Confronto)
        { "sysname", "hierarchyid", "geography", "geometry", "json", "vector" };

    private readonly List<Identifier> _identificatori = [];
    private readonly HashSet<Identifier> _paroleDiSql = [];

    private void Altro(Identifier? id)
    {
        if (id is null) return;
        var sistema = OggettiPredefiniti.Contains(id.Value) || ListeBase.PrincipaleDiSistema(id.Value) // ##MS_...##
                      || id.Value.StartsWith("http://schemas.microsoft.com/", StringComparison.OrdinalIgnoreCase);
        Aggiungi(id, Ruolo.Oggetto, sistema);
    }

    private void Altro(IdentifierOrValueExpression? nome)
    {
        if (nome?.Identifier is { } id) Altro(id);
        else if (nome?.ValueExpression is StringLiteral s) Stringa(s, Ruolo.Oggetto, OggettiPredefiniti.Contains(s.Value));
    }

    private void Parola(Identifier? id)
    {
        if (id is not null) _paroleDiSql.Add(id);
    }

    /// <summary>Come il giro principale: chiamato per ogni nodo prima dei suoi figli.</summary>
    private void VisitaAltri(TSqlFragment nodo)
    {
        switch (nodo)
        {
            case Identifier n: _identificatori.Add(n); break;

            // --- filegroup e partizioni ---
            case AlterDatabaseAddFileGroupStatement n: Altro(n.FileGroup); break;
            case AlterDatabaseAddFileStatement n: Altro(n.FileGroup); break;
            case AlterDatabaseModifyFileGroupStatement n: Altro(n.FileGroup); Altro(n.NewFileGroupName); break;
            case AlterDatabaseRemoveFileGroupStatement n: Altro(n.FileGroup); break;
            case AlterDatabaseRemoveFileStatement n: Aggiungi(n.File, Ruolo.File, sistema: false); break;
            case FileGroupDefinition n: Altro(n.Name); break;
            case FileGroupOrPartitionScheme n: Altro(n.Name); Colonne(n.PartitionSchemeColumns); break;
            case CreateTableStatement n: Altro(n.TextImageOn); Altro(n.FileStreamOn); break;
            case CreatePartitionFunctionStatement n: Altro(n.Name); break;
            case AlterPartitionFunctionStatement n: Altro(n.Name); break;
            case CreatePartitionSchemeStatement n:
                Altro(n.Name);
                Altro(n.PartitionFunction);
                foreach (var gruppo in n.FileGroups) Altro(gruppo);
                break;
            case AlterPartitionSchemeStatement n: Altro(n.Name); Altro(n.FileGroup); break;
            case PartitionFunctionCall n:
                if (n.DatabaseName is not null) AggiungiDatabase(n.DatabaseName);
                Altro(n.FunctionName);
                break;

            // --- statistiche e indici ---
            case CreateStatisticsStatement n: Aggiungi(n.Name, Ruolo.Indice, sistema: false); break;
            case UpdateStatisticsStatement n:
                foreach (var elemento in n.SubElements) Aggiungi(elemento, Ruolo.Indice, sistema: false);
                break;
            case IndexTableHint n:
                foreach (var indice in n.IndexValues) Aggiungi(indice.Identifier, Ruolo.Indice, sistema: false);
                break;
            case ForceSeekTableHint n: Aggiungi(n.IndexValue?.Identifier, Ruolo.Indice, sistema: false); break;
            case CreateColumnStoreIndexStatement n: Aggiungi(n.Name, Ruolo.Indice, sistema: false); break;
            case CreateSpatialIndexStatement n:
                Aggiungi(n.Name, Ruolo.Indice, sistema: false);
                Aggiungi(n.SpatialColumnName, Ruolo.Colonna, sistema: false);
                Altro(n.OnFileGroup);
                break;
            case CreateXmlIndexStatement n:
                Aggiungi(n.Name, Ruolo.Indice, sistema: false);
                Aggiungi(n.XmlColumn, Ruolo.Colonna, sistema: false);
                Aggiungi(n.SecondaryXmlIndexName, Ruolo.Indice, sistema: false);
                break;
            case CreateFullTextIndexStatement n: Aggiungi(n.KeyIndexName, Ruolo.Indice, sistema: false); break;
            case FullTextIndexColumn n:
                Aggiungi(n.Name, Ruolo.Colonna, sistema: false);
                Aggiungi(n.TypeColumn, Ruolo.Colonna, sistema: false);
                break;
            case FullTextCatalogAndFileGroup n: Altro(n.CatalogName); Altro(n.FileGroupName); break;
            case FullTextCatalogStatement n: Altro(n.Name); break;
            case AlterTableAlterIndexStatement n: Aggiungi(n.IndexIdentifier, Ruolo.Indice, sistema: false); break;
            case ChildObjectName n: // DROP STATISTICS dbo.Ordini.ST_Ordini, DROP INDEX Ordini.IX_Ordini
                Aggiungi(n.ChildIdentifier, Ruolo.Indice, sistema: false);
                break;

            // --- modifiche alle tabelle ---
            case AlterTableTriggerModificationStatement n:
                foreach (var trigger in n.TriggerNames) Aggiungi(trigger, Ruolo.Trigger, sistema: false);
                break;
            case AlterTableConstraintModificationStatement n:
                foreach (var vincolo in n.ConstraintNames)
                    Aggiungi(vincolo, _conoscenza.RuoloVincolo(vincolo.Value) ?? Ruolo.Check, sistema: false);
                break;
            case DefaultConstraintDefinition n: Aggiungi(n.Column, Ruolo.Colonna, sistema: false); break;
            case SystemTimePeriodDefinition n:
                Aggiungi(n.StartTimeColumn, Ruolo.Colonna, sistema: false);
                Aggiungi(n.EndTimeColumn, Ruolo.Colonna, sistema: false);
                break;
            case PivotedTableReference n: Colonne(n.InColumns); break;
            case UnpivotedTableReference n:
                Aggiungi(n.PivotColumn, Ruolo.Colonna, sistema: false);
                Aggiungi(n.ValueColumn, Ruolo.Colonna, sistema: false);
                break;
            case UpdateCall n: Aggiungi(n.Identifier, Ruolo.Colonna, sistema: false); break;
            case AlterSchemaStatement n: Aggiungi(n.Name, Ruolo.Schema, ListeBase.SchemaPredefinito(n.Name.Value)); break;
            case DropSchemaStatement { Schema.BaseIdentifier: { } schema } n:
                Aggiungi(schema, Ruolo.Schema, ListeBase.SchemaPredefinito(schema.Value));
                _ignorati.Add(n.Schema);
                break;

            // --- sequenze, tipi, code, politiche ---
            case SequenceStatement n: Preved(n.Name, Ruolo.Oggetto); break;
            case NextValueForExpression n: Preved(n.SequenceName, Ruolo.Oggetto); break;
            case CreateTypeStatement n: Preved(n.Name, Ruolo.Oggetto); break;
            case DropTypeStatement n: Preved(n.Name, Ruolo.Oggetto); break;
            case QueueStatement n: Preved(n.Name, Ruolo.Oggetto); break;
            case DropQueueStatement n: Preved(n.Name, Ruolo.Oggetto); break;
            case CreateXmlSchemaCollectionStatement n: Preved(n.Name, Ruolo.Oggetto); break;
            case AlterXmlSchemaCollectionStatement n: Preved(n.Name, Ruolo.Oggetto); break;
            case DropXmlSchemaCollectionStatement n: Preved(n.Name, Ruolo.Oggetto); break;
            case XmlDataTypeReference n: Preved(n.XmlSchemaCollection, Ruolo.Oggetto); break;
            case SecurityPolicyStatement n:
                Preved(n.Name, Ruolo.Oggetto);
                // ScriptDom non visita da solo i predicati di una security policy.
                foreach (var azione in n.SecurityPredicateActions)
                {
                    azione.FunctionCall?.Accept(this);
                    azione.TargetObjectName?.Accept(this);
                }
                break;

            // --- certificati, chiavi, credenziali ---
            case CertificateStatementBase n: Altro(n.Name); break;
            case CertificateOption { Kind: CertificateOptionKinds.Subject } n: // il soggetto è testo libero: quasi sempre il nome dell'azienda
                Stringa(n.Value, Ruolo.Termine, sistema: false);
                break;
            case CreateAsymmetricKeyStatement n: Altro(n.Name); PrincipaleAmbiguo(n.Owner); break;
            case AlterAsymmetricKeyStatement n: Altro(n.Name); break;
            case SymmetricKeyStatement n: Altro(n.Name); break;
            case OpenSymmetricKeyStatement n: Altro(n.Name); break;
            case CloseSymmetricKeyStatement n: Altro(n.Name); break;
            case CryptoMechanism n: Altro(n.Identifier); break;
            case AuthenticationPayloadOption n: Altro(n.Certificate); break;
            case CredentialStatement n: Altro(n.Name); break;
            case AlterLoginAddDropCredentialStatement n: Altro(n.CredentialName); break;
            case AsymmetricKeyCreateLoginSource n: Altro(n.Key); Altro(n.Credential); break;
            case CertificateCreateLoginSource n: Altro(n.Certificate); Altro(n.Credential); break;
            case ColumnEncryptionKeyStatement n: Altro(n.Name); break;
            case CreateColumnMasterKeyStatement n: Altro(n.Name); break;
            case ColumnEncryptionKeyNameParameter n: Altro(n.Name); break;
            case ColumnMasterKeyNameParameter n: Altro(n.Name); break;

            // --- audit, eventi, risorse, endpoint, assembly, Service Broker, dati esterni ---
            case AuditSpecificationStatement n: Altro(n.SpecificationName); Altro(n.AuditName); break;
            case AuditActionSpecification n:
                Bersaglio(n.TargetObject);
                foreach (var principale in n.Principals) PrincipaleAmbiguo(principale.Identifier);
                break;
            case ServerAuditStatement n:
                Altro(n.AuditName);
                if (n is AlterServerAuditStatement rinominato) Altro(rinominato.NewName);
                break;
            case EventSessionStatement n: Altro(n.Name); break;
            case ResourcePoolStatement n: Altro(n.Name); break;
            case WorkloadGroupStatement n: Altro(n.Name); Altro(n.PoolName); Altro(n.ExternalPoolName); break;
            case AlterCreateEndpointStatementBase n: Altro(n.Name); break;
            case AssemblyStatement n: Altro(n.Name); break;
            case AssemblyName n: Altro(n.Name); Parola(n.ClassName); break;
            case MethodSpecifier n: Altro(n.AssemblyName); Altro(n.ClassName); Altro(n.MethodName); break;
            case AlterCreateServiceStatementBase n: Altro(n.Name); Preved(n.QueueName, Ruolo.Oggetto); break;
            case ServiceContract n: Altro(n.Name); break;
            case CreateContractStatement n: Altro(n.Name); break;
            case ContractMessage n: Altro(n.Name); break;
            case MessageTypeStatementBase n: Altro(n.Name); break;
            case RouteStatement n: Altro(n.Name); break;
            case RemoteServiceBindingStatementBase n: Altro(n.Name); break;
            case ExternalDataSourceStatement n: Altro(n.Name); break;
            case ExternalFileFormatStatement n: Altro(n.Name); break;
            case ExternalTableStatement n: Altro(n.DataSource); break;

            // DROP di tutto il resto (login, utenti, ruoli e gruppi di disponibilità sono già stati trattati).
            case DropUnownedObjectStatement and not (DropLoginStatement or DropUserStatement or DropRoleStatement or DropServerRoleStatement
                or DropApplicationRoleStatement or DropAvailabilityGroupStatement):
                Altro(((DropUnownedObjectStatement)nodo).Name);
                break;

            // --- server remoti ---
            case ExecuteSpecification n: Aggiungi(n.LinkedServer, Ruolo.LinkedServer, sistema: false); break;
            case OpenRowsetTableReference n: // OPENROWSET('MSDASQL', 'server'; 'utente'; 'password', ...)
                if (n.DataSource is not null) StringaConRuolo(n.DataSource, Ruolo.Server);
                if (n.UserId is not null) StringaConRuolo(n.UserId, Ruolo.Login);
                NascondiSegreto(n.Password, TipoSegreto.Password);
                break;

            // --- cursori e transazioni: nomi locali, come gli alias ---
            case DeclareCursorStatement n: Aggiungi(n.Name, Ruolo.Alias, sistema: false); break;
            case CursorId n: Aggiungi(n.Name?.Identifier, Ruolo.Alias, sistema: false); break;
            case TransactionStatement n: Aggiungi(n.Name?.Identifier, Ruolo.Alias, sistema: false); break;
            case MergeSpecification n: Aggiungi(n.TableAlias, Ruolo.Alias, sistema: false); break;

            // --- identificatori che sono parole di T-SQL, non nomi del cliente ---
            case FunctionCall { CallTarget: null } n: Parola(n.FunctionName); break;
            case GlobalFunctionTableReference n: Parola(n.Name); break;
            case BuiltInFunctionTableReference n: Parola(n.Name); break;
            case Permission n:
                foreach (var parola in n.Identifiers) Parola(parola);
                break;
        }

        // FROM dbo.fnRighe(1) AS r (Data, Importo): vale per molti tipi di tabella, anche già trattati qui sopra.
        if (nodo is TableReferenceWithAliasAndColumns conColonne) Colonne(conColonne.Columns);

        // Il proprietario (AUTHORIZATION nome) di certificati, chiavi, code, assembly...
        switch (nodo)
        {
            case CreateCertificateStatement n: PrincipaleAmbiguo(n.Owner); break;
            case CreateSymmetricKeyStatement n: PrincipaleAmbiguo(n.Owner); break;
            case CreateAssemblyStatement n: PrincipaleAmbiguo(n.Owner); break;
            case CreateContractStatement n: PrincipaleAmbiguo(n.Owner); break;
            case CreateMessageTypeStatement n: PrincipaleAmbiguo(n.Owner); break;
            case CreateServiceStatement n: PrincipaleAmbiguo(n.Owner); break;
            case CreateRouteStatement n: PrincipaleAmbiguo(n.Owner); break;
            case CreateFullTextCatalogStatement n: PrincipaleAmbiguo(n.Owner); break;
            case CreateEndpointStatement n: PrincipaleAmbiguo(n.Owner); break;
        }

        // COLLATE Latin1_General_CI_AS: una collation non è un nome del cliente.
        switch (nodo)
        {
            case PrimaryExpression n: Parola(n.Collation); break;
            case ColumnDefinitionBase n: Parola(n.Collation); break;
            case AlterTableAlterColumnStatement n: Parola(n.Collation); break;
            case CreateDatabaseStatement n: Parola(n.Collation); break;
            case AlterDatabaseCollateStatement n: Parola(n.Collation); break;
        }
    }

    /// <summary>
    /// Gli identificatori che nessuna regola ha riconosciuto. Non si sostituiscono (non si sa che cosa siano), ma chi usa il
    /// risultato li segnala all'utente.
    /// </summary>
    private IReadOnlyList<(string Nome, int Riga)> NonRiconosciuti()
    {
        foreach (var nome in _ignorati)
            foreach (var id in nome.Identifiers) _paroleDiSql.Add(id); // tipi di dato, schemi già trattati
        return [.. _identificatori
            .Where(i => i.FirstTokenIndex >= 0 && !string.IsNullOrEmpty(i.Value) && !_trovati.ContainsKey(i.FirstTokenIndex)
                        && !_paroleDiSql.Contains(i) && !i.Value.Contains("$(", StringComparison.Ordinal))
            .Select(i => (i.Value, i.StartLine))];
    }
}
