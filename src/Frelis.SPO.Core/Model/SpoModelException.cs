namespace Frelis.SPO.Core.Model;

/// <summary>Thrown at model activation when the metadata is invalid, or when opening an ObjectSpace with an incompatible connection setting.</summary>
/// <remarks>
/// Codes: <see cref="DuplicateEntityId"/> (SPO1002), <see cref="InvalidName"/> (SPO1003),
/// <see cref="DuplicateTableName"/> (SPO1005), <see cref="UnsupportedStorageType"/> (SPO1006), <see cref="DuplicateColumnName"/> (SPO1016)
/// <see cref="EnumNameCollision"/> (SPO1020), <see cref="TooManyColumns"/> (SPO1024), <see cref="TablePrefixRequired"/> (SPO1025)
/// <see cref="RequiredReferenceCycle"/> (SPO1038), <see cref="DecimalScaledIntegerNeedsPrecision"/> (SPO1040),
/// the migration codes <see cref="MigrationDuplicateVersion"/> (SPO1044) to <see cref="MigrationDependencyAppliedLater"/> (SPO1049)
/// <see cref="ConnectionStringMismatch"/> (SPO1032), <see cref="AssociationNotPaired"/> (SPO1107), <see cref="LinkAcrossStreams"/> (SPO1109)
/// and the index codes <see cref="IndexPropertyWithoutColumn"/> (SPO1118) to <see cref="IndexNotSupported"/> (SPO1121).
/// The message never contains SQL or values.
/// </remarks>
public sealed class SpoModelException : Exception
{
    /// <summary>Two entities share an entity ID. The same code in every language.</summary>
    public const string DuplicateEntityId = "SPO1002";

    /// <summary>An entity or property name is not a valid SQL identifier. The same code in every language.</summary>
    public const string InvalidName = "SPO1003";

    /// <summary>Two entities map to the same table name. The same code in every language.</summary>
    public const string DuplicateTableName = "SPO1005";

    /// <summary>A property has no storage type in the schema. The same code in every language.</summary>
    public const string UnsupportedStorageType = "SPO1006";

    /// <summary>Two properties of one entity map to the same column name, for example through the naming convention. The same code in every language.</summary>
    public const string DuplicateColumnName = "SPO1016";

    /// <summary>Two members of one enum would store the same name with <c>SpoEnumFormat.TextCamelCase</c>. The same code in every language.</summary>
    public const string EnumNameCollision = "SPO1020";

    /// <summary>A table has more columns than the provider allows parameters per command. The same code in every language.</summary>
    public const string TooManyColumns = "SPO1024";

    /// <summary>Table prefixes are required but an entity has neither a prefix nor an explicit table name. The same code in every language.</summary>
    public const string TablePrefixRequired = "SPO1025";

    /// <summary>An ObjectSpace was opened without a connection string for a provider that requires one, or with a connection string for a provider that owns its connection source. The same code in every language.</summary>
    public const string ConnectionStringMismatch = "SPO1032";

    /// <summary>The required references (non-nullable foreign keys) of entities form a cycle, so no insert order exists (D-63). The same code in every language.</summary>
    public const string RequiredReferenceCycle = "SPO1038";

    /// <summary>A decimal property has no <c>[SpoPrecision]</c>, or one above 18 digits, while the model stores decimals as <c>SpoDecimalFormat.ScaledInteger</c> (D-67). The same code in every language.</summary>
    public const string DecimalScaledIntegerNeedsPrecision = "SPO1040";

    /// <summary>Two registered migrations of one stream have the same version (D-68). The same code in every language.</summary>
    public const string MigrationDuplicateVersion = "SPO1044";

    /// <summary>A migration belongs to a stream that no registered module or the application owns (D-68). The same code in every language.</summary>
    public const string MigrationUnknownStream = "SPO1045";

    /// <summary>The <c>After</c> dependencies of migrations form a cycle (D-68). The same code in every language.</summary>
    public const string MigrationDependencyCycle = "SPO1046";

    /// <summary>A migration depends on a migration that is not registered (D-68). The same code in every language.</summary>
    public const string MigrationDependencyMissing = "SPO1047";

    /// <summary>A migration drops a table or column without <c>AllowDataLoss</c> (D-68). The same code in every language.</summary>
    public const string MigrationDataLossNotAllowed = "SPO1048";

    /// <summary>A migration depends on one that would be applied after it, because that one's stream comes later (D-68). The same code in every language.</summary>
    public const string MigrationDependencyAppliedLater = "SPO1049";

    /// <summary>A baseline is invalid: its snapshot cannot be read, a stream has two baselines, or the foreign table name is not an identifier (D-68). The same code in every language.</summary>
    public const string MigrationBaselineInvalid = "SPO1061";

    /// <summary>The ends of an association do not pair: its name has more than two ends, the ends do not point at each other's classes, or a collection has no other end in the model (D-83). The same code in every language.</summary>
    public const string AssociationNotPaired = "SPO1107";

    /// <summary>The two classes of a many-to-many association come from modules with different migration streams, so its link table would belong to neither (D-83). The same code in every language.</summary>
    public const string LinkAcrossStreams = "SPO1109";

    /// <summary>A declared index names a property that has no column in this model, for example a soft-delete property while soft delete is off (D-130). The same code in every language.</summary>
    public const string IndexPropertyWithoutColumn = "SPO1118";

    /// <summary>A declared index has the condition <c>NotDeleted</c>, but its class has no soft delete in this model (D-130). The same code in every language.</summary>
    public const string IndexNotDeletedWithoutSoftDelete = "SPO1119";

    /// <summary>Two indexes of the model would have the same name in the database and are not the same index (D-130). The same code in every language.</summary>
    public const string DuplicateIndexName = "SPO1120";

    /// <summary>An index is on a column whose stored form the provider cannot compare, so it cannot index it (D-46, D-130). Thrown when the schema is first used on a connection. The same code in every language.</summary>
    public const string IndexNotSupported = "SPO1121";

    /// <summary>A subset of a model definition leaves out a class that one of its classes points at through a reference, a collection or a many-to-many association (D-113). The same code in every language.</summary>
    public const string SubsetNotClosed = "SPO1128";

    /// <summary>A data layer name that the factory does not have (D-113). The message names it and lists the named layers. The same code in every language.</summary>
    public const string UnknownDataLayer = "SPO1129";

    /// <summary>The reason of a system ObjectSpace is empty, or longer than 200 characters, after control characters are removed and it is trimmed. The same code in every language.</summary>
    public const string SystemReasonInvalid = "SPO1130";

    /// <summary>A system ObjectSpace was asked for on a data layer whose option <c>AllowSystemObjectSpace</c> is false. The same code in every language.</summary>
    public const string SystemObjectSpaceNotAllowed = "SPO1131";

    /// <summary>A data layer could not open or activate its database; the driver's exception is the inner exception. The message names the layer and the setting, never any part of the connection string. The same code in every language.</summary>
    public const string DataLayerOpenFailed = "SPO1132";

    /// <summary>A data layer chose a provider by a key no provider package registered; the message lists the registered keys. The same code in every language.</summary>
    public const string UnknownProviderKey = "SPO1133";

    /// <summary>Two provider factories of different types were registered under one key. The same code in every language.</summary>
    public const string ProviderKeyConflict = "SPO1134";

    /// <summary>A provider factory was given a setting it does not know, or a value it cannot read; the message names the key, never the value. The same code in every language.</summary>
    public const string ProviderSettingInvalid = "SPO1135";

    /// <summary><see cref="Migrations.SpoMigrationScaffoldResult.WriteFiles"/> on a migration scaffold with a change it cannot express, or invalid mappings for entity scaffolding. No file is written. The same code in every language.</summary>
    public const string ScaffoldRefused = "SPO1142";

    /// <summary>The previous snapshot given to the migration scaffolder cannot be read, is inconsistent, or holds a name that is not a valid identifier (card P1.F9.4b). The same code in every language.</summary>
    public const string ScaffoldSnapshotInvalid = "SPO1143";

    /// <summary>
    /// Tenant mode with migrations the model cannot run (card P1.F10.3b-1, narrowed by card P1.F10.15): a module stream's baseline, raw
    /// SQL or tenant or company switch (its migrations are lifted into the tenant shape), module migrations with company mode on as well,
    /// or, on a provider that cannot switch tenant mode, any migration or baseline or the Migrate or RequireCurrent schema mode. The same
    /// code in every language.
    /// </summary>
    public const string TenantModeWithMigrations = "SPO1148";

    /// <summary>A source was registered for a class that is not a <c>[SpoNonPersistent]</c> class of the model's modules (card P1.F5b.11).</summary>
    public const string SourceNotNonPersistent = "SPO1322";

    /// <summary>A class with a source declares a restriction the library cannot apply to the source's objects (card P1.F5b.11).</summary>
    public const string SourceRestricted = "SPO1325";

    /// <summary>In tenant mode a property maps to the column name of the hidden tenant column (card P1.F10.3a). The same code in every language.</summary>
    public const string TenantColumnReserved = "SPO1149";

    /// <summary>
    /// In company mode a class that is not company-owned references a company-owned class (D-157, card P1.F10.5a-1): the form at
    /// activation, for classes the generator did not see together (it reports SPO0069). The same code in every language.
    /// </summary>
    public const string ReferenceToCompanyOwned = "SPO1156";

    /// <summary>
    /// In company mode a many-to-many association joins a company-owned class with one that is not (D-157, card P1.F10.5a-1): the form
    /// at activation, for classes the generator did not see together (it reports SPO0070). The same code in every language.
    /// </summary>
    public const string LinkAcrossCompanyOwnership = "SPO1157";

    /// <summary>
    /// In company mode a reference between two company-owned classes sets <c>ForeignKey = false</c>: without the foreign key nothing
    /// keeps a row and its target in one company. The same code in every language.
    /// </summary>
    public const string CompanyReferenceWithoutForeignKey = "SPO1647";

    /// <summary>A class is company-owned (<c>[SpoCompanyOwned]</c>) in a model without company mode (D-157, card P1.F10.5a-1). The same code in every language.</summary>
    public const string CompanyOwnedWithoutCompanyMode = "SPO1158";

    /// <summary>
    /// Temporary (card P1.F10.5a-1, D-157): company mode is not complete. Refused are company mode with migrations, a baseline or the
    /// Migrate or RequireCurrent schema mode, a scaffolded migration with a company-owned class (one that marks or unmarks it among them),
    /// and opening an ObjectSpace on a model in company mode. Cards P1.F10.5a-2 and P1.F10.5b retire it. Internal: never in a release.
    /// </summary>
    internal const string CompanyModeIncomplete = "SPO1159";

    /// <summary>
    /// A named global query filter of a class (<c>[SpoGlobalFilter]</c>, card P1.F10.7b, D-128) cannot be used: its property returned
    /// null or threw an error (the error is the inner exception), it was built for another class, or the class declares the name twice.
    /// The same code in every language.
    /// </summary>
    public const string GlobalFilterInvalid = "SPO1167";

    /// <summary>
    /// A row filter (a global query filter, a registered <c>ISpoQueryFilter</c> or a security rule's criteria) reads a field through a reference
    /// (<c>Category.Region</c>). A row filter may use only fields of its own class; reference paths work in queries. A global filter is refused at
    /// model activation, the others when the class is read. The same code in every language.
    /// </summary>
    public const string RowFilterPath = "SPO1649";

    /// <summary>
    /// The scope of a system ObjectSpace (<c>SpoTenantScope</c>, card P1.F10.10) does not fit the model: a tenant on a model without
    /// tenant mode, or companies on one without company mode. Nothing was created. The same code in every language.
    /// </summary>
    public const string SystemScopeInvalid = "SPO1171";

    /// <summary>
    /// The resolver of a data layer resolved at run time (card P1.F10.13) returned no target, or a target for another key than the one a
    /// call by key asked for. The message names the layer and the keys, never any part of a connection. The same code in every language.
    /// </summary>
    public const string ResolvedTargetInvalid = "SPO1173";

    /// <summary>
    /// A data layer resolved at run time (card P1.F10.13) already keeps <c>MaxResolvedLayers</c> targets activated, each with an open
    /// ObjectSpace, so it cannot activate a new key. The message names the layer, the new key and the limit. The same code in every language.
    /// </summary>
    public const string ResolvedLayersExhausted = "SPO1174";

    /// <summary>
    /// A call that works on one target was made without a target key on a data layer resolved at run time (a system ObjectSpace,
    /// <c>Migrate</c>, <c>Activate</c> with a layer name, <c>GetMigrationStatus</c>), or with a target key on a layer that is not resolved
    /// (card P1.F10.13). The message names the layer. The same code in every language.
    /// </summary>
    public const string TargetKeyMismatch = "SPO1175";

    /// <summary>
    /// A derived class was generated against another version of its parent than the one loaded (card P1.F2b.2, D-84): the parent's slot end or
    /// field numbers differ from what the derived assembly recorded. The message names both classes. The same code in every language.
    /// </summary>
    public const string HierarchyParentChanged = "SPO1184";

    /// <summary>
    /// The model or a module subset holds part of a hierarchy (card P1.F2b.2, D-84): a derived class without its parent or root, or a root
    /// without every derived class the definition knows. The message names the classes. The same code in every language.
    /// </summary>
    public const string HierarchyIncomplete = "SPO1185";

    /// <summary>
    /// A class of a hierarchy and its root differ in <c>[SpoCompanyOwned]</c> (card P1.F2b.10, D-84, D-156): the root decides for every class
    /// of its hierarchy, whose tables share its rows, and the generator gives a derived class the root's value. Only metadata written by hand
    /// can differ. The message names the class and its root. The same code in every language.
    /// </summary>
    public const string HierarchyCompanyOwnedDiffers = "SPO1192";

    /// <summary>
    /// Creating a missing PostgreSQL database failed because the login lacks the <c>create database</c> right (card P1.F12.17).
    /// The message names the right and the database name, never the connection string. The same code in every language.
    /// </summary>
    public const string DatabaseCreateDenied = "SPO1250";

    /// <summary>
    /// A missing PostgreSQL database was opened with an application-owned <c>NpgsqlDataSource</c> in <c>CreateOrCheck</c> or <c>Migrate</c>
    /// mode (D-59, card P1.F12.17): nothing was created because the application owns its database. The same code in every language.
    /// </summary>
    public const string ApplicationDatabaseNotCreated = "SPO1251";

    /// <summary>
    /// A property declares a collation (<c>[SpoCollation]</c>, D-154) that this process cannot provide: an unknown culture name, or any collation
    /// in a process with invariant globalization, where every culture would compare by code point (fail closed). The message names the table, the
    /// column and the name. The same code in every language.
    /// </summary>
    public const string CollationUnavailable = "SPO1232";

    /// <summary>
    /// A property declares a collation (<c>[SpoCollation]</c>, D-154) on a provider without FrankenSPO collations (a provider of the application; SQLite, PostgreSQL and SQL Server have them): the
    /// declared order and case rule could not be kept, so the model is refused. The message names the table, the column and the provider.
    /// The same code in every language.
    /// </summary>
    public const string CollationNotSupported = "SPO1233";

    /// <summary>
    /// A string property declares a collation (<c>[SpoCollation]</c>, card P1.F18.20, D-154) whose culture the provider has no native
    /// collation for: SQL Server maps a culture to one of its Windows collations from a fixed list, and a culture outside it is refused at
    /// activation instead of sorting in another language's order. The message names the table, the column, the culture and the provider.
    /// </summary>
    public const string CollationNoNative = "SPO1237";

    /// <summary>
    /// A personal-data property (<c>[SpoGdpr]</c>, D-93) has no single path to its data subject in the model: no path of at most three
    /// references, several paths, or a <c>SubjectVia</c> that selects none or several. The message names the classes. The same code in every language.
    /// </summary>
    public const string SubjectPathBroken = "SPO1312";

    /// <summary>
    /// A class has a protected property and a key the database generates (D-93): a protected value is bound to the row key, which is not
    /// known at insert. Give the class a key the application assigns. The same code in every language.
    /// </summary>
    public const string ProtectedGeneratedKey = "SPO1313";

    /// <summary>
    /// A class that belongs to an inheritance hierarchy has a protected property (D-93, card P1.F16.4): protected fields are not supported in a
    /// hierarchy yet, so the model is refused at activation. The same code in every language.
    /// </summary>
    public const string ProtectedInHierarchy = "SPO1336";

    /// <summary>One purpose (<c>[SpoGdpr(Purpose = ...)]</c>, card P1.F17.1, D-94) is declared with a different retention or legal basis on two fields: policy rows are keyed by purpose. The generator reports the same inside one assembly (SPO0176). The same code in every language.</summary>
    public const string PurposeConflict = "SPO1470";

    /// <summary>Two purposes of the model differ only by case (card P1.F17.1); they are compared exactly, so this is nearly always a typo. The generator reports the same inside one assembly (SPO0177). The same code in every language.</summary>
    public const string PurposeCaseClash = "SPO1471";

    /// <summary>The <c>RetentionFrom</c> of a protected field is not a stored, unprotected <c>DateOnly</c>, <c>DateTime</c> or <c>DateTimeOffset</c> field of its class (card P1.F17.1). The generator reports the same where it can see it (SPO0174). The same code in every language.</summary>
    public const string RetentionSourceInvalid = "SPO1472";

    /// <summary>A protected field has a purpose or a retention, names no <c>RetentionFrom</c> and its class has no <c>CreatedAt</c> (a lite object, card P1.F17.1). The generator reports the same (SPO0173). The same code in every language.</summary>
    public const string RetentionNeedsSource = "SPO1473";

    /// <summary>
    /// A delayed column of a class of an inheritance hierarchy has the name of a column of another class of the hierarchy that is not delayed (two own tables), so one read of
    /// the hierarchy could not leave out the one without the other (card P1.F5e.1, narrowed by card P1.F5e.5); refused at activation. The same code in every language.
    /// </summary>
    public const string DelayedInHierarchy = "SPO1452";

    /// <summary>An alias property (card P1.F5e.2a) whose expression cannot be built or does not match its declaration (hand-written metadata); refused at activation. The same code in every language.</summary>
    public const string AliasInvalid = "SPO1454";

    /// <summary>An alias reads a property that is not a plain stored one: missing, protected, delayed, a reference or a complex value (card P1.F5e.2a); refused at activation. The same code in every language.</summary>
    public const string AliasInputNotStored = "SPO1455";

    /// <summary>An alias has the name of a stored property or of another alias of its class (card P1.F5e.2a); refused at activation. The same code in every language.</summary>
    public const string AliasNameClash = "SPO1457";

    /// <summary>An alias uses <c>decimal</c> on a provider whose stored decimal format is not exact for SQL arithmetic (card P1.F5e.2b, D-83, D-46); refused at activation. The same code in every language.</summary>
    public const string AliasDecimalNotExact = "SPO1459";

    /// <summary>A delayed property whose getter does not load the value (hand-written metadata): nothing could load it, so the model is refused at activation. The same code in every language.</summary>
    public const string DelayedNotGuarded = "SPO1453";

    /// <summary>
    /// The definition of a view cannot be translated (card P1.F19.2, D-100): it uses an operator a view does not allow (ordering, paging, a result
    /// such as <c>First</c> or <c>Count</c>, a join, the mean of a decimal), something outside the query subset, a protected field, or a column
    /// that cannot be the view's <c>Id</c>. The message names the view and the operator, never SQL. The same code in every language.
    /// </summary>
    public const string ViewDefinitionNotSupported = "SPO1337";

    /// <summary>A view reads itself through other views (card P1.F19.2): views are created from the inside out, so a cycle has no order. The same code in every language.</summary>
    public const string ViewCycle = "SPO1338";

    /// <summary>
    /// A view reads a class with a tenant, company or global-filter restriction (card P1.F19.2): rules for views arrive with a later card, so the
    /// view is refused instead of leaving the restriction out. The same code in every language.
    /// </summary>
    public const string ViewSourceRestricted = "SPO1339";

    /// <summary>A view reads a class that is neither an entity nor a view of the model (card P1.F19.2). The same code in every language.</summary>
    public const string ViewSourceUnknown = "SPO1340";

    /// <summary>The provider renders no SQL, so the definition of a view cannot be translated (card P1.F19.2). The same code in every language.</summary>
    public const string ViewProviderCannotRender = "SPO1341";

    /// <summary>A grouped view over a company-owned entity does not include the company column (<c>SpoFilterContext.RowCompany</c>) in its group key and <c>Id</c> (card P1.F19.4, D-100). The same code in every language.</summary>
    public const string ViewGroupedCompanyMissing = "SPO1391";

    /// <summary>A view reads an entity or view from another migration stream without a declared stream dependency in <c>ISpoModule.DependsOnStreams</c> (card P1.F19.5b, D-100). The same code in every language.</summary>
    public const string ViewCrossStreamWithoutDependency = "SPO1392";

    /// <summary>
    /// A model has a protected property, or a call needs the tenant's keys, and the data layer has no tenant key provider (D-93, card P1.F16.3c): the
    /// layer fails closed instead of storing values it cannot protect. Give the layer <c>UseTenantKeys</c>. The same code in every language.
    /// </summary>
    public const string TenantKeysMissing = "SPO1333";

    /// <summary>
    /// The first root key of a tenant was asked for and the tenant has a root key or stored keys already (D-93, card P1.F16.3c): a root is never
    /// replaced silently, since the keys under the old one would be lost. The same code in every language.
    /// </summary>
    public const string TenantKeysExist = "SPO1334";

    /// <summary>
    /// A rotation of a tenant's root key was asked for with the key the tenant has already (D-93, card P1.F16.3b): nothing would change, and the caller most likely
    /// passed the wrong key. Nothing was changed. The same code in every language.
    /// </summary>
    public const string KeyRotationRefused = "SPO1420";

    /// <summary>
    /// A check of a data layer's database failed (card P1.F9.6, D-185): the server could not be reached, refused the connection, or did not
    /// answer within the check timeout. It is the error code of an availability result and event, never an exception; the result holds no
    /// connection string, host name or driver message. The same code in every language.
    /// </summary>
    public const string AvailabilityCheckFailed = "SPO1350";

    /// <summary>
    /// A generic host's start failed because the database of a data layer did not answer the first check and every retry (card P1.F9.6, D-185).
    /// The message names the layer and the number of retries only. The same code in every language.
    /// </summary>
    public const string DatabaseUnavailable = "SPO1351";

    /// <summary>
    /// The audit trail's <c>SealLag</c> is not longer than the model's lock wait (D-92, card P1.F15.1): an in-flight transaction could otherwise
    /// commit after the sealer moved past its timestamp. Increase <c>SealLag</c> or shorten <c>UseLockWait</c>. The same code in every language.
    /// </summary>
    public const string AuditSealLagTooShort = "SPO1380";

    /// <summary>
    /// A model with audit tables has no tenant key provider and did not explicitly call <c>NoSeals()</c> (D-92, card P1.F15.13):
    /// tamper-evident sealing requires a key provider, or an explicit opt-out via <c>UseAudit(..., a =&gt; a.NoSeals())</c>. The same code in every language.
    /// </summary>
    public const string AuditSealKeysRequired = "SPO1387";

    /// <summary>
    /// A class has a key the database generates (<c>[SpoDatabaseKey]</c>, D-135) and the provider cannot create one: SQL Server does not yet.
    /// The message names the class and the provider. Experimental (D-64).
    /// </summary>
    public const string DatabaseKeyNotSupported = "SPO1491";

    /// <summary>
    /// A class has a key the database generates (D-135) in a model in tenant mode on SQLite: the key of the table is the tenant column and
    /// <c>Id</c>, and SQLite generates a value only for a column that is the whole key. The message names the class and the provider.
    /// Experimental (D-64).
    /// </summary>
    public const string DatabaseKeyInTenantMode = "SPO1492";

    /// <summary>
    /// A class has a legacy delete marker (<c>[SpoLegacyColumns]</c> or <c>UseLegacyColumns</c>, D-135) and the provider cannot read and
    /// write one: SQL Server does not yet. The message names the class and the provider. Experimental (D-64).
    /// </summary>
    public const string DeleteMarkerNotSupported = "SPO1502";

    /// <summary>A file store value is used that no store is registered for (D-90, card P1.F5d.3).</summary>
    public const string FileStoreNotRegistered = "SPO1609";

    /// <summary>A file store value is registered twice (D-90, card P1.F5d.3).</summary>
    public const string FileStoreRegisteredTwice = "SPO1610";

    /// <summary>Two file stores have one name (D-90, card P1.F5d.3).</summary>
    public const string FileStoreNameTaken = "SPO1611";

    /// <summary>A file store name is empty, longer than 64 characters or has spaces around it (D-90, card P1.F5d.3).</summary>
    public const string FileStoreNameInvalid = "SPO1612";

    /// <summary>File stores are registered and none is the default (D-90, card P1.F5d.3).</summary>
    public const string FileStoreDefaultMissing = "SPO1613";

    /// <summary>A <c>[SpoFileLimit]</c> is wider than a limit of the model (D-90, card P1.F5d.3).</summary>
    public const string FileLimitWidens = "SPO1620";

    /// <summary>A file attribute stands on a property that is no reference to a file (D-90, card P1.F5d.3).</summary>
    public const string FileDeclarationMisplaced = "SPO1621";

    /// <summary>A <c>[SpoFileLimit]</c> holds a size or a type that cannot be read (D-90, card P1.F5d.3).</summary>
    public const string FileLimitInvalid = "SPO1622";

    /// <summary>The folders of two file stores, or of a store and staging, lie in one another (D-90, card P1.F5d.5a).</summary>
    public const string FileFoldersNest = "SPO1623";

    /// <summary>A folder under the root of a file-system store is a link that leads out of it (D-90, card P1.F5d.5a).</summary>
    public const string FileFolderLinksOut = "SPO1624";

    /// <summary>In company mode a class that is not company-owned has files while a company-owned class has files too: the file tables are company-owned for all owners or none (D-90, card P1.F5d.12).</summary>
    public const string FileOwnerCompanyOwned = "SPO1629";

    /// <summary>A class with a global query filter has a file property or attachments: the filter would not restrict its files (D-90, card P1.F5d.8).</summary>
    public const string FileOwnerFiltered = "SPO1630";

    /// <summary>
    /// An aggregated association joins a class whose soft delete is a legacy marker with a class whose soft delete is the standard columns
    /// (D-135, D-83): a restore of the owner could not find what it deleted. Give both the same form. Experimental (D-64).
    /// </summary>
    public const string DeleteMarkerMixedAggregation = "SPO1503";

    /// <summary>
    /// A class has a legacy lock counter (<c>[SpoLegacyColumns]</c> or <c>UseLegacyColumns</c>, D-135) and the provider cannot read and
    /// check one: SQL Server does not yet. The message names the class and the provider. Experimental (D-64).
    /// </summary>
    public const string LockCounterNotSupported = "SPO1504";

    /// <summary>A class with a key the database generates has a file property or attachments: the owner of a file is its key, which does not exist yet (D-90, card P1.F5d.1b).</summary>
    public const string FileOwnerDatabaseKey = "SPO1632";

    /// <summary>
    /// A class has a column the database fills (<c>[SpoDatabaseValue]</c>, D-135) and the provider cannot leave it out of its inserts: SQL
    /// Server does not yet. The message names the class and the provider. Experimental (D-64).
    /// </summary>
    public const string DatabaseValueNotSupported = "SPO1507";

    /// <summary>
    /// A class of a hierarchy with a legacy type column (D-118 (1)) has no row in the type table, and the table's id column has no generator, so
    /// FrankenSPO cannot add one: add the row by hand. The message names the table. Experimental (D-64).
    /// </summary>
    public const string TypeTableWithoutGenerator = "SPO1508";

    /// <summary>
    /// A hierarchy with a legacy type column cannot be activated: two of its classes have the same type name, or a class of it is a data subject
    /// or has a protected property, which are not supported with such a column. The message names the class. Experimental (D-64).
    /// </summary>
    public const string LegacyTypeColumnNotSupported = "SPO1509";

    /// <summary>A column has a missing or invalid declared default for the bound provider (D-184).</summary>
    public const string ColumnDefaultInvalid = "SPO1510";

    internal SpoModelException(string code, string message) : base(message) => Code = code;

    internal SpoModelException(string code, string message, Exception innerException) : base(message, innerException) => Code = code;

    /// <summary>The stable error code, one of the constants on this type.</summary>
    public string Code { get; }
}
