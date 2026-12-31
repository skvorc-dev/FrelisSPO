using System.Linq.Expressions;
using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Data;
using Frelis.SPO.Core.Migrations;
using Frelis.SPO.Core.ObjectSpace;
using Frelis.SPO.Core.Query;
using Frelis.SPO.Core.Schema;
using Frelis.SPO.Core.Resources;

namespace Frelis.SPO.Core.Model;

/// <summary>An activated model: the entities and schema that passed activation against a provider.</summary>
/// <remarks>Created only by <see cref="SpoModelBuilder.Build"/>. It opens ObjectSpaces; it exposes no query surface yet.</remarks>
public sealed partial class SpoModel
{
    private readonly ISpoProvider provider;
    private readonly SchemaModel schema;
    private readonly SpoSchemaMode schemaMode;
    private readonly SpoNamingConvention namingConvention;

    internal SpoNamingConvention NamingConvention => namingConvention;
    private readonly Dictionary<string, EntityInfo> byName;
    private readonly SpoDateTimeFormat dateTimeFormat;

    // Schemas already checked. By default the key is the database's identity and the mode (D-122): the first open of a database runs
    // the full check and later opens run no schema statement. With CheckSchemaOnEveryOpen the key is the provider's schema token and the
    // mode (ISpoSchemaToken, D-117), read at every open. Bounded so that a host with very many databases cannot grow it without limit;
    // clearing it only means the next opens check again.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<(string Database, SpoSchemaMode Mode), ExistingColumnMap?> checkedSchemas = new();
    private const int MaxCheckedSchemas = 4096;

    /// <summary>The number of databases (or, with the per-open check, schema tokens) this model has checked; for the tests.</summary>
    internal int CheckedSchemaCount => checkedSchemas.Count;

    /// <summary>The trace set with <see cref="SpoModelBuilder.UseTrace"/>, behind its guard; null without one.</summary>
    internal Diagnostics.SpoTraceSink? Trace { get; init; }

    // Before the schema check, so the statements that create the tables are traced too. A connection that is not a provider's own
    // (a test wrapper) is simply not traced.
    // Card P1.F23.2: a scope also exists, without a trace, while a listener samples the span source, so statement spans and the tags of the operation span are fed.
    private void AttachTrace(ISpoConnection connection)
    {
        if (connection is Diagnostics.ISpoTracedConnection traced)
        {
            var listened = Diagnostics.SpoActivities.Source.HasListeners();
            if (Trace is { } sink)
                traced.Trace = new Diagnostics.SpoTraceScope(sink, Provider.Name, listened && StatementSpansOn, DataLayerName, Redaction);
            else if (listened || Diagnostics.SpoMetrics.TimesStatements)
                traced.Trace = new Diagnostics.SpoTraceScope(Diagnostics.SpoActivities.InactiveSink, Provider.Name, listened && StatementSpansOn, DataLayerName, Redaction);
        }
        WarnAboutUnwrappedRoots();
        WarnAboutParameterValues();
    }

    /// <summary>Whether the layer switched parameter values on (card P1.F23.4, D-190).</summary>
    internal bool LogsParameterValues { get; init; }

    private Diagnostics.ValueRedaction? redaction;

    /// <summary>What shows a statement's parameter values, redacted; null while the layer did not switch them on. A race only builds the same twice.</summary>
    internal Diagnostics.ValueRedaction? Redaction => LogsParameterValues ? redaction ??= new(Dialect) : null;

    private int warnedAboutValues;

    // Card P1.F23.4: a layer that logs values says so once.
    private void WarnAboutParameterValues()
    {
        if (LogsParameterValues && Trace is { } sink && Interlocked.Exchange(ref warnedAboutValues, 1) == 0)
            sink.Message(Diagnostics.SpoTraceEvent.ParameterValuesLogged, CoreMessages.TraceParameterValuesLogged(DataLayerName ?? CoreMessages.DefaultDataLayer));
    }

    /// <summary>How the layer asked for statement spans (card P1.F23.2).</summary>
    internal Diagnostics.SpoStatementSpans StatementSpans { get; init; }

    // Auto: SQLite's driver emits no spans of its own, the others' drivers do.
    private bool StatementSpansOn => StatementSpans switch
    {
        Diagnostics.SpoStatementSpans.On => true,
        Diagnostics.SpoStatementSpans.Off => false,
        _ => string.Equals(Provider.Name, "SQLite", StringComparison.Ordinal),
    };

    private int warnedAboutRoots;

    // Card P1.F16.3c: roots stored in the database without a server key are readable from a copy of the database: said once per start.
    private void WarnAboutUnwrappedRoots()
    {
        if (TenantKeys is { StoresUnwrappedRoots: true } && Trace is { } sink && Interlocked.Exchange(ref warnedAboutRoots, 1) == 0)
            sink.Message(Diagnostics.SpoTraceEvent.TenantKeysUnprotected, CoreMessages.TraceTenantKeysUnprotected);
    }

    /// <summary>The chain of tenant keys of a model with protected fields and a key provider (card P1.F16.3c), or null.</summary>
    internal Protection.KeyChain? TenantKeys { get; init; }

    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<ISpoConnection, Protection.KeyChain> isolatedKeys = [];

    /// <summary>
    /// The key chain for work on <paramref name="connection"/>: the model's, or in the application's own transaction one of that connection alone
    /// (<see cref="Protection.KeyChain.Isolated"/>), because what is made or read there exists for others only once the application commits.
    /// </summary>
    internal Protection.KeyChain? KeysFor(ISpoConnection? connection) =>
        TenantKeys is { } keys && connection is Data.IApplicationTransactionConnection { InApplicationTransaction: true }
            ? isolatedKeys.GetValue(connection, _ => keys.Isolated())
            : TenantKeys;

    /// <summary>Zeroes the keys <see cref="KeysFor"/> kept for a connection that is done.</summary>
    internal void ForgetKeysOf(ISpoConnection connection)
    {
        if (isolatedKeys.TryGetValue(connection, out var keys))
        {
            isolatedKeys.Remove(connection);
            keys.Dispose();
        }
    }

    /// <summary>Whether a protected personal-data value must have a data subject at save (D-93, card P1.F16.4); <c>UsePersonalData(o =&gt; o.SubjectRequired(false))</c> turns it off.</summary>
    internal bool SubjectRequired { get; init; } = true;

    /// <summary>The model-wide default audit level (D-92, card P1.F15.1).</summary>
    internal Frelis.SPO.Abstractions.Audit.SpoAuditLevel AuditLevel { get; init; }

    /// <summary>The model-wide audit options (D-92, card P1.F15.1).</summary>
    internal SpoModelDefinition.AuditSettings AuditOptions { get; init; } = SpoModelDefinition.AuditSettings.Default;

    internal SchemaTable? AuditTable { get; init; }
    internal SchemaTable? AuditValueTable { get; init; }
    internal SchemaTable? AuditSealTable { get; init; }
    internal SchemaTable? AuditReadTable { get; init; }
    internal SchemaTable? AuditReadKeyTable { get; init; }

    /// <summary>Buffered read-audit channel when <see cref="AuditOptions"/> uses <see cref="Frelis.SPO.Abstractions.Audit.SpoAuditFailure.Log"/> (card P1.F15.9).</summary>
    internal Audit.ReadAuditChannel? ReadAuditChannel { get; set; }

    /// <summary>The effective audit level of <paramref name="entity"/> (class override over model default, never below Basic).</summary>
    internal Frelis.SPO.Abstractions.Audit.SpoAuditLevel ResolveAuditLevel(EntityMetadata entity) => Audit.AuditResolution.ResolveLevel(entity, AuditLevel);

    private (Guid Id, byte[] Key)? fallbackAuditKey;

    /// <summary>
    /// Ephemeral per-model audit key used for <c>Mask</c> and <c>Hash</c> treatments when no <see cref="TenantKeys"/> provider is configured.
    /// </summary>
    internal (Guid Id, byte[] Key) GetFallbackAuditKey()
    {
        if (fallbackAuditKey is { } existing)
            return existing;
        var key = new byte[Frelis.SPO.Core.Protection.ValueCodec.KeyLength];
        System.Security.Cryptography.RandomNumberGenerator.Fill(key);
        var created = (SpoGuid.NewVersion7(TimeProvider), key);
        fallbackAuditKey ??= created;
        return fallbackAuditKey.Value;
    }

    /// <summary>What encrypts and decrypts the protected values of this model, with the counters of the tests (card P1.F16.4).</summary>
    internal Protection.ProtectionRuntime Protection { get; } = new();

    /// <summary>Whether a class of the model has a protected property.</summary>
    internal bool HasProtectedFields { get; }

    /// <summary>Whether a class of the model has a file property whose file's content is encrypted (card P1.F5d.11).</summary>
    internal bool HasProtectedContent { get; }

    /// <summary>The table <c>spo_tenant_keys</c> of a model that has the key table (card P1.F16.3c), or null.</summary>
    internal SchemaTable? TenantKeyTable { get; init; }

    /// <summary>The table <c>spo_retention_policy</c> of a model with protected fields or data subjects (card P1.F17.2), or null.</summary>
    internal SchemaTable? RetentionPolicyTable { get; init; }

    /// <summary>The table <c>spo_subject_state</c> of a model with protected fields or data subjects (card P1.F17.2), or null.</summary>
    internal SchemaTable? SubjectStateTable { get; init; }

    private PersonalData.SubjectStateCache? subjectStateCache;

    internal PersonalData.SubjectStateCache SubjectStateCache =>
        subjectStateCache ??= new PersonalData.SubjectStateCache(TimeProvider);

    /// <summary>True when the model was built with <see cref="SpoModelBuilder.CheckSchemaOnEveryOpen"/>.</summary>
    internal bool CheckSchemaOnEveryOpen { get; init; }

    /// <summary>True when the model was built with <see cref="SpoModelBuilder.UseExplicitLoading"/>: reading an unloaded reference or collection never loads it.</summary>
    internal bool ExplicitLoading { get; init; }

    /// <summary>The query filters of the data layer (card P1.F10.7), ANDed; empty without any.</summary>
    internal IReadOnlyList<ISpoQueryFilter> QueryFilters { get; init; } = SpoModelDefinition.Settings.NoQueryFilters;

    internal static readonly IReadOnlyDictionary<string, Query.BoundQueryFunction> NoQueryFunctions =
        new Dictionary<string, Query.BoundQueryFunction>(StringComparer.OrdinalIgnoreCase);

    internal IReadOnlyDictionary<string, Query.BoundQueryFunction> QueryFunctions { get; init; } = NoQueryFunctions;

    /// <summary>The sources of non-persistent classes by class name (card P1.F5b.11).</summary>
    internal IReadOnlyDictionary<string, ObjectSpace.NonPersistentSource> NonPersistentSources { get; init; } = SpoModelDefinition.Settings.NoNonPersistentSources;

    /// <summary>The write gates of the data layer (card P1.F10.8), which all have to allow; empty without any.</summary>
    internal IReadOnlyList<ISpoWriteGate> WriteGates { get; init; } = SpoModelDefinition.Settings.NoWriteGates;

    /// <summary>The internal invariant gates that also validate system writes.</summary>
    internal IReadOnlyList<ISpoWriteGate> SystemWriteGates { get; init; } = SpoModelDefinition.Settings.NoWriteGates;

    /// <summary>The field accesses of the data layer (card P1.F10.9), which all have to grant; empty without any.</summary>
    internal IReadOnlyList<ISpoFieldAccess> FieldAccess { get; init; } = SpoModelDefinition.Settings.NoFieldAccess;

    /// <summary>The audit permission check of the data layer (card P1.F15.6), or null (fail closed).</summary>
    internal Frelis.SPO.Abstractions.Audit.ISpoAuditAccess? AuditAccess { get; init; }

    /// <summary>The security-change sinks of the data layer (card P1.F10.10); empty without any.</summary>
    internal IReadOnlyList<Sql.IRawReadObserver> RawReadObservers { get; init; } = SpoModelDefinition.Settings.NoRawReadObservers;

    internal IReadOnlyList<ISpoServerChangeSink> ServerChangeSinks { get; init; } = SpoModelDefinition.Settings.NoServerChangeSinks;

    internal IReadOnlyList<ISpoSecurityChangeSink> SecurityChangeSinks { get; init; } = SpoModelDefinition.Settings.NoSecurityChangeSinks;

    /// <summary>The security package's check of contexts (card P1.F14.2, D-177); null without <c>UseSecurity</c>, and then no context is looked at.</summary>
    internal ISpoContextAdmission? ContextAdmission { get; init; }

    /// <summary>The name of the data layer that owns this model; null for the default layer (card P1.F14.5: security data lives in the default layer).</summary>
    internal string? DataLayerName { get; init; }

    /// <summary>
    /// With security on, refuses a context its security service did not seal (SPO1295), before any connection is opened or any statement
    /// runs. A system ObjectSpace has its own context and is not asked; a model without security never asks.
    /// </summary>
    internal void AdmitContext(ISpoExecutionContext? context)
    {
        if (ContextAdmission is { } admission && !(context is not null && admission.Admits(context)))
            throw new SpoExecutionContextException(SpoExecutionContextKind.NotSealed);
    }

    /// <summary>Tenant mode: every ObjectSpace needs a context with a tenant (P1.F10.1); the mode itself arrives with P1.F10.3a.</summary>
    internal bool TenantMode { get; init; }

    /// <summary>Company mode: every ObjectSpace needs a context with a current company among the active ones (P1.F10.1); the mode arrives with P1.F10.5.</summary>
    internal bool CompanyMode { get; init; }

    // A provider option that only makes sense with the per-open check (the PostgreSQL schema change counter) turns it on as well.
    private bool ChecksAtEveryOpen => CheckSchemaOnEveryOpen || provider is ISchemaCheckOnEveryOpen { CheckSchemaOnEveryOpen: true };

    /// <summary>The schema of the model, including its migration history (MG-03); internal for the conformance tests.</summary>
    internal SchemaModel Schema => schema;


    internal StreamSnapshot Snapshot { get; set; } = new("app", []);

    internal IReadOnlyList<string> Streams { get; init; } = ["app"];

    /// <summary>The model's schema snapshot as canonical JSON: the exact text <see cref="SpoBaselineRegistration"/> expects (D-68, MG-12).</summary>
    /// <param name="stream">The stream, or null for the application's stream <c>app</c> (for a model bound from a subset, which has none, its last stream).</param>
    /// <returns>The canonical JSON of the whole model's schema, without any application table prefix, labelled with the stream, with the tenant
    /// and company mode when they are on.</returns>
    /// <exception cref="ArgumentException"><paramref name="stream"/> is not a stream of this model.</exception>
    /// <remarks>
    /// Experimental (D-64). Export it once, at the version you baseline, and commit it as a file or a constant; do not export it at run time,
    /// or the baseline would always match. Until entities belong to streams, every stream's snapshot is the whole model.
    /// </remarks>
    public string ExportSchemaSnapshot(string? stream = null)
    {
        RefuseOnClientModel();
        // A model bound from a subset has no application stream (D-113): its last stream is its last module's.
        var id = stream ?? (Streams.Contains("app", StringComparer.Ordinal) ? "app" : Streams[^1]);
        if (!Streams.Contains(id, StringComparer.Ordinal))
            throw new ArgumentException("The model has no such stream.", nameof(stream));
        // Card P1.F10.21: with the modes, so a baseline adopts the tenant and company shape and the scaffolder writes no switch. Each flag is
        // written only when on, so the export of a model without the modes is what it was before.
        return System.Text.Encoding.UTF8.GetString(StreamSnapshotCodec.Write(new StreamSnapshot(id, Snapshot.Entities, Snapshot.Links)
        {
            TenantMode = Snapshot.TenantMode,
            CompanyMode = Snapshot.CompanyMode,
        }));
    }

    /// <summary>Whether a class of the model asks for a row lock in front of its server saving hook (D-86); a commit of a model without one pays nothing.</summary>
    internal bool HasServerHookLocks { get; }

    /// <summary>The lock wait of a model that sets none (D-86).</summary>
    internal static readonly TimeSpan DefaultLockWait = TimeSpan.FromSeconds(10);

    /// <summary>The default of <see cref="BulkAuditRowLimit"/>.</summary>
    internal const int DefaultBulkAuditRowLimit = 10_000;

    /// <summary>The most rows one <c>ExecuteUpdate</c> or <c>ExecuteDelete</c> may change (D-137, card P1.F22.3).</summary>
    internal int BulkAuditRowLimit { get; init; } = DefaultBulkAuditRowLimit;

    /// <summary>The default of <see cref="MaxPageSize"/>.</summary>
    internal const int DefaultMaxPageSize = 1000;

    /// <summary>The largest page size <c>ToPage</c> accepts (card P1.F18.3).</summary>
    internal int MaxPageSize { get; init; } = DefaultMaxPageSize;

    /// <summary>The model-wide switches and names of the base classes (D-52, D-77): the model fingerprint resolves each entity's soft delete and versioning with them.</summary>
    internal SpoBaseObjectOptions BaseObjectOptions { get; }

    /// <summary>The keys that sign and check <c>ToPageAfter</c> cursors (card P1.F18.4); the process's own random key without configured ones.</summary>
    internal Query.CursorKeyRing CursorKeys { get; init; } = Query.CursorKeyRing.Process;

    /// <summary>How long a transaction of this model waits for a lock another connection holds (D-86).</summary>
    internal TimeSpan LockWait { get; init; } = DefaultLockWait;

    /// <summary>The checked migrations in application order (MG-04); nothing applies them yet.</summary>
    internal MigrationPlan MigrationPlan { get; init; } = MigrationPlan.Empty;

    internal SpoModel(CompiledModel compiled, SchemaModel schema, ISpoProvider provider, TimeProvider timeProvider, SpoSchemaMode schemaMode, SpoNamingConvention namingConvention,
        SpoBaseObjectOptions baseObject, SpoDateTimeFormat dateTimeFormat, IReadOnlyList<EntityInfo>? nonPersistent = null)
    {
        this.provider = provider;
        statementCache = new(() => StatementCacheSize > 0 ? new Sql.SpoStatementCache(StatementCacheSize) : null);
        this.schema = schema;
        this.schemaMode = schemaMode;
        this.namingConvention = namingConvention;
        this.dateTimeFormat = dateTimeFormat;
        BaseObjectOptions = baseObject;
        TimeProvider = timeProvider;
        Entities = compiled.Entities;
        foreach (var entity in compiled.Entities)
            Hooks |= entity.Hooks;
        // SchemaBuilder emits one table per root and per own-table class, in entity order; a parent-table class shares the table of an ancestor.
        var map = SchemaBuilder.TableMap.Of(compiled.Entities);
        var rootsWithDerived = map.RootsWithDerived(compiled.Entities);
        // D-84, card P1.F2b.4: a class of a hierarchy (a root with derived classes included) knows each of its tables, root first; any other
        // class has its one table.
        var descendants = Descendants(compiled.Entities);
        var inHierarchy = compiled.Entities.Select((entity, i) => entity.Hierarchy is not null || rootsWithDerived.Contains(entity.Id)).ToArray();
        var levelsOf = compiled.Entities.Select((_, i) => inHierarchy[i] ? ObjectSpace.HierarchyWritePlan.Levels(compiled.Entities, i, map) : null).ToArray();
        // Card P1.F20.7: the ids of a legacy type column belong to this bound model, so to its data layer, never to the compiled one.
        var legacyTypes = compiled.Entities.Where(static e => e.Hierarchy is null && e.LegacyTypeColumn is not null)
            .ToDictionary(static e => e.Id, static e => new Abstractions.Query.SpoLegacyTypeIds(e.Id.Value, e.LegacyTypeColumn!)); // Safe: filtered on the column.
        byName = compiled.Entities
            .Select((entity, i) => !inHierarchy[i]
                ? new EntityInfo(entity, ObjectSpace.RowScope.View(schema.Tables[map.Own[i]]), baseObject, namingConvention)
                : EntityInfo.ForHierarchy(entity, compiled.Entities[map.RootEntity[i]],
                    [.. levelsOf[i]!.Select(l => (ObjectSpace.RowScope.View(schema.Tables[l.Table]), l.FieldNumbers))],
                    baseObject, namingConvention, entity.Hierarchy is null ? null : descendants[i],
                    [.. DescendantTables(compiled.Entities, i, levelsOf).Select(t => ObjectSpace.RowScope.View(schema.Tables[t]))],
                    legacyTypes.GetValueOrDefault(compiled.Entities[map.RootEntity[i]].Id)))
            .ToDictionary(info => info.Metadata.ClrName, StringComparer.Ordinal);
        LegacyTypeHierarchies = [.. compiled.Entities.Where(e => legacyTypes.ContainsKey(e.Id)).Select(root => LegacyHierarchy(root, legacyTypes[root.Id]))];
        // Card P1.F5d.4: the content classes have their tables and nothing else; no lookup and no list of the model gives them out.
        var contents = new Dictionary<Guid, ObjectSpace.EntityInfo>();
        foreach (var (file, content) in Files.FilesModule.ContentClasses)
            if (byName.Values.FirstOrDefault(info => info.Metadata.Id == content) is { } held)
            {
                held.IsContentStorage = true;
                contents[file.Value] = held;
            }
        FileContents = contents;
        // Card P1.F5d.10: so have the tables of unclaimed uploads.
        var rows = byName.Values.FirstOrDefault(static info => info.Metadata.Id == Abstractions.Files.SpoFileUpload.SpoMetadata.Id);
        var parts = byName.Values.FirstOrDefault(static info => info.Metadata.Id == Abstractions.Files.SpoFileUploadPiece.SpoMetadata.Id);
        if (rows is not null && parts is not null)
        {
            rows.IsContentStorage = parts.IsContentStorage = true;
            FileUploads = (rows, parts);
        }
        if (contents.Count > 0 || FileUploads is not null)
            Entities = [.. Entities.Where(e => !byName.Values.Any(held => held.IsContentStorage && held.Metadata.Id == e.Id))];
        // D-93, card P1.F16.4: a protected column knows the path to its data subject.
        foreach (var info in byName.Values)
            if (info.HasProtected)
            {
                info.BindSubjectPaths(compiled.SubjectPaths);
                HasProtectedFields = true;
            }
        // Card P1.F5d.11: so does a file property whose file's content is encrypted.
        foreach (var info in byName.Values)
            if (info.BindProtectedFiles(compiled.SubjectPaths))
                HasProtectedContent = true;
        if (HasProtectedContent)
            foreach (var info in byName.Values)
                if (Files.FileOwnership.IsFile(info.Metadata.Hierarchy?.RootId ?? info.Metadata.Id))
                    info.ProtectedFileNameColumn = info.FindColumnByNumber(Files.FilesModule.FileNameNumber);
        // Card P1.F5b.4: a non-persistent class has no table in the schema; its EntityInfo reads a private table made only to describe its
        // slots. Entities, byTable, referrers and every statement of the model never see it.
        if (nonPersistent is { Count: > 0 })
        {
            NonPersistentEntities = [.. nonPersistent.Select(static info => info.Metadata)];
            foreach (var info in nonPersistent)
            {
                byName.Add(info.Metadata.ClrName, info);
                Hooks |= info.Metadata.Hooks;
            }
        }
        // Card P1.F2b.5: the class of each type value a root table can hold, for the dispatch of a read row.
        byType = byName.Values.Where(static info => info.Levels is not null && !info.IsNonPersistent).ToDictionary(static info => info.Metadata.Id.Value);
        HasAggregated = byName.Values.Any(static info => info.HasAggregated);
        // D-180: a read of a class fills the references of the classes its rows can be of.
        FillsAtLoad = byName.Values.Any(static info => info.FillReferences.Length > 0);
        if (FillsAtLoad)
            foreach (var info in byName.Values)
                info.FillsAtLoad = ClassesOf(info).Any(static c => c.FillReferences.Length > 0);
        // Card P1.F5e.5: a query over a class of a hierarchy sees the aliases of the classes above it, and a read of whole rows of it leaves out the delayed
        // columns of every class its rows can be of.
        foreach (var info in byName.Values)
            if (info.Levels is not null && !info.IsNonPersistent)
                BindHierarchyMembers(info);
        CheckAliasesForProvider(provider);
        HasGlobalFilters = byName.Values.Any(static info => info.GlobalFilters.Count > 0);
        if (HasGlobalFilters)
            CheckGlobalFilters(provider);
        // Entities that share a table (a hierarchy) resolve to the first of them, the root's; the object space does not run on such a model yet.
        byTable = new Dictionary<SchemaTable, EntityInfo>(ReferenceEqualityComparer.Instance);
        // D-84: a real table of a hierarchy resolves to the class that owns it, the root's to the root; a class's view across its tables is no table.
        foreach (var info in byName.Values.Where(static i => !i.IsNonPersistent).OrderBy(static i => i.Metadata.Hierarchy is null ? 0 : 1))
        {
            if (info.Levels is { } levels)
            {
                byTable.TryAdd(levels[^1].Table.StoredTable ?? levels[^1].Table, info);
                // Card P1.F2b.6: the joined read of a class is that class's alone.
                if (info.Table.ReadAs is { Shape: not null } shape)
                    byTable.TryAdd(shape, info);
                // Card P1.F2b.10: the class's own view resolves to the class, so the seams ask for the class read, not for its root.
                byTable.TryAdd(info.Table, info);
            }
            else
                byTable.TryAdd(info.Table.StoredTable ?? info.Table, info);
        }
        HasServerHookLocks = compiled.Entities.Any(static entity => entity.ServerHookLock != Frelis.SPO.Abstractions.ObjectSpace.SpoLockMode.None);
        // D-87: the counter table is the model's last table when a class has a sequential property (SpoModelBuilder adds it).
        SequenceCounters = byName.Values.Any(static info => info.Sequentials.Count > 0 && !info.IsNonPersistent)
            && schema.Tables.Count > 0 && schema.Tables[^1].Name.EndsWith(SequenceTable.Name, StringComparison.Ordinal)
            ? schema.Tables[^1]
            : null;
    }

    /// <summary>The counter table of the sequential numbers (D-87), or null when no class of the model has a sequential property.</summary>
    internal SchemaTable? SequenceCounters { get; }

    /// <summary>The hierarchies with a legacy type column (card P1.F20.7).</summary>
    private IReadOnlyList<LegacyTypeHierarchy> LegacyTypeHierarchies { get; }

    private LegacyTypeHierarchy LegacyHierarchy(EntityMetadata root, Abstractions.Query.SpoLegacyTypeIds ids)
    {
        var classes = new List<(Guid Id, string Name, string Class)>();
        foreach (var info in byName.Values)
        {
            var entity = info.Metadata;
            if (entity.Id != root.Id && entity.Hierarchy?.RootId != root.Id)
                continue;
            var name = entity.Hierarchy?.TypeName ?? entity.TypeName ?? entity.ClrName;
            // The subject and protection paths read the type column as a Guid: not with this column.
            if (entity.IsDataSubject || info.HasProtected || classes.Exists(c => c.Name == name))
                throw new SpoModelException(SpoModelException.LegacyTypeColumnNotSupported, Resources.CoreMessages.ModelLegacyTypeColumnNotSupported(entity.ClrName));
            classes.Add((entity.Id.Value, name, entity.ClrName));
        }
        classes.Sort(static (a, b) => string.CompareOrdinal(a.Class, b.Class));
        ids.Names = classes.ToDictionary(static c => c.Id, static c => c.Name);
        return new LegacyTypeHierarchy(root.LegacyTypeColumn!, ids, classes); // Safe: only roots with the column are asked.
    }

    private async Task ReadLegacyTypesAsync(bool async, ISpoConnection connection, SpoSchemaMode mode, CancellationToken ct)
    {
        if (LegacyTypeHierarchies.Count == 0)
            return;
        var canAdd = mode is SpoSchemaMode.CreateOrCheck or SpoSchemaMode.Migrate && provider is Data.IDatabaseKeyProvider;
        foreach (var table in LegacyTypeHierarchies.GroupBy(static h => (h.Names.TypeTable, h.Names.IdColumn, h.Names.NameColumn)))
            await LegacyTypeTable.ReadAsync(async, connection, table.First().Names, table, canAdd, ct).ConfigureAwait(false);
    }

    private readonly Dictionary<Guid, EntityInfo> byType;

    // Card P1.F2b.6: the own tables of the classes below entity i that its own chain does not have, in schema order: a read of the class
    // LEFT JOINs them, since only the objects of those classes have a row there.
    private static IEnumerable<int> DescendantTables(IReadOnlyList<EntityMetadata> entities, int i, IReadOnlyList<IReadOnlyList<ObjectSpace.HierarchyWritePlan.Level>?> levelsOf)
    {
        var own = levelsOf[i]!.Select(static l => l.Table).ToHashSet();
        var found = new SortedSet<int>();
        for (var d = 0; d < entities.Count; d++)
            if (d != i && levelsOf[d] is { } levels && IsBelow(entities, d, i))
                foreach (var level in levels)
                    if (!own.Contains(level.Table))
                        found.Add(level.Table);
        return found;
    }

    private static bool IsBelow(IReadOnlyList<EntityMetadata> entities, int d, int ancestor)
    {
        for (var at = entities[d]; at.Hierarchy is { } h;)
        {
            if (h.ParentId == entities[ancestor].Id)
                return true;
            at = entities.First(e => e.Id == h.ParentId);
        }
        return false;
    }

    // Per entity: the entity ids of the class and every class below it in the model, sorted, so the type condition's text is fixed per class.
    private static Guid[][] Descendants(IReadOnlyList<EntityMetadata> entities)
    {
        var index = new Dictionary<EntityId, int>(entities.Count);
        for (var i = 0; i < entities.Count; i++)
            index[entities[i].Id] = i;
        var result = new List<Guid>[entities.Count];
        for (var i = 0; i < entities.Count; i++)
            result[i] = [];
        for (var i = 0; i < entities.Count; i++)
        {
            // Every class counts for itself and for each of its ancestors; CompiledModel has made sure the chain is complete.
            for (var at = i; ; at = index[entities[at].Hierarchy!.ParentId])
            {
                result[at].Add(entities[i].Id.Value);
                if (entities[at].Hierarchy is null)
                    break;
            }
        }
        return [.. result.Select(static list => list.Order().ToArray())];
    }

    /// <summary>
    /// The class and the row in its view's column order of a row that a read of <paramref name="asked"/>, a class of a hierarchy, returned in
    /// its root table's column order (D-84, card P1.F2b.5). The row's type column decides, never which columns hold values. Of the class's
    /// columns only its own are read, so the columns of another class stored in the same table are not looked at.
    /// </summary>
    /// <exception cref="ObjectSpace.SpoObjectSpaceException">The type is not a class of this model (SPO1188).</exception>
    /// <exception cref="Data.SpoValueException">A column of the row's class that its property cannot take as NULL holds NULL (SPO1075).</exception>
    /// <param name="asked">The class the read asked for.</param>
    /// <param name="row">The row in the read's column order.</param>
    /// <param name="grants">The field access of the read: a column it withholds is selected as NULL and not checked (card P1.F2b.10).</param>
    internal (EntityInfo Info, object?[] Row) ConcreteRow(EntityInfo asked, IReadOnlyList<object?> row, ObjectSpace.FieldGrants? grants = null)
    {
        var root = asked.Levels![0]; // Safe: only called for a class of a hierarchy.
        var stored = row[root.TypeColumn];
        var type = stored as Guid?;
        if (asked.LegacyTypes is { } legacy) // card P1.F20.7: the database's own id; NULL is the root class
            type = stored is null ? legacy.Root : stored is int number && legacy.TryTypeOf(number, out var known) ? known : null;
        if (type is not { } id || !byType.TryGetValue(id, out var concrete))
            throw new ObjectSpace.SpoObjectSpaceException(ObjectSpace.SpoObjectSpaceException.UnknownStoredType,
                Resources.CoreMessages.ObjectSpaceUnknownStoredType(root.Table.Name), asked.KeyOf(KeyRow(asked, row))) { EntityName = asked.Metadata.ClrName };
        var columns = rowMaps.GetOrAdd((asked, concrete), static key => RowMap(key.Asked, key.Concrete));
        var values = new object?[concrete.Table.Columns.Count];
        for (var j = 0; j < columns.Length; j++)
            if (columns[j] >= 0)
                values[columns[j]] = row[j];
        var denied = concrete.RequiredInNullable.Count == 0 ? null : grants?.Of(concrete)?.ReadDenied;
        foreach (var column in concrete.RequiredInNullable)
        {
            if (values[column] is null && denied?[column] != true)
            {
                var (table, name) = concrete.StoredName(column);
                throw Data.SpoValueException.NullInNotNull(table, name).For(concrete.Metadata.ClrName);
            }
        }
        return (concrete, values);
    }

    private readonly System.Collections.Concurrent.ConcurrentDictionary<(EntityInfo Asked, EntityInfo Concrete), int[]> rowMaps = new();

    // Per column of a read of the asked class (its root table, or the root joined with own tables, card P1.F2b.6): the column of the concrete
    // class's view it fills, or -1. A table is matched by name: each level of the read lists that table's columns without the key, in order.
    private static int[] RowMap(EntityInfo asked, EntityInfo concrete)
    {
        var read = asked.Table.ReadAs!; // Safe: every class of a hierarchy reads through its root's table.
        var map = Enumerable.Repeat(-1, read.Columns.Count).ToArray();
        var root = concrete.Levels![0].Columns; // Safe: the concrete class is a class of the same hierarchy.
        for (var j = 0; j < root.Length; j++)
            map[j] = root[j];
        if (read.Shape is not { } shape)
            return map;
        foreach (var level in concrete.Levels.Skip(1))
        {
            var at = -1;
            for (var k = 1; k < shape.Levels.Count && at < 0; k++)
                if (string.Equals(shape.Levels[k].Table.Name, level.Table.Name, StringComparison.Ordinal))
                    at = k;
            if (at < 0)
                continue; // a table the read left out: only a projection does, and it is not materialized
            var position = 0;
            for (var j = 0; j < level.Table.Columns.Count; j++)
            {
                if (level.Table.PrimaryKey.Contains(level.Table.Columns[j].Name, StringComparer.Ordinal))
                    continue;
                while (shape.LevelOfColumn[position] != at)
                    position++;
                map[position++] = level.Columns[j];
            }
        }
        return map;
    }

    // The asked class's view row of the key columns alone, for the key an error names.
    private static object?[] KeyRow(EntityInfo asked, IReadOnlyList<object?> row)
    {
        var columns = asked.Levels![0].Columns; // Safe: as above.
        var values = new object?[asked.Table.Columns.Count];
        for (var j = 0; j < columns.Length; j++)
            if (columns[j] >= 0 && asked.IsKeyColumn(columns[j]))
                values[columns[j]] = row[j];
        return values;
    }

    /// <summary>The class a stored type value names (D-84), or null when it names no class of this model.</summary>
    internal EntityInfo? ClassOfType(Guid type) => byType.GetValueOrDefault(type);

    /// <summary>
    /// The classes and field numbers that store a value in <paramref name="column"/> of <paramref name="table"/>, as a <c>SpoValueException</c>
    /// names them (card P1.F26.22): the class that owns the table first, then the others that share it (the classes of a hierarchy). A middle-tier
    /// server sends the entity id and field number of a value error instead of the names.
    /// </summary>
    internal IEnumerable<(EntityInfo Info, int Field)> StoredColumnOwners(string table, string column)
    {
        foreach (var owns in (bool[])[true, false])
            foreach (var info in byName.Values.Where(static i => !i.IsNonPersistent))
            {
                var own = info.Levels is { } levels ? levels[^1].Table.Name : info.Table.Name;
                if (string.Equals(own, table, StringComparison.Ordinal) != owns)
                    continue;
                for (var c = 0; c < info.ColumnProperties.Count; c++)
                    if (info.ColumnProperties[c] is { } property && info.StoredName(c) is var (t, n)
                        && string.Equals(t, table, StringComparison.Ordinal) && string.Equals(n, column, StringComparison.Ordinal))
                        yield return (info, property.Number);
            }
    }

    /// <summary>
    /// The entity id a sequential property counts under (D-87, card P1.F2b.10): that of the class that declares the property, so the
    /// classes below it share its numbering; a class outside a hierarchy counts under its own id.
    /// </summary>
    internal Guid CounterEntityOf(EntityInfo info, int fieldNumber)
    {
        var owner = info.Metadata;
        // Field numbers are unique in a hierarchy (SPO0080), so a parent that has the number declares it or inherits it.
        while (owner.Hierarchy is { } hierarchy && byType.TryGetValue(hierarchy.ParentId.Value, out var parent)
            && parent.Metadata.Properties.Any(p => p.Number == fieldNumber))
            owner = parent.Metadata;
        return owner.Id.Value;
    }

    private void BindHierarchyMembers(EntityInfo info)
    {
        var aliases = new List<AliasMetadata>(info.Metadata.Aliases);
        for (var above = info.Metadata.Hierarchy; above is not null && FindEntity(above.ParentId.Value) is { } parent; above = parent.Metadata.Hierarchy)
            aliases.AddRange(parent.Metadata.Aliases);
        if (aliases.Count != info.Metadata.Aliases.Count)
            info.Aliases = aliases;
        // Every class of the hierarchy: a read of the class selects every column of the root table, its siblings' parent-table columns too.
        var hierarchy = byType.Values.Where(other => string.Equals(other.Identity, info.Identity, StringComparison.Ordinal)).ToList();
        List<string>? delayed = null;
        foreach (var other in hierarchy)
            foreach (var name in other.DelayedColumnNames ?? [])
                if (!(delayed ??= []).Contains(name, StringComparer.Ordinal))
                    delayed.Add(name);
        info.ReadDelayedColumnNames = delayed;
        if (delayed is null)
            return;
        // The read selects NULL by column name: a column of the same name that is not delayed (an own table of a sibling class) would read as NULL too.
        foreach (var other in hierarchy)
            for (var column = 0; column < other.Table.Columns.Count; column++)
                if (other.Table.Columns[column].Name is var name && delayed.Contains(name, StringComparer.Ordinal) && other.PropertyAt(column) is { IsDelayed: false } plain)
                {
                    var holder = hierarchy.First(c => c.DelayedColumnNames?.Contains(name, StringComparer.Ordinal) == true);
                    var property = holder.PropertyAt(Array.Find(holder.Delayed, d => holder.Table.Columns[d].Name == name));
                    throw new SpoModelException(SpoModelException.DelayedInHierarchy,
                        CoreMessages.ModelDelayedInHierarchy(holder.Metadata.ClrName, property.ClrName, other.Metadata.ClrName + "." + plain.ClrName));
                }
    }

    // Card P1.F5e.2b (D-83, D-46): a decimal alias needs an exact SQL decimal representation (native numeric/decimal, or SQLite ScaledInteger).
    private void CheckAliasesForProvider(ISpoProvider provider)
    {
        if (provider is Remote.SpoRemoteProvider)
            return;
        var dialect = (provider as Sql.ISqlDialectProvider)?.Dialect;
        foreach (var info in byName.Values)
        {
            if (info.IsNonPersistent || !info.HasAliases)
                continue;
            foreach (var alias in info.Metadata.Aliases)
            {
                var lambda = info.Alias(alias.Name);
                if (dialect?.SupportsWiderScalarAliases != true && lambda is not null && AliasOperations.Contains(lambda.Body, IsWiderScalarAliasOperation))
                    throw new SpoModelException(SpoModelException.ProviderSettingInvalid,
                        CoreMessages.ModelProviderSettingInvalid(provider.Name, info.Metadata.ClrName + "." + alias.Name));
                if (lambda is not null && AliasOperations.Contains(lambda.Body, CollectionConditions.IsAliasAggregate))
                {
                    // A database can visit floating-point sum operands in a different order than the CLR collection.
                    if (dialect is null || AliasOperations.Contains(lambda.Body, IsFloatingPointChildSum))
                        throw new SpoModelException(SpoModelException.ProviderSettingInvalid,
                            CoreMessages.ModelProviderSettingInvalid(provider.Name, info.Metadata.ClrName + "." + alias.Name));
                    try
                    {
                        // Bind against the child's actual storage and association. An unrelated decimal column proves nothing about the total.
                        QueryTranslator.ExpandValueAliasStatic(info, dialect, alias.Name, lambda, FindEntity);
                    }
                    catch (SpoObjectSpaceException failure) when (failure.Code == SpoObjectSpaceException.AliasNotTranslated)
                    {
                        throw new SpoModelException(SpoModelException.ProviderSettingInvalid,
                            CoreMessages.ModelProviderSettingInvalid(provider.Name, info.Metadata.ClrName + "." + alias.Name));
                    }
                    continue;
                }
                if (dialect is null)
                    continue;
                var returnsDecimal = alias.Type == typeof(decimal) || alias.Type == typeof(decimal?);
                SchemaColumn? decimalCol = null;
                foreach (var input in alias.Inputs)
                    if (info.FindColumn(input) is var col && col >= 0 && info.Table.Columns[col].StorageType == SpoStorageType.Decimal)
                    {
                        decimalCol = info.Table.Columns[col];
                        break;
                    }
                if (decimalCol is not null)
                {
                    if (!dialect.IsComparable(decimalCol))
                        throw new SpoModelException(SpoModelException.AliasDecimalNotExact,
                            CoreMessages.ModelAliasDecimalNotExact(info.Metadata.ClrName, alias.Name, provider.Name));
                }
                else if (returnsDecimal)
                {
                    var modelDecimal = schema.Tables.SelectMany(static t => t.Columns).FirstOrDefault(static c => c.StorageType == SpoStorageType.Decimal)
                        ?? new SchemaColumn("__a", SpoStorageType.Decimal, false);
                    if (!dialect.IsComparable(modelDecimal))
                        throw new SpoModelException(SpoModelException.AliasDecimalNotExact,
                            CoreMessages.ModelAliasDecimalNotExact(info.Metadata.ClrName, alias.Name, provider.Name));
                }
            }
        }
    }

    private static bool IsWiderScalarAliasOperation(Expression expression) =>
        expression.NodeType == ExpressionType.Divide || (expression.NodeType == ExpressionType.Add && expression.Type == typeof(string))
        || ScalarFunctions.FromExpression(expression) is not null;

    private static bool IsFloatingPointChildSum(Expression expression) =>
        CollectionConditions.IsAliasAggregate(expression)
        && QueryTranslator.StorageTypeOf(expression.Type) == SpoStorageType.Double;

    private sealed class AliasOperations(Func<Expression, bool> matches) : ExpressionVisitor
    {
        private bool found;

        internal static bool Contains(Expression expression, Func<Expression, bool> matches)
        {
            var scan = new AliasOperations(matches);
            scan.Visit(expression);
            return scan.found;
        }

        public override Expression? Visit(Expression? node)
        {
            if (found || node is null)
                return node;
            found = matches(node);
            return found ? node : base.Visit(node);
        }
    }

    /// <summary>
    /// The class and every class below it (card P1.F2b.10): the classes whose rows a statement on <paramref name="info"/> reaches. A class
    /// outside a hierarchy is alone.
    /// </summary>
    internal IReadOnlyList<EntityInfo> ClassesOf(EntityInfo info) =>
        info.Levels is null ? [info]
        : info.Table.TypeFilter is Abstractions.Query.SpoTypePredicate type ? [.. type.Types.Select(t => byType[t])]
        : [.. byType.Values.Where(other => string.Equals(other.Identity, info.Identity, StringComparison.Ordinal))];

    /// <summary>
    /// The classes whose filters take part in a read of <paramref name="info"/>: those above it, itself and those below it, each once. A view
    /// over the class is restricted by all of them.
    /// </summary>
    internal IEnumerable<EntityInfo> FilteredWith(EntityInfo info) => info.Levels is null ? [info] : AncestorsOf(info).Union(ClassesOf(info));

    /// <summary>
    /// The class and every class above it, root first (card P1.F2b.10): the classes whose query filters restrict the rows of
    /// <paramref name="info"/>. A class outside a hierarchy is alone.
    /// </summary>
    internal IReadOnlyList<EntityInfo> AncestorsOf(EntityInfo info) =>
        info.Levels is null ? [info]
        : [.. byType.Values
            .Where(other => string.Equals(other.Identity, info.Identity, StringComparison.Ordinal)
                && (ReferenceEquals(other, info) || other.Table.TypeFilter is not Abstractions.Query.SpoTypePredicate type || type.Types.Contains(info.Metadata.Id.Value)))
            .OrderBy(static other => other.Table.TypeFilter is Abstractions.Query.SpoTypePredicate type ? -type.Types.Count : int.MinValue)]; // an ancestor holds more types

    /// <summary>
    /// The typed read of a row of <paramref name="asked"/>, a class of a hierarchy, as an object of <paramref name="concrete"/> (card P1.F2b.6b):
    /// per slot of the concrete class the position in the read's select list, built once per pair.
    /// </summary>
    internal HierarchySlots SlotsOf(EntityInfo asked, EntityInfo concrete) =>
        slotMaps.GetOrAdd((asked, concrete), static key => BuildSlots(key.Asked, key.Concrete));

    private readonly System.Collections.Concurrent.ConcurrentDictionary<(EntityInfo Asked, EntityInfo Concrete), HierarchySlots> slotMaps = new();

    private static HierarchySlots BuildSlots(EntityInfo asked, EntityInfo concrete)
    {
        var columns = RowMap(asked, concrete);
        var positions = Enumerable.Repeat(-1, concrete.SlotCount).ToArray();
        var required = new List<(int, string, string)>();
        for (var j = 0; j < columns.Length; j++)
        {
            if (columns[j] < 0)
                continue;
            positions[concrete.RowSlot(columns[j])] = j;
            if (concrete.RequiredInNullable.Contains(columns[j]))
            {
                var (table, name) = concrete.StoredName(columns[j]);
                required.Add((j, table, name));
            }
        }
        return new HierarchySlots(positions, [.. required]);
    }

    /// <summary>Whether a class of the model derives from another persistent class (D-84).</summary>
    internal bool HasHierarchy => byType.Count > 0;

    /// <summary>Whether a class of the model has a key the database generates (D-135): only then a commit looks at pending keys.</summary>
    internal bool HasGeneratedKeys => hasGeneratedKeys ??= Entities.Any(static e => e.KeyGeneratedByDatabase);

    private bool? hasGeneratedKeys;

    /// <summary>Whether every class of the model's hierarchies reads through generated typed row code (card P1.F2b.6b), so a typed read can
    /// take any row a hierarchy read returns.</summary>
    internal bool HasHierarchyRows => hasHierarchyRows ??= byType.Values.All(static info => info.HasHierarchyRows);

    private bool? hasHierarchyRows;

    /// <summary>Whether any class of the model declares a named global query filter (D-128), so an ObjectSpace builds the filter seam.</summary>
    internal bool HasGlobalFilters { get; private set; }

    // Card P1.F10.10: a global filter is fixed per model, so whether the provider can render it is known at activation. One the provider's
    // stored forms cannot compare exactly (a decimal stored as text on SQLite) fails here (SPO1167), not at the first query. Rendered
    // without a context: the context values only become parameters, so the shape is the same for every context.
    private void CheckGlobalFilters(ISpoProvider provider)
    {
        if (provider is not Sql.ISqlDialectProvider { Dialect: var dialect })
            return;
        foreach (var info in byName.Values.Where(static i => !i.IsNonPersistent))
            foreach (var global in info.GlobalFilters)
            {
                try
                {
                    _ = Query.FilterRenderer.Render(global.Filter, info, null, dialect, provider.Name, null, null, FindEntity, rowFilter: true);
                }
                catch (Query.SpoQueryNotSupportedException failure)
                {
                    throw new SpoModelException(SpoModelException.GlobalFilterInvalid, CoreMessages.ModelGlobalFilterInvalid(info.Metadata.ClrName, global.Name), failure);
                }
            }
    }

    /// <summary>Whether any entity of the model owns objects, so a commit can skip the cascade no class takes part in (D-83).</summary>
    internal bool HasAggregated { get; }

    /// <summary>Whether a class of the model has a reference that keeps its target in a field of the class, filled at load (D-180).</summary>
    internal bool FillsAtLoad { get; }

    /// <summary>The link tables of the model's many-to-many associations, with the table names the database has (D-83).</summary>
    internal IReadOnlyList<SchemaLink> Links
    {
        get;
        init
        {
            field = value;
            foreach (var link in value)
            {
                linkEnds[(link.First.ClrName, link.FirstEnd.Name)] = new LinkEnd(link, link.FirstColumn, link.SecondColumn);
                linkEnds[(link.Second.ClrName, link.SecondEnd.Name)] = new LinkEnd(link, link.SecondColumn, link.FirstColumn);
                // D-84: the classes below a class have its ends too; their objects use the same link table.
                foreach (var info in byName.Values)
                    foreach (var end in info.Metadata.Associations)
                        if (ReferenceEquals(end, link.FirstEnd) || ReferenceEquals(end, link.SecondEnd))
                            linkEnds.TryAdd((info.Metadata.ClrName, end.Name),
                                ReferenceEquals(end, link.FirstEnd) ? new LinkEnd(link, link.FirstColumn, link.SecondColumn) : new LinkEnd(link, link.SecondColumn, link.FirstColumn));
            }
        }
    } = [];

    private readonly Dictionary<(string Entity, string Property), LinkEnd> linkEnds = [];

    /// <summary>A reference of <paramref name="Info"/> that points at another class of the model: who must be asked before a row of that class goes for good (D-83).</summary>
    internal sealed record Referrer(EntityInfo Info, AssociationMetadata Reference, PropertyMetadata Property, string Column);

    private readonly System.Collections.Concurrent.ConcurrentDictionary<EntityInfo, IReadOnlyList<Referrer>> referrers = new();

    /// <summary>
    /// The references of the model that point at <paramref name="target"/>'s class. A reference whose other end is an aggregated
    /// collection of the class is left out: those rows are owned and go first. Link tables are no references.
    /// </summary>
    internal IReadOnlyList<Referrer> ReferrersOf(EntityInfo target) => referrers.GetOrAdd(target, FindReferrers);

    private IReadOnlyList<Referrer> FindReferrers(EntityInfo target)
    {
        var found = new List<Referrer>();
        var byId = new Dictionary<EntityId, EntityMetadata>();
        foreach (var info in byName.Values)
            byId.TryAdd(info.Metadata.Id, info.Metadata);
        foreach (var info in byName.Values)
        {
            if (!info.IsReadable || info.IsNonPersistent) // a non-persistent class refers to nothing in the database (card P1.F5b.4); an abstract root of a hierarchy holds the references of every class below it (D-84)
                continue;
            foreach (var association in info.Metadata.Associations)
            {
                // D-84: a reference typed to the class or to one of its parents may hold the object's key (a hierarchy has one key space);
                // a parent's reference is asked once, through the parent's table, which holds the rows of every class below it.
                if (association.Kind != AssociationKind.Reference || association.ForeignKeyFieldNumbers.Count != 1
                    || !HierarchyEnds.IsSameOrAncestor(association.TargetEntityId, target.Metadata, byId)
                    || HierarchyEnds.IsInherited(info.Metadata, association, byId)
                    || target.Metadata.Associations.Any(a => a.Kind == AssociationKind.Collection && a.IsAggregated && a.AssociationName == association.AssociationName))
                    continue;
                var property = info.Metadata.Properties.FirstOrDefault(p => p.Number == association.ForeignKeyFieldNumbers[0]);
                if (property?.GetValue is null || info.FindColumn(property.ClrName) is not (>= 0 and var column))
                    continue;
                found.Add(new Referrer(info, association, property, info.Table.Columns[column].Name));
            }
        }
        return found;
    }

    /// <summary>The link table behind a collection whose other end is a collection, seen from that collection's owner; null for any other association.</summary>
    internal LinkEnd? FindLink(EntityInfo owner, AssociationMetadata association) =>
        linkEnds.Count > 0 && linkEnds.TryGetValue((owner.Metadata.ClrName, association.Name), out var end) ? end : null;

    /// <summary>The activated entities, in registration order. Non-persistent classes (<see cref="SpoNonPersistentAttribute"/>) are not listed here.</summary>
    public IReadOnlyList<EntityMetadata> Entities { get; }

    /// <summary>Every personal and confidential field of the model, for a record of processing activities (D-94, card P1.F17.1).</summary>
    /// <returns>The inventory; confidential fields are listed too.</returns>
    public SpoPersonalDataInventory PersonalDataInventory() => Frelis.SPO.Core.PersonalData.PersonalDataInventoryBuilder.Build(Entities, SubjectRequired);

    private PersonalData.SubjectPathIndex? subjectPaths;

    /// <summary>Reverse paths from every data-subject root to the classes that hold its personal fields or point at it (card P1.F17.3a); built lazily on first export.</summary>
    internal PersonalData.SubjectPathIndex SubjectPaths => subjectPaths ??= PersonalData.SubjectPathIndex.Build(this);

    /// <summary>The <see cref="SpoNonPersistentAttribute"/> classes of the model, in registration order (card P1.F5b.4).</summary>
    internal IReadOnlyList<EntityMetadata> NonPersistentEntities { get; } = [];

    /// <summary>The hooks any entity of the model overrides, so a commit can skip a whole phase no class takes part in (D-78).</summary>
    internal SpoHookMask Hooks { get; }

    /// <summary>The most parameters one command can carry on this model's provider.</summary>
    internal int MaxParameters => provider.MaxParameters;

    internal TimeProvider TimeProvider { get; }

    /// <summary>The collations a query of this model may order by (D-154, card P1.F18.12).</summary>
    internal Text.OrderingCollations OrderingCollations { get; init; } = Text.OrderingCollations.None;


    // Under TextUtc, or when the provider stores timestamps to the microsecond (D-52, D-61), the clock's finer ticks are cut off before a save uses them.
    internal DateTime UtcNow()
    {
        var now = TimeProvider.GetUtcNow().UtcDateTime;
        return dateTimeFormat == SpoDateTimeFormat.TextUtc || provider is IMicrosecondTimestamps
            ? new DateTime(now.Ticks - now.Ticks % TimeSpan.TicksPerMicrosecond, DateTimeKind.Utc)
            : now;
    }

    /// <summary>The entity with this id, or null. A scan: only administrative calls ask by id.</summary>
    internal EntityInfo? FindEntity(Guid id)
    {
        foreach (var info in byName.Values)
            if (info.Metadata.Id.Value == id && !info.IsContentStorage)
                return info;
        return null;
    }

    /// <summary>The entity whose rows <paramref name="table"/> holds (the view or the stored table), or null for a link or counter table.</summary>
    internal EntityInfo? EntityOfTable(SchemaTable table) =>
        byTable.TryGetValue(table, out var info) ? info : byTable.GetValueOrDefault(table.StoredTable ?? table); // a hierarchy class's view first

    private readonly Dictionary<SchemaTable, EntityInfo> byTable;

    internal void AttachQueryFunctions()
    {
        if (QueryFunctions.Count == 0)
            return;
        foreach (var info in byName.Values)
            info.QueryFunctions = QueryFunctions;
    }

    /// <summary>Registers the compiled read-only views of this model so queries and <c>GetObjectByKey</c> find them (card P1.F19.3).</summary>
    internal void RegisterViews(IReadOnlyList<EntityInfo> views)
    {
        foreach (var info in views)
        {
            if (QueryFunctions.Count != 0)
                info.QueryFunctions = QueryFunctions;
            byName.Add(info.Metadata.ClrName, info);
            byTable.TryAdd(info.Table.StoredTable ?? info.Table, info);
            if (info.GlobalFilters.Count > 0)
                HasGlobalFilters = true;
        }
    }

    /// <summary>The entity with this CLR name (nested types with a dot), or null.</summary>
    internal EntityInfo? FindEntity(string clrName) => byName.GetValueOrDefault(clrName) is { IsContentStorage: false } info ? info : null;

    /// <summary>The persistent classes with protected columns (card P1.F16.3b): the tables a key rotation and a key check read. Hierarchies cannot have such columns (SPO1336).</summary>
    internal IEnumerable<EntityInfo> ProtectedEntities => byName.Values.Where(static info => info.HasProtected && !info.IsNonPersistent && info.Levels is null);

    /// <summary>
    /// Whether the getter of the property throws on a value a field access withheld (SPO1169): what the property's own metadata says, or that
    /// of the class above that declares it. A class below inherits the compiled property, whose metadata may not have seen the declaring
    /// class's partial declaration. The server that withholds a field and the client that receives the row ask this alike.
    /// </summary>
    internal bool GuardsReads(EntityInfo info, PropertyMetadata property)
    {
        if (property.GuardsReads)
            return true;
        var current = info;
        var number = Frelis.SPO.Core.Schema.BaseFieldNumbers.Declared(property.Number);
        while (current.Metadata.Hierarchy is { } hierarchy && FindEntity(hierarchy.ParentId.Value) is { } parent)
        {
            foreach (var parentProperty in parent.Metadata.Properties)
                if (parentProperty.Number == number && parentProperty.GuardsReads)
                    return true;
            current = parent;
        }
        return false;
    }

    internal EntityInfo? FindEntity(Type type) =>
        type.FullName is { } name && byName.TryGetValue(name.Replace('+', '.'), out var info) && !info.IsContentStorage ? info : null;

    /// <summary>Opens a connection, makes sure the database has the model's schema, and returns a new ObjectSpace.</summary>
    /// <returns>An ObjectSpace that owns the connection; dispose it to close the connection.</returns>
    /// <exception cref="SpoModelException">Thrown with code <see cref="SpoModelException.ConnectionStringMismatch"/> (SPO1032) when the provider requires a connection string.</exception>
    /// <remarks>
    /// An existing database that does not match the model is rejected and left unchanged. The schema is checked at the first open of a
    /// database and not again (D-122), unless the model was built with <see cref="SpoModelBuilder.CheckSchemaOnEveryOpen"/>. The
    /// ObjectSpace's context is <see cref="SpoExecutionContext.Empty"/>.
    /// </remarks>
    public ISpoObjectSpace OpenObjectSpace() => OpenObjectSpace((ISpoExecutionContext?)null);

    /// <summary>Opens an ObjectSpace on a provider that owns its connection source, with an execution context (CTX-01).</summary>
    /// <param name="context">The context hooks and policies read through <see cref="ISpoObjectSpace.Context"/>; passed explicitly, never ambient.</param>
    /// <returns>An ObjectSpace that owns the connection; dispose it to close the connection.</returns>
    /// <exception cref="SpoModelException">Thrown with code <see cref="SpoModelException.ConnectionStringMismatch"/> (SPO1032) when the provider requires a connection string.</exception>
    /// <remarks>Experimental (D-64). See <c>docs/architecture/execution-context.md</c>.</remarks>
    public ISpoObjectSpace OpenObjectSpace(ISpoExecutionContext? context)
    {
        AdmitContext(context);
        return OpenWith(Open(null), context, null, null);
    }

    /// <summary>Opens a connection, makes sure the database has the model's schema, and returns a new ObjectSpace.</summary>
    /// <param name="connectionString">The provider's connection string.</param>
    /// <returns>An ObjectSpace that owns the connection; dispose it to close the connection.</returns>
    /// <exception cref="SpoModelException">Thrown with code <see cref="SpoModelException.ConnectionStringMismatch"/> (SPO1032) when the provider owns its connection source.</exception>
    /// <remarks>
    /// An existing database that does not match the model is rejected and left unchanged. The schema is checked at the first open of a
    /// database and not again (D-122), unless the model was built with <see cref="SpoModelBuilder.CheckSchemaOnEveryOpen"/>. The
    /// ObjectSpace's context is <see cref="SpoExecutionContext.Empty"/>.
    /// </remarks>
    public ISpoObjectSpace OpenObjectSpace(string connectionString) => OpenObjectSpace(connectionString, (ISpoExecutionContext?)null);

    /// <summary>Opens an ObjectSpace on the given source with an execution context (CTX-01).</summary>
    /// <param name="connectionString">The provider's connection string: the source the host chose for this request.</param>
    /// <param name="context">The context hooks and policies read through <see cref="ISpoObjectSpace.Context"/>; passed explicitly, never ambient.</param>
    /// <returns>An ObjectSpace that owns the connection; dispose it to close the connection.</returns>
    /// <exception cref="SpoModelException">Thrown with code <see cref="SpoModelException.ConnectionStringMismatch"/> (SPO1032) when the provider owns its connection source.</exception>
    /// <remarks>Experimental (D-64).</remarks>
    public ISpoObjectSpace OpenObjectSpace(string connectionString, ISpoExecutionContext? context)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        AdmitContext(context);
        return OpenWith(Open(connectionString), context, null, connectionString);
    }

    /// <summary>Opens an ObjectSpace on a provider that owns its connection source, with options (P1.F5.3).</summary>
    /// <param name="options">The per-call timeout, the request-aborted token and the execution context.</param>
    /// <returns>An ObjectSpace that owns the connection; dispose it to close the connection.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><see cref="SpoObjectSpaceOptions.Timeout"/> is zero or negative.</exception>
    /// <exception cref="SpoModelException">Thrown with code <see cref="SpoModelException.ConnectionStringMismatch"/> (SPO1032) when the provider requires a connection string.</exception>
    /// <remarks>Experimental (D-64, D-81).</remarks>
    public ISpoObjectSpace OpenObjectSpace(SpoObjectSpaceOptions options)
    {
        Validate(options);
        AdmitContext(options.Context);
        return OpenWith(Open(null), options.Context, options, null);
    }

    /// <summary>Opens an ObjectSpace on the given source, with options (P1.F5.3).</summary>
    /// <param name="connectionString">The provider's connection string.</param>
    /// <param name="options">The per-call timeout, the request-aborted token and the execution context.</param>
    /// <returns>An ObjectSpace that owns the connection; dispose it to close the connection.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><see cref="SpoObjectSpaceOptions.Timeout"/> is zero or negative.</exception>
    /// <exception cref="SpoModelException">Thrown with code <see cref="SpoModelException.ConnectionStringMismatch"/> (SPO1032) when the provider owns its connection source.</exception>
    /// <remarks>Experimental (D-64, D-81).</remarks>
    public ISpoObjectSpace OpenObjectSpace(string connectionString, SpoObjectSpaceOptions options)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        Validate(options);
        AdmitContext(options.Context);
        return OpenWith(Open(connectionString), options.Context, options, connectionString);
    }

    internal static void Validate(SpoObjectSpaceOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.Timeout is { } timeout)
            ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(timeout, TimeSpan.Zero, nameof(options));
    }

    /// <summary>The dialect of the provider, known without a connection; null for a provider that renders no SQL.</summary>
    internal Sql.ISqlDialect? Dialect => (provider as Sql.ISqlDialectProvider)?.Dialect;

    /// <summary>The provider's statement renderer, known without a connection (card P1.F18.8); null for a provider that renders no SQL.</summary>
    internal Sql.ISqlRendererProvider? Renderers => provider as Sql.ISqlRendererProvider;

    /// <summary>True for a client model of the middle tier (D-164): bound to no provider, it opens no database and checks, migrates and exports no schema.</summary>
    internal bool IsRemote => provider is Remote.SpoRemoteProvider;

    private void RefuseOnClientModel()
    {
        if (IsRemote)
            throw Remote.SpoRemoteProvider.NoDatabase();
    }

    /// <summary>The provider this model is bound to; provider assemblies use it to open an ObjectSpace on the application's own connection (CONN-01).</summary>
    internal ISpoProvider Provider => provider;

    /// <summary>The definition this model was bound from; the remote conformance fixture (card P1.F26.12a) serves it from a test server.</summary>
    internal SpoModelDefinition? Definition { get; init; }

    /// <summary>What the model does with file content, or null without file storage (card P1.F5d.3).</summary>
    internal Files.FileStorage? FileStorage { get; init; }

    /// <summary>The class that holds the content of the files of a root, in a model with a database store (card P1.F5d.4); empty otherwise.</summary>
    internal IReadOnlyDictionary<Guid, ObjectSpace.EntityInfo> FileContents { get; }

    /// <summary>The tables of unclaimed uploads and their pieces, in a model with file storage that serves remote clients (card P1.F5d.10).</summary>
    internal (ObjectSpace.EntityInfo Rows, ObjectSpace.EntityInfo Pieces)? FileUploads { get; }

    internal string? FileTablePrefix { get; init; }

    /// <summary>
    /// Opens an ObjectSpace on a connection a provider prepared from the application's own connection (CONN-01). The schema check runs with
    /// <paramref name="mode"/>; the connection wrapper decides what disposing it closes (nothing, for the application's connection).
    /// </summary>
    internal ISpoObjectSpace OpenOn(ISpoConnection connection, ISpoExecutionContext? context, SpoSchemaMode mode)
    {
        RefuseOnClientModel();
        try
        {
            AdmitContext(context);
            AttachTrace(connection);
            EnsureSchemaOnce(connection, mode);
            return new SpoObjectSpace(this, connection, context);
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    /// <summary>Creates an ObjectSpace with no link and no database that holds any objects, persistent classes included, and never writes (card P1.F5b.5, D-112).</summary>
    /// <returns>An empty non-persistent ObjectSpace.</returns>
    /// <remarks>
    /// It holds only the objects created in it: <c>GetObjectByKey</c> finds them, a query or a load that needs a database is the typed
    /// error SPO1319. <c>CommitChanges</c> accepts the changes in memory and runs the hooks with <c>IsInMemoryCommit</c> true. It uses the
    /// empty execution context, so a model in tenant or company mode refuses it; create it from an ObjectSpace there. Experimental (D-64).
    /// </remarks>
    public ISpoObjectSpace CreateNonPersistentObjectSpace()
    {
        return new SpoObjectSpace(this, nonPersistent: true);
    }

    /// <summary>Creates an ObjectSpace with no link and no database, as <see cref="CreateNonPersistentObjectSpace()"/> does, for the tenant and companies of an execution context (card P1.F5b.7).</summary>
    /// <param name="context">The execution context the ObjectSpace keeps for its whole life; the tenant and the companies of the objects created in it come from it.</param>
    /// <returns>An empty non-persistent ObjectSpace.</returns>
    /// <remarks>
    /// The checks are those of a persistent ObjectSpace: a model in tenant mode needs a context with a tenant and a model in company mode one with
    /// a current company among the active ones (<c>SpoExecutionContextException</c>), and with security on the context must be one the security
    /// service sealed (SPO1295). Nothing is read: the context decides what the new objects belong to and what the field and write rules of a
    /// commit in memory evaluate against. A non-persistent ObjectSpace made from another ObjectSpace takes that one's context instead. Experimental (D-64).
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="context"/> is null.</exception>
    public ISpoObjectSpace CreateNonPersistentObjectSpace(ISpoExecutionContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        AdmitContext(context);
        return new SpoObjectSpace(this, nonPersistent: true, context);
    }

    /// <summary>The schema mode the model was built with.</summary>
    internal SpoSchemaMode SchemaMode => schemaMode;

    private ISpoObjectSpace OpenWith(ISpoConnection connection, ISpoExecutionContext? context, SpoObjectSpaceOptions? options, string? connectionString)
    {
        try
        {
            AttachTrace(connection);
            EnsureSchemaOnce(connection, schemaMode);
            // Card P1.F18.7a: a server-mode collection opens its own connection the same way this ObjectSpace's was opened.
            return new SpoObjectSpace(this, connection, context, options) { SiblingOpener = new ModelOpener(this, connectionString) };
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    /// <summary>Reads the migration state of one database without writing anything (CTX-01).</summary>
    /// <param name="connectionString">The provider's connection string, or null for a provider that owns its connection source.</param>
    /// <returns>The overall state and, per stream, the current and latest version and the number of pending migrations.</returns>
    /// <remarks>
    /// Experimental (D-64). A host with many sources calls it per source before <see cref="ApplyMigrations(string)"/>. It never creates,
    /// stamps or adopts; the history is read in a read-only look and the structure is not checked.
    /// </remarks>
    public SpoMigrationStatus GetMigrationStatus(string? connectionString = null)
    {
        using var connection = Open(connectionString);
        return ReadMigrationStatus(connection);
    }

    /// <summary>Reads the migration state on a connection a data layer opened (P1.F9.4); see <see cref="GetMigrationStatus"/>.</summary>
    internal SpoMigrationStatus ReadMigrationStatus(ISpoConnection connection)
    {
        if (connection is not IMigrationStateConnection reader)
            throw new NotSupportedException();
        var history = schema.History ?? throw new InvalidOperationException("The model has no migration history.");
        var state = reader.ReadMigrationState(schema);
        return MigrationStatusBuilder.Build(history, state) with { PendingUpdateScripts = ListPendingUpdates(connection, state) };
    }

    /// <summary>Applies the pending migrations on a provider that owns its connection source, like <see cref="SpoSchemaMode.Migrate"/> does at open (D-68, MG-07).</summary>
    /// <remarks>
    /// Takes the upgrade lock, re-reads the history under it, applies everything pending in one transaction, verifies the structure against
    /// the model and commits; any failure rolls everything back. Intended for a deployment step before instances open with
    /// <see cref="SpoSchemaMode.RequireCurrent"/>. Experimental (D-64).
    /// </remarks>
    /// <exception cref="SpoMigrationRunException">A migration failed (SPO1056), the lock was not acquired (SPO1057) or the commit's outcome is unknown (SPO1058).</exception>
    /// <exception cref="SpoMigrationStateException">The database is newer (SPO1043), has tables but no history (SPO1041), or an applied migration was edited (SPO1055).</exception>
    /// <exception cref="SpoSchemaMismatchException">The migrations did not produce the model; nothing was committed.</exception>
    public void ApplyMigrations() => RunOnConnection(Open(null), connection => EnsureSchemaAndForget(connection, SpoSchemaMode.Migrate));

    /// <summary>Applies the pending migrations to the database of <paramref name="connectionString"/> (see <see cref="ApplyMigrations()"/>).</summary>
    /// <param name="connectionString">The provider's connection string.</param>
    public void ApplyMigrations(string connectionString) => RunOnConnection(Open(connectionString), connection => EnsureSchemaAndForget(connection, SpoSchemaMode.Migrate));

    /// <summary>Applies the pending migrations asynchronously; the sync twin is <see cref="ApplyMigrations(string)"/>.</summary>
    /// <param name="connectionString">The provider's connection string, or null for a provider that owns its connection source.</param>
    /// <param name="cancellationToken">Cancels the call before it starts.</param>
    public async Task ApplyMigrationsAsync(string? connectionString = null, CancellationToken cancellationToken = default)
    {
        await using var connection = Open(connectionString);
        await EnsureSchemaAndForgetAsync(connection, SpoSchemaMode.Migrate, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Takes over an existing database at its declared baseline and applies the migrations after it, in one transaction (D-68, MG-12).</summary>
    /// <param name="connectionString">The provider's connection string, or null for a provider that owns its connection source.</param>
    /// <remarks>The same work as <see cref="ApplyMigrations()"/> (which adopts too); this call refuses a model that declares no baseline. Experimental (D-64).</remarks>
    /// <exception cref="InvalidOperationException">The model declares no baseline.</exception>
    /// <exception cref="SpoMigrationAdoptionException">The database does not match the baseline (SPO1059) or its foreign version is unknown (SPO1060); nothing was written.</exception>
    /// <exception cref="SpoObjectSpaceException">The model belongs to the middle-tier client and cannot access the database directly.</exception>
    public void Adopt(string? connectionString = null)
    {
        RefuseOnClientModel();
        RequireBaseline();
        RunOnConnection(Open(connectionString), connection => EnsureSchemaAndForget(connection, SpoSchemaMode.Migrate));
    }

    /// <summary>The async twin of <see cref="Adopt"/>.</summary>
    /// <param name="connectionString">The provider's connection string, or null for a provider that owns its connection source.</param>
    /// <param name="cancellationToken">Cancels the call before it starts.</param>
    /// <inheritdoc cref="Adopt(string?)" path="/exception"/>
    public async Task AdoptAsync(string? connectionString = null, CancellationToken cancellationToken = default)
    {
        RefuseOnClientModel();
        RequireBaseline();
        await ApplyMigrationsAsync(connectionString, cancellationToken).ConfigureAwait(false);
    }

    private void RequireBaseline()
    {
        if (schema.History is not { Baselines.Count: > 0 })
            throw new InvalidOperationException("The model declares no baseline.");
    }

    /// <summary>
    /// Rewrites the stored checksum of one applied migration to the registered one: the deliberate repair after an applied migration was
    /// edited (SPO1055). Only the checksum changes; nothing else in the database is touched.
    /// </summary>
    /// <param name="stream">The stream of the migration.</param>
    /// <param name="version">The version of the migration.</param>
    /// <param name="connectionString">The provider's connection string, or null for a provider that owns its connection source.</param>
    /// <exception cref="InvalidOperationException">The migration is not registered, or the database has no history row for it.</exception>
    /// <remarks>Experimental (D-64). The caller is responsible for logging the repair.</remarks>
    public void RepairMigrationChecksum(string stream, long version, string? connectionString = null)
    {
        RefuseOnClientModel();
        ArgumentException.ThrowIfNullOrWhiteSpace(stream);
        using var connection = Open(connectionString);
        if (connection is not IMigrationRepairConnection repair)
            throw new NotSupportedException();
        repair.RepairChecksum(schema, stream, version);
    }

    /// <summary>Replays the migrations on an empty database and checks the structure against the model (MG-08); see <see cref="SpoMigrationVerifier"/>.</summary>
    internal void ReplayMigrations(string? connectionString)
    {
        RefuseOnClientModel();
        var history = schema.History ?? throw new InvalidOperationException("The model has no migration history to replay.");
        if (history.Streams.FirstOrDefault(s => s.OldestVersion > 1) is { } squashed)
            throw new InvalidOperationException(
                $"Stream '{squashed.Stream}' declares a squash point, so its earlier migrations are not in the model and cannot be replayed from an empty database.");
        using var connection = Open(connectionString);
        if (connection is not IMigrationReplayConnection replay)
            throw new NotSupportedException();
        replay.ReplayMigrations(schema);
    }

    // The full check reads the database's structure, so it runs once per database and mode (D-122): after a successful check the
    // database's identity is remembered and later opens run no schema statement. A failed check throws before anything is remembered,
    // so the next open checks again. A connection without an identity (an in-memory database, a connection that does not implement
    // ISpoSchemaToken, a check that may write inside the application's transaction) is checked at every open.
    private void EnsureSchemaOnce(ISpoConnection connection, SpoSchemaMode mode)
    {
        var tokens = connection as ISpoSchemaToken;
        if (UsesSchemaToken(tokens))
        {
            EnsureSchemaByToken(connection, tokens, mode);
            return;
        }

        var database = tokens?.DatabaseIdentity(mode);
        if (database is not null && UseCheckedSchema(connection, database, mode))
            return;
        EnsureSchemaAndForget(connection, mode);
        if (database is not null)
            Remember(connection, database, mode);
    }

    // The pooled memory token covers catalog state. Type registries still need their data read on each open.
    private bool UsesSchemaToken(ISpoSchemaToken? tokens) =>
        tokens?.UsesSchemaTokenByDefault == true
            ? TypeTable is null && LegacyTypeHierarchies.Count == 0
            : ChecksAtEveryOpen;

    // The per-open check (D-117, opt-in since D-122 for file and server databases): a provider token that was seen around a successful check with the same mode skips
    // the full check. The token is recorded only when it is the same before and after the check: a change by another session during the
    // check, or the schema this open created or migrated, is checked again at the next open instead of being trusted unseen (fail closed).
    private void EnsureSchemaByToken(ISpoConnection connection, ISpoSchemaToken? tokens, SpoSchemaMode mode)
    {
        var before = tokens?.ReadSchemaToken(schema, mode);
        if (before is not null && UseCheckedSchema(connection, before, mode))
            return;
        EnsureSchemaAndForget(connection, mode);
        if (before is null || tokens?.ReadSchemaToken(schema, mode) is not { } after || !string.Equals(before, after, StringComparison.Ordinal))
            return;
        Remember(connection, after, mode);
    }

    // The async twin of EnsureSchemaOnce for a data layer (P1.F9.1b): the full check runs with EnsureSchemaAsync. The per-open schema
    // token (opt-in, D-122) is still read on the sync path: the providers offer no async read of it yet.
    private async Task EnsureSchemaOnceAsync(ISpoConnection connection, SpoSchemaMode mode, CancellationToken cancellationToken)
    {
        var tokens = connection as ISpoSchemaToken;
        if (UsesSchemaToken(tokens))
        {
            var before = tokens?.ReadSchemaToken(schema, mode);
            if (before is not null && UseCheckedSchema(connection, before, mode))
                return;
            await EnsureSchemaAndForgetAsync(connection, mode, cancellationToken).ConfigureAwait(false);
            if (before is null || tokens?.ReadSchemaToken(schema, mode) is not { } after || !string.Equals(before, after, StringComparison.Ordinal))
                return;
            Remember(connection, after, mode);
            return;
        }

        var database = tokens?.DatabaseIdentity(mode);
        if (database is not null && UseCheckedSchema(connection, database, mode))
            return;
        await EnsureSchemaAndForgetAsync(connection, mode, cancellationToken).ConfigureAwait(false);
        if (database is not null)
            Remember(connection, database, mode);
    }

    /// <summary>Prepares a connection a data layer opened: attaches the trace and checks the schema in the model's mode, once per database (D-122).</summary>
    internal void PrepareLayerConnection(ISpoConnection connection)
    {
        AttachTrace(connection);
        EnsureSchemaOnce(connection, schemaMode);
    }

    /// <summary>The async twin of <see cref="PrepareLayerConnection"/>.</summary>
    internal Task PrepareLayerConnectionAsync(ISpoConnection connection, CancellationToken cancellationToken)
    {
        AttachTrace(connection);
        return EnsureSchemaOnceAsync(connection, schemaMode, cancellationToken);
    }

    /// <summary>An ObjectSpace of a data layer: no connection until its first database call (P1.F9.1b).</summary>
    internal ISpoObjectSpace CreateLazy(ISpoConnectionOpener opener, SpoObjectSpaceOptions? options, bool isSystem = false, string? systemReason = null,
        SpoTenantScope systemScope = default)
    {
        RefuseOnClientModel();
        if (options is not null)
            Validate(options);
        // Card P1.F14.2: a system ObjectSpace has its own context; any other must be one the security service sealed.
        if (!isSystem)
            AdmitContext(options?.Context);
        // A system ObjectSpace gets a system context with its tenant and companies (card P1.F10.10); no other context can claim IsSystem.
        var context = isSystem ? SpoExecutionContext.CreateSystem(systemScope.TenantId, systemScope.CompanyIds, systemScope.IsAllTenants) : options?.Context;
        return new SpoObjectSpace(this, null, context, options, opener, isSystem, systemReason);
    }


    // Card P1.F6b.1: a migration run changes what the statements of this layer may look like, so the cache of the layer starts empty.
    /// <summary>The type table of a model with a hierarchy (D-84, card P1.F2b.3), or null.</summary>
    internal SchemaTable? TypeTable { get; init; }

    /// <summary>The rows the type table must have; empty without a hierarchy.</summary>
    internal IReadOnlyList<TypeRow> TypeRows { get; init; } = [];

    /// <summary>The middle tier's request log (card P1.F26.9), or null when the model did not opt in.</summary>
    internal SchemaTable? RequestTable { get; init; }

    /// <summary>The key table of protected fields (card P1.F16.3a), or null when the model has none.</summary>
    internal SchemaTable? KeyTable { get; init; }

    private void EnsureSchemaAndForget(ISpoConnection connection, SpoSchemaMode mode) =>
        EnsureSchemaAndForgetCoreAsync(false, connection, mode, default).GetAwaiter().GetResult();

    private Task EnsureSchemaAndForgetAsync(ISpoConnection connection, SpoSchemaMode mode, CancellationToken cancellationToken) =>
        EnsureSchemaAndForgetCoreAsync(true, connection, mode, cancellationToken);

    private async Task EnsureSchemaAndForgetCoreAsync(bool async, ISpoConnection connection, SpoSchemaMode mode, CancellationToken ct)
    {
        try
        {
            if (UsesUpdates(mode))
            {
                await RunUpdatesAsync(async, connection, mode, ct).ConfigureAwait(false);
                return;
            }
            if (async)
            {
                await connection.EnsureSchemaAsync(schema, mode, ct).ConfigureAwait(false);
                if (TypeTable is { } types)
                    await TypeTableSync.RunAsync(connection, types, TypeRows, mode, ct).ConfigureAwait(false);
            }
            else
            {
                connection.EnsureSchema(schema, mode);
                if (TypeTable is { } types)
                    TypeTableSync.Run(connection, types, TypeRows, mode);
            }
            await ReadLegacyTypesAsync(async, connection, mode, ct).ConfigureAwait(false);
            if (mode == SpoSchemaMode.Migrate)
                StatementCache?.Clear();
        }
        catch (SpoSchemaMismatchException failure) when (FileStorage is not null && failure.Differences.Any(static item =>
            item.Kind == SpoSchemaMismatchKind.MissingColumn && item.Column is Files.FilesModule.ProtectedNameColumn or Files.FilesModule.ContentIdColumn or Files.FilesModule.DetectedTypeColumn))
        {
            throw new SpoSchemaMismatchException(failure.Differences, CoreMessages.ModelRecreateFileSchema);
        }
    }

    private readonly System.Collections.Concurrent.ConcurrentDictionary<(ObjectSpace.EntityInfo Info, int Scope, string Denied), Sql.StatementShapeKey?> getByKeyShapes = new();

    /// <summary>
    /// The shape key of the select-by-key statement of <paramref name="info"/> under a scope (card P1.F6b.2): built once per entity and scope
    /// shape, then shared by every ObjectSpace of the layer; null when the shape cannot be keyed safely.
    /// </summary>
    internal Sql.StatementShapeKey? GetByKeyShape(ObjectSpace.EntityInfo info, ObjectSpace.RowScope scope) =>
        // The scope's shape code knows nothing of the field-access mask, so the memo adds the denied columns (card P1.F6.3b).
        getByKeyShapes.GetOrAdd((info, scope.ShapeCode, scope.Grants?.Of(info) is { WithholdsReads: true } answer ? answer.Signature : string.Empty),
            static (id, state) => BuildGetByKeyShape(state.model, id.Info, state.scope), (model: this, scope));

    private static Sql.StatementShapeKey? BuildGetByKeyShape(SpoModel model, ObjectSpace.EntityInfo info, ObjectSpace.RowScope scope)
    {
        var builder = new Sql.StatementShapeKeyBuilder().Operation(Sql.StatementOperation.SelectByKey).LockClause(0)
            .Context(model.TenantMode, model.CompanyMode, 0).Entity(info.Metadata.Id.Value).IncludeDeleted(false);
        scope.WriteShape(builder, info);
        builder.Text("scope" + scope.ShapeCode.ToString(System.Globalization.CultureInfo.InvariantCulture)); // the exact company count: its text depends on it
        return builder.TryBuild(out var key) ? key : null;
    }

    private readonly System.Collections.Concurrent.ConcurrentDictionary<(ObjectSpace.EntityInfo Info, Type? Dialect), byte[]> scopeShapes = new();

    /// <summary>
    /// The bytes of the part of a plan key that does not depend on the query (cards P1.F6b.3, P1.F6.5): the dialect, the entity and the model's
    /// tenant and company mode. Computed once per entity and dialect, then shared. A translated plan holds what the dialect decides (which columns
    /// compare, and how), so the dialect is part of the key.
    /// </summary>
    /// <remarks>
    /// It carries no ObjectSpace's scope on purpose: a plan holds the translated query only, and the row scope (tenant, companies, query filters,
    /// field access) is added to a query after the plan by <c>RowScope.Query</c> or <c>Rows</c>, for each ObjectSpace by itself. Two contexts with different filters or withheld
    /// fields therefore share a plan and each still gets its own scope; a context's fingerprint must never be cached under another context's shape
    /// code. The SQL a plan's query renders to depends on the scope, and is kept per shape of the scope in the plan's SQL template (card P1.F6.15).
    /// </remarks>
    internal byte[] ScopeShape(ObjectSpace.EntityInfo info, Sql.ISqlDialect? dialect) =>
        scopeShapes.GetOrAdd((info, dialect?.GetType()), static (id, model) =>
        {
            var builder = new Sql.StatementShapeKeyBuilder().Operation(Sql.StatementOperation.SelectWhere).LockClause(0)
                .Context(model.TenantMode, model.CompanyMode, 0).Entity(id.Info.Metadata.Id.Value).IncludeDeleted(false);
            builder.Text("dialect:" + id.Dialect?.AssemblyQualifiedName);
            // Nothing uncacheable is written here, so this always builds; an empty array would still be a valid, if coarse, part.
            return builder.TryBuildBytes(out var bytes) ? bytes : [];
        }, this);

    /// <summary>The default of <see cref="StatementCacheSize"/>.</summary>
    internal const int DefaultStatementCacheSize = 1_024;

    /// <summary>The most rows of one multi-row insert; 1 writes row by row; null takes the provider's default (card P1.F6.9).</summary>
    internal int? BatchSize { get; init; }

    /// <summary>The retry of whole reads and commits after a transient error; null is off (card P1.F23.6).</summary>
    internal ObjectSpace.TransientRetryPolicy? TransientRetry { get; init; }

    /// <summary>How many statement shapes the layer's cache keeps per partition; 0 switches it off (card P1.F6b.1).</summary>
    internal int StatementCacheSize { get; init; } = DefaultStatementCacheSize;

    private readonly Lazy<Sql.SpoStatementCache?> statementCache;

    /// <summary>The layer's statement cache (card P1.F6b.1); null when <see cref="StatementCacheSize"/> is 0.</summary>
    internal Sql.SpoStatementCache? StatementCache => statementCache.Value;

    /// <summary>Applies the pending migrations on a connection a data layer opened (D-68), with the trace attached.</summary>
    internal void Migrate(ISpoConnection connection)
    {
        using var span = Diagnostics.SpoActivities.StartOperation(Diagnostics.SpoActivities.Migrate, Provider.Name, DataLayerName);
        try
        {
            AttachTrace(connection);
            EnsureSchemaAndForget(connection, SpoSchemaMode.Migrate);
        }
        catch (Exception failure)
        {
            Diagnostics.SpoActivities.Fail(span, failure);
            throw;
        }
    }

    /// <summary>The async twin of <see cref="Migrate"/>.</summary>
    internal async Task MigrateAsync(ISpoConnection connection, CancellationToken cancellationToken)
    {
        using var span = Diagnostics.SpoActivities.StartOperation(Diagnostics.SpoActivities.Migrate, Provider.Name, DataLayerName);
        try
        {
            AttachTrace(connection);
            await EnsureSchemaAndForgetAsync(connection, SpoSchemaMode.Migrate, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception failure)
        {
            Diagnostics.SpoActivities.Fail(span, failure);
            throw;
        }
    }

    private bool UseCheckedSchema(ISpoConnection connection, string key, SpoSchemaMode mode)
    {
        if (!checkedSchemas.TryGetValue((key, mode), out var columns))
            return false;
        if (connection is IExistingColumnConnection typed)
            typed.ExistingColumns = columns;
        return true;
    }

    private void Remember(ISpoConnection connection, string key, SpoSchemaMode mode)
    {
        if (checkedSchemas.Count >= MaxCheckedSchemas)
            checkedSchemas.Clear();
        checkedSchemas.TryAdd((key, mode), (connection as IExistingColumnConnection)?.ExistingColumns);
    }

    private ISpoConnection Open(string? connectionString)
    {
        RefuseOnClientModel();
        if (connectionString is null)
        {
            if (!provider.HasConnectionSource)
                throw new SpoModelException(SpoModelException.ConnectionStringMismatch, CoreMessages.ModelConnectionStringRequired(provider.Name));
            return provider.Open();
        }
        if (provider.HasConnectionSource)
            throw new SpoModelException(SpoModelException.ConnectionStringMismatch, CoreMessages.ModelConnectionStringNotSupported(provider.Name));
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        PoolOpensOf(connectionString);
        return provider.Open(connectionString);
    }

    // Opens one more connection like the one an ObjectSpace of this model was opened on (card P1.F18.7a).
    private sealed class ModelOpener(SpoModel model, string? connectionString) : ISpoConnectionOpener
    {
        public ISpoConnection Open()
        {
            var connection = model.Open(connectionString);
            try
            {
                model.AttachTrace(connection);
                model.EnsureSchemaOnce(connection, model.schemaMode);
                return connection;
            }
            catch
            {
                connection.Dispose();
                throw;
            }
        }

        public ValueTask<ISpoConnection> OpenAsync(CancellationToken cancellationToken) => ValueTask.FromResult(Open());
    }

    private static void RunOnConnection(ISpoConnection connection, Action<ISpoConnection> action)
    {
        using (connection)
            action(connection);
    }
}
