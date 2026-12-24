using Anonimizzatore.Motore.Mappa;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Anonimizzatore.Motore.Classificazione;

// Gli oggetti meno comuni: certificati, chiavi, credenziali, filegroup, partizioni, sequenze, tipi, code, sessioni di
// eventi... Hanno tutti lo stesso ruolo (Ruolo.Oggetto, obj_001). In fondo, la rete di sicurezza: gli identificatori che
// nessuna regola ha riconosciuto diventano oggetti anche loro, con un avviso: un nome nuovo non resta mai in chiaro.
public sealed partial class Classificatore
{
    private static readonly HashSet<string> OggettiPredefiniti = new(NomeSql.Confronto)
    {
        "PRIMARY", "DEFAULT", "NULL", "internal", "Hadr_endpoint", "Mirroring", "system_health", "AlwaysOn_health", "sp_server_diagnostics session", "telemetry_xevents",
        "SYSTEM", "NONE", "SNAPSHOT",
    };

    /// <summary>I tipi di SQL Server: alcuni ScriptDom li legge come "definiti dall'utente", altri compaiono in stringhe (<c>TYPE_ID('int')</c>).</summary>
    private static readonly HashSet<string> TipiDiSistema = new(NomeSql.Confronto)
    {
        "sysname", "hierarchyid", "geography", "geometry", "json", "vector", "int", "bigint", "smallint", "tinyint", "bit", "decimal", "numeric",
        "money", "smallmoney", "float", "real", "date", "datetime", "datetime2", "datetimeoffset", "smalldatetime", "time", "char", "varchar",
        "text", "nchar", "nvarchar", "ntext", "binary", "varbinary", "image", "uniqueidentifier", "xml", "sql_variant", "rowversion", "timestamp",
    };

    internal static bool TipoDiSistema(string nome) => TipiDiSistema.Contains(nome);

    /// <summary>Vero per tipi, filegroup, sessioni di eventi... che esistono in ogni SQL Server.</summary>
    internal static bool OggettoPredefinito(string nome) =>
        OggettiPredefiniti.Contains(nome) || TipiDiSistema.Contains(nome) || ListeBase.OggettoDiSistema(Ruolo.Procedura, nome, null);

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
            case CredentialStatement n:
                Altro(n.Name);
                Altro((n as CreateCredentialStatement)?.CryptographicProviderName);
                break;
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
            case RemoteServiceBindingStatementBase n:
                Altro(n.Name);
                Stringa((n as CreateRemoteServiceBindingStatement)?.Service, Ruolo.Oggetto, sistema: false);
                break;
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

            // --- XML e JSON, viste ledger, grafi, finestre ---
            case CreateSelectiveXmlIndexStatement n:
                Aggiungi(n.Name, Ruolo.Indice, sistema: false);
                Aggiungi(n.XmlColumn, Ruolo.Colonna, sistema: false);
                Aggiungi(n.UsingXmlIndexName, Ruolo.Indice, sistema: false);
                Aggiungi(n.PathName, Ruolo.Alias, sistema: false);
                break;
            case SelectiveXmlIndexPromotedPath n: Aggiungi(n.Name, Ruolo.Alias, sistema: false); break;
            case CreateJsonIndexStatement n:
                Aggiungi(n.Name, Ruolo.Indice, sistema: false);
                Aggiungi(n.JsonColumn, Ruolo.Colonna, sistema: false);
                break;
            case CreateVectorIndexStatement n:
                Aggiungi(n.Name, Ruolo.Indice, sistema: false);
                Aggiungi(n.VectorColumn, Ruolo.Colonna, sistema: false);
                break;
            case XmlNamespacesAliasElement n: Aggiungi(n.Identifier, Ruolo.Alias, sistema: false); break;
            case LedgerViewOption n:
                Aggiungi(n.TransactionIdColumnName, Ruolo.Colonna, sistema: false);
                Aggiungi(n.SequenceNumberColumnName, Ruolo.Colonna, sistema: false);
                Aggiungi(n.OperationTypeColumnName, Ruolo.Colonna, sistema: false);
                Aggiungi(n.OperationTypeDescColumnName, Ruolo.Colonna, sistema: false);
                break;
            case GraphMatchNodeExpression n: NodoDelGrafo(n.Node); break;
            case GraphMatchCompositeExpression n: NodoDelGrafo(n.Edge); break;
            case WindowDefinition n:
                Aggiungi(n.WindowName, Ruolo.Alias, sistema: false);
                Aggiungi(n.RefWindowName, Ruolo.Alias, sistema: false);
                break;
            case OverClause n: Aggiungi(n.WindowName, Ruolo.Alias, sistema: false); break;
            case GoToStatement n: Aggiungi(n.LabelName, Ruolo.Alias, sistema: false); break;

            // --- altre colonne ---
            case OpenRowsetColumnDefinition n: Aggiungi(n.ColumnIdentifier, Ruolo.Colonna, sistema: false); break;
            case CopyColumnOption n: Aggiungi(n.ColumnName, Ruolo.Colonna, sistema: false); break;
            case DropAlterFullTextIndexAction n: Colonne(n.Columns); break;
            case TableHashDistributionPolicy n: Colonne(n.DistributionColumns); Aggiungi(n.DistributionColumn, Ruolo.Colonna, sistema: false); break;
            case ExternalTableShardedDistributionPolicy n: Aggiungi(n.ShardingColumn, Ruolo.Colonna, sistema: false); break;
            case FileStreamOnDropIndexOption n: Altro(n.FileStreamOn?.Identifier); break;
            case SingleValueTypeCopyOption n: Altro(n.SingleValue?.Identifier); break;
            case DropApplicationRoleStatement n: Aggiungi(n.Name, Ruolo.RuoloDb, sistema: false); break;
            case DataRetentionTableOption n: Aggiungi(n.FilterColumn, Ruolo.Colonna, sistema: false); break;
            case UserDefinedTypePropertyAccess n: Aggiungi(n.PropertyName, Ruolo.Colonna, sistema: false); break;
            case SetVariableStatement { Identifier: { } metodo }: // SET @x.modify('...'), SET @punto.X = 1
                if (ListeBase.MetodoDiOggetto(metodo.Value)) Parola(metodo); else Aggiungi(metodo, Ruolo.Colonna, sistema: false);
                XQuery(((SetVariableStatement)nodo).Parameters);
                break;

            // --- origini esterne, modelli, librerie, provider di chiavi ---
            case UserLoginOption { Identifier: not null } n: Altro(n.Identifier); break; // FOR CERTIFICATE x (LOGIN è già stato trattato)
            case ProviderEncryptionSource n: Altro(n.Name); break;
            case AssemblyEncryptionSource n: Altro(n.Assembly); break;
            case ElasticPoolSpecification n: Altro(n.ElasticPoolName); break;
            case StopListFullTextIndexOption n: Altro(n.StopListName); break;
            case SearchPropertyListFullTextIndexOption n: Altro(n.PropertyListName); break;
            case CreateFullTextStopListStatement n:
                Altro(n.Name);
                if (n.DatabaseName is not null) AggiungiDatabase(n.DatabaseName);
                Altro(n.SourceStopListName);
                PrincipaleAmbiguo(n.Owner);
                break;
            case CreateDatabaseStatement { CopyOf.Identifiers: [.., var origine] copia }: // AS COPY OF server.database
                AggiungiDatabase(origine);
                if (copia.Count > 1) Aggiungi(copia[^2], Ruolo.Server, sistema: false);
                break;
            case RenameEntityStatement n:
                Aggiungi(n.NewName, n.OldName is { BaseIdentifier: { } vecchio } ? _conoscenza.RuoloComeTabella(vecchio.Value) : Ruolo.Tabella, sistema: false);
                break;
            case UserRemoteServiceBindingOption n: Principale(n.User, Ruolo.Utente); break;
            case IdentifierPrincipalOption n: Altro(n.Identifier); break; // CREDENTIAL = x (database, schema e login sono già stati trattati)
            case ApplicationRoleOption n: Aggiungi(n.Value?.Identifier, Ruolo.RuoloDb, sistema: false); break; // WITH NAME = x
            case CreateExternalModelStatement n:
                Altro(n.Name);
                Altro(n.Credential);
                PrincipaleAmbiguo(n.Owner);
                break;
            case AlterExternalModelStatement n: Altro(n.Name); Altro(n.Credential); break;
            case ExternalDataSourceLiteralOrIdentifierOption n: Altro(n.Value?.Identifier); break;
            case ExternalTableLiteralOrIdentifierOption n: Altro(n.Value?.Identifier); break;
            case AlterExternalLibraryStatement n: Altro(n.Name); PrincipaleAmbiguo(n.Owner); break;
            case DropExternalLibraryStatement n: Altro(n.Name); PrincipaleAmbiguo(n.Owner); break;
            case DropExternalLanguageStatement n: Altro(n.Name); PrincipaleAmbiguo(n.Owner); break;
            case ExternalResourcePoolStatement n: Altro(n.Name); break;
            case CreateCryptographicProviderStatement n: Altro(n.Name); break;
            case AlterCryptographicProviderStatement n: Altro(n.Name); break;
            case AlterFullTextStopListStatement n: Altro(n.Name); break;
            case AlterSearchPropertyListStatement n: Altro(n.Name); break;
            case CreateSearchPropertyListStatement n:
                Altro(n.Name);
                if (n.SourceSearchPropertyList is { Identifiers: [.., var elenco] sorgente })
                {
                    Altro(elenco);
                    if (sorgente.Count > 1) AggiungiDatabase(sorgente[^2]);
                }
                PrincipaleAmbiguo(n.Owner);
                break;
            case WorkloadClassifierStatement n: Altro(n.ClassifierName); break;

            // --- Service Broker e notifiche ---
            case SendStatement n: Altro(n.MessageTypeName?.Identifier); break;
            case BeginDialogStatement n: Altro(n.InitiatorServiceName?.Identifier);
                Altro(n.ContractName?.Identifier);
                Stringa(n.TargetServiceName as StringLiteral, Ruolo.Oggetto, sistema: false);
                break;
            case BrokerPriorityStatement n: Altro(n.Name); break;
            case BrokerPriorityParameter n: Altro(n.ParameterValue?.Identifier); break;
            case CreateEventNotificationStatement n: Altro(n.Name); Stringa(n.BrokerService, Ruolo.Oggetto, sistema: false); break;
            case DropEventNotificationStatement n: foreach (var notifica in n.Notifications) Altro(notifica); break;
            case ChangeTableVersionTableReference n: Colonne(n.PrimaryKeyColumns); break;
            case CreateExternalLibraryStatement n: Altro(n.Name); PrincipaleAmbiguo(n.Owner); break;
            case CreateExternalLanguageStatement n: Altro(n.Name); PrincipaleAmbiguo(n.Owner); break;

            // --- identificatori che sono parole di T-SQL, non nomi del cliente ---
            case EventSessionObjectName n: // sqlserver.sql_text, package0.event_file
                foreach (var parte in n.MultiPartIdentifier.Identifiers) Parola(parte);
                break;
            case EventDeclarationSetParameter n: Parola(n.EventField); break;
            case VectorDataTypeReference n: Parola(n.BaseType); break;
            case ExternalLanguageFileOption n: Parola(n.Platform); break;
            case ExternalLibraryFileOption n: Parola(n.Platform); break;
            case AIGenerateFixedChunksTableReference n: Parola(n.ChunkType); break;
            case ExtractFromExpression n: Parola(n.ExtractedElement); break;
            case OdbcConvertSpecification n: Parola(n.Identifier); break;
            case OdbcFunctionCall n: Parola(n.Name); break;
            case FullTextStopListAction n: Parola(n.LanguageTerm?.Identifier); break;
            case GenericConfigurationOption n: Parola(n.GenericOptionKind); break;
            case AlterExternalLanguageStatement n: Parola(n.Operation); Parola(n.Platform); Altro(n.Name); PrincipaleAmbiguo(n.Owner); break;
            case LocationOption n: Parola(n.LocationValue); break;
            case IdentifierAtomicBlockOption n: Parola(n.Value); break;
            case PredictTableReference n: Parola(n.RunTime); break;
            case FileTableCollateFileNameTableOption n: Parola(n.Value); break;
            case PartitionParameterType n: Parola(n.Collation); break;
            case FunctionCall { CallTarget: null } n: Parola(n.FunctionName); break;
            case GlobalFunctionTableReference n: Parola(n.Name); break;
            case BuiltInFunctionTableReference n: Parola(n.Name); break;
            case Permission n:
                foreach (var parola in n.Identifiers) Parola(parola);
                break;
        }

        // Ciò che può trovarsi in un nodo già trattato qui sopra per un altro motivo.
        if (nodo is FunctionCall { FunctionName: not null } funzione)
        {
            foreach (var parola in funzione.IgnoreRespectNulls) Parola(parola);
            foreach (var parola in funzione.AbsentOrNullOnNull) Parola(parola);
            Parola(funzione.TrimOptions);
        }
        if (nodo is FullTextIndexColumn colonnaFullText) Parola(colonnaFullText.LanguageTerm?.Identifier);
        if (nodo is IdentifierDatabaseOption opzione) Parola(opzione.Value); // COLLATE, DEFAULT_LANGUAGE = Italian
        if (nodo is CreateTableStatement ctas) Colonne(ctas.CtasColumns);

        // FROM dbo.fnRighe(1) AS r (Data, Importo): vale per molti tipi di tabella, anche già trattati qui sopra.
        if (nodo is TableReferenceWithAliasAndColumns conColonne) Colonne(conColonne.Columns);

        // Il proprietario (AUTHORIZATION nome) di certificati, chiavi, code, assembly...
        switch (nodo)
        {
            case CreateCertificateStatement n: PrincipaleAmbiguo(n.Owner); break;
            case CreateSymmetricKeyStatement n: Altro(n.Provider); PrincipaleAmbiguo(n.Owner); break;
            case CreateAssemblyStatement n: PrincipaleAmbiguo(n.Owner); break;
            case CreateContractStatement n: PrincipaleAmbiguo(n.Owner); break;
            case CreateMessageTypeStatement n: PrincipaleAmbiguo(n.Owner); break;
            case CreateServiceStatement n: PrincipaleAmbiguo(n.Owner); break;
            case CreateRouteStatement n: PrincipaleAmbiguo(n.Owner); break;
            case CreateFullTextCatalogStatement n: Altro(n.FileGroup); PrincipaleAmbiguo(n.Owner); break;
            case CreateEndpointStatement n: PrincipaleAmbiguo(n.Owner); break;
        }

        // COLLATE Latin1_General_CI_AS: una collation non è un nome del cliente.
        switch (nodo)
        {
            case PrimaryExpression n: Parola(n.Collation); break;
            case InsertBulkColumnDefinition { Column: { DataType: null } colonna }: Parola(colonna.ColumnIdentifier); break; // INSERT BULK t (TIMESTAMP)
            case ColumnDefinitionBase n:
                Parola(n.Collation);
                if (n is not ColumnDefinition && n.DataType is not null) Aggiungi(n.ColumnIdentifier, Ruolo.Colonna, sistema: false);
                break;
            case AlterTableAlterColumnStatement n: Parola(n.Collation); break;
            case CreateDatabaseStatement n: Parola(n.Collation); break;
            case AlterDatabaseCollateStatement n: Parola(n.Collation); break;
        }
    }

    /// <summary>Un nodo o un arco in <c>MATCH(Persona-(amico)->Persona2)</c>: un alias o una tabella.</summary>
    private void NodoDelGrafo(Identifier? id)
    {
        if (id is not null) Qualificatori([id]);
    }

    private readonly List<(string Nome, int Riga)> _nonRiconosciuti = [];

    /// <summary>
    /// Gli identificatori che nessuna regola ha riconosciuto (sintassi rara o nuova). Non si sa che cosa siano, quindi si nascondono
    /// come oggetti generici e si segnalano all'utente.
    /// </summary>
    private void AggiungiNonRiconosciuti()
    {
        foreach (var nome in _ignorati)
            foreach (var id in nome.Identifiers) _paroleDiSql.Add(id); // tipi di dato, schemi già trattati
        foreach (var id in _identificatori
            .Where(i => i.FirstTokenIndex >= 0 && !string.IsNullOrEmpty(i.Value) && !_trovati.ContainsKey(i.FirstTokenIndex)
                        && !_paroleDiSql.Contains(i) && !i.Value.Contains("$(", StringComparison.Ordinal)
                        && !SoloSimboli(i.Value)))
        {
            Altro(id);
            if (!_trovati[id.FirstTokenIndex].DiSistema) _nonRiconosciuti.Add((id.Value, id.StartLine));
        }
    }
}
