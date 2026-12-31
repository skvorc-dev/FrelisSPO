using Frelis.SPO.Abstractions.Entities;
using Frelis.SPO.Abstractions.Metadata;
using Frelis.SPO.Abstractions.Migrations;
using Frelis.SPO.Abstractions.Modules;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Schema;
using Frelis.SPO.Core.Diagnostics;
using Frelis.SPO.Core.Migrations;
using Frelis.SPO.Core.Resources;
using Frelis.SPO.Core.Schema;
using Frelis.SPO.Core.Sql;

namespace Frelis.SPO.Core.Model;

/// <summary>A provider-free model: the checked entities of its modules and every option that shapes its tables and columns (D-85, D-113).</summary>
/// <remarks>
/// <para>
/// Experimental (D-64). Made by <see cref="SpoModelBuilder.Define"/>; immutable, and a later change to the builder does not reach it. It
/// has no provider and opens nothing: a data layer binds it to a provider. <see cref="SpoModelBuilder.Build"/> is <c>Define()</c> plus one
/// data layer.
/// </para>
/// <para>
/// <c>Define()</c> checks what needs no provider: duplicate entity IDs (SPO1002), association pairs (SPO1107) and cycles of required
/// references (SPO1038). Provider limits (identifier length, parameters per command, capabilities) are checked when a data layer binds the
/// definition to a provider.
/// </para>
/// </remarks>
public sealed class SpoModelDefinition : IEquatable<SpoModelDefinition>
{
    private static readonly IReadOnlySet<SpoCapability> RequiredCapabilities =
        new HashSet<SpoCapability> { SpoCapability.AtomicSaveChanges };

    // The stream of an application that has no migrations yet: the whole model is its stream (migrations.md, Migrations and streams).
    private const string ApplicationStream = "app";

    private readonly ISpoModule[] modules;
    private readonly EntityMetadata[] entities;
    private readonly EntityMetadata[] nonPersistentEntities;
    private readonly SpoMigrationRegistration[] migrations;
    private readonly SpoBaselineRegistration[] baselines;
    private readonly KeyValuePair<string, long>[] squashPoints;
    private readonly SpoStorageFormats storageFormats;
    private readonly SpoBaseObjectOptions baseObjectOptions;

    internal SpoModelDefinition(IEnumerable<ISpoModule> modules, IEnumerable<SpoMigrationRegistration> migrations, IEnumerable<SpoBaselineRegistration> baselines,
        IEnumerable<KeyValuePair<string, long>> squashPoints, Settings settings, SpoStorageFormats storageFormats, SpoBaseObjectOptions baseObjectOptions, bool includesApplicationStream)
    {
        this.modules = [.. modules];
        // The entities are read once: a module may build new metadata objects on every enumeration.
        var filesCompanyOwned = this.modules.OfType<Files.FilesModule>().Any(static m => m.CompanyOwned);
        var all = this.modules.SelectMany(static module => module.Entities).Select(Files.FileOwnership.OwnedFileReferences)
            .Select(e => filesCompanyOwned && !e.CompanyOwned && Files.FileOwnership.IsFile(e.Hierarchy?.RootId ?? e.Id) ? e.WithCompanyOwned() : e).ToArray();
        Views = [.. this.modules.SelectMany(static module => module.Views)];
        // Card P1.F5b.4: a non-persistent class is part of the model's classes but of none of its storage: every list below that
        // builds tables, streams, snapshots or fingerprints sees the persistent ones only.
        entities = [.. all.Where(static e => e.IsPersistent)];
        nonPersistentEntities = [.. all.Where(static e => !e.IsPersistent)];
        this.migrations = [.. migrations];
        this.baselines = [.. baselines];
        this.squashPoints = [.. squashPoints.OrderBy(static p => p.Key, StringComparer.Ordinal)];
        this.storageFormats = Copy(storageFormats);
        this.baseObjectOptions = Copy(baseObjectOptions);
        Options = settings;
        UpdatePlan = Frelis.SPO.Core.Updates.UpdatePlan.Build(this.modules);
        IncludesApplicationStream = includesApplicationStream;
        CompiledModel.ValidateGraph(all);
        // D-90, card P1.F5d.1b: a file names its owner by key, so the key must exist before the file is inserted.
        if (this.modules.OfType<Files.FilesModule>().Any() && Files.FileOwnership.OwnerWithGeneratedKey(all) is { } generatedOwner)
            throw new SpoModelException(SpoModelException.FileOwnerDatabaseKey, CoreMessages.ModelFileOwnerDatabaseKey(generatedOwner.ClrName));
        Files.FileDeclarations.Check(all, this.modules.OfType<Files.FilesModule>().FirstOrDefault()?.Storage);
        if (Views.Count > 0)
        {
            var ids = all.Select(static entity => entity.Id).ToHashSet();
            foreach (var view in Views)
                if (!ids.Add(view.Id))
                    throw new SpoModelException(SpoModelException.DuplicateEntityId, CoreMessages.ModelDuplicateEntityId(view.Id.Value));
        }
    }

    /// <summary>The settings that are not provider limits: naming, prefix, loading, and the defaults of the one data layer of <c>Build</c>.</summary>
    /// <remarks>Schema mode, lock wait, clock, trace and the per-open check are the defaults a data layer starts from (P1.F9.1b).</remarks>
    internal sealed record Settings(
        SpoNamingConvention NamingConvention,
        string? TablePrefix,
        bool RequireTablePrefix,
        bool ExplicitLoading,
        SpoSchemaMode SchemaMode,
        bool CheckSchemaOnEveryOpen,
        TimeSpan LockWait,
        TimeProvider TimeProvider,
        ISpoTrace? Trace)
    {
        internal (string Name, bool IgnoreCase)? DefaultCollation { get; init; }

        /// <summary>Whether the model is bound only to read its schema (the migration scaffolder): requirements that belong to running, such as a tenant key provider, are not checked.</summary>
        internal bool SchemaOnly { get; init; }

        internal IReadOnlyDictionary<string, Query.SpoQueryFunctionRegistration> QueryFunctions { get; init; } =
            Query.SpoQueryFunctionRegistration.Empty;


        /// <summary>Whether a raw statement built from a <c>string</c> shows its text to the trace (card P1.F23.1, <c>LogRuntimeSqlText</c>); off, only its hash and length.</summary>
        internal bool LogRuntimeSqlText { get; init; }

        /// <summary>Whether parameter values are shown, redacted (card P1.F23.4, <c>LogParameterValues</c>).</summary>
        internal bool LogParameterValues { get; init; }

        /// <summary>Whether a Migrate runs the update scripts and seeders of the modules (D-187); off for a debugging session.</summary>
        internal bool RunUpdateScripts { get; init; } = true;

        /// <summary>The application version written into the run record of an update script (D-187); null takes the entry assembly's version.</summary>
        internal string? ApplicationVersion { get; init; }

        /// <summary>The tenants or companies an update script runs for, by target key (D-187); null without tenant and company mode.</summary>
        internal Func<string?, IReadOnlyList<Frelis.SPO.Abstractions.Updates.SpoUpdateUnit>>? UpdateScopes { get; init; }

        /// <summary>The target key of the database of a data layer resolved at run time (D-187), handed to <see cref="UpdateScopes"/>.</summary>
        internal string? UpdateTargetKey { get; init; }

        /// <summary>The most rows one bulk call may change (D-137, card P1.F22.3); a data layer may set its own.</summary>
        internal int BulkAuditRowLimit { get; init; } = SpoModel.DefaultBulkAuditRowLimit;

        /// <summary>The largest page size <c>ToPage</c> accepts (card P1.F18.3).</summary>
        internal int MaxPageSize { get; init; } = SpoModel.DefaultMaxPageSize;

        /// <summary>The signing keys of <c>ToPageAfter</c> cursors (card P1.F18.4); null for the process's own random key.</summary>
        internal Frelis.SPO.Core.Query.CursorKeyRing? CursorKeys { get; init; }

        /// <summary>How many statement shapes the layer's cache keeps (card P1.F6b.1); a data layer may set its own.</summary>
        internal int StatementCacheSize { get; init; } = SpoModel.DefaultStatementCacheSize;

        /// <summary>The most rows of one multi-row insert (card P1.F6.9).</summary>
        internal int? BatchSize { get; init; }

        /// <summary>The retry of whole reads and commits after a transient error; null is off (card P1.F23.6).</summary>
        internal Frelis.SPO.Core.ObjectSpace.TransientRetryPolicy? TransientRetry { get; init; }

        /// <summary>How often one ObjectSpace may run the same reading statement before the trace warns once (card P1.F5e.3); 0 is off.</summary>
        internal int RepeatedStatementThreshold { get; init; } = Diagnostics.SpoTraceSink.DefaultRepeatedStatementThreshold;

        /// <summary>Whether each statement gets its own span (card P1.F23.2).</summary>
        internal Diagnostics.SpoStatementSpans StatementSpans { get; init; }

        /// <summary>The slow-statement threshold (card P1.F23.3); zero is off.</summary>
        internal TimeSpan SlowStatementThreshold { get; init; } = Diagnostics.SpoTraceSink.DefaultSlowStatementThreshold;

        /// <summary>The clock statements are timed with; null takes the system's. For tests (card P1.F23.3).</summary>
        internal TimeProvider? Clock { get; init; }

        /// <summary>Tenant mode (D-88); no builder method sets it before P1.F10.3a.</summary>
        internal bool TenantMode { get; init; }

        /// <summary>Company mode (D-88, D-156); set by the internal <c>UseCompanyMode</c> from card P1.F10.5a-1.</summary>
        internal bool CompanyMode { get; init; }

        /// <summary>The schema of every table whose class names none (<c>UseSchema</c>, D-135, card P1.F20.5); null for the provider's default.</summary>
        internal string? Schema { get; init; }

        /// <summary>Whether every personal-data value needs a data subject (D-93, <c>UsePersonalData</c>); nothing saves such a value yet.</summary>
        internal bool SubjectRequired { get; init; } = true;

        /// <summary>The model-wide default audit level (D-92, card P1.F15.1); <see cref="Frelis.SPO.Abstractions.Audit.SpoAuditLevel.Basic"/> when <c>UseAudit</c> was not called.</summary>
        internal Frelis.SPO.Abstractions.Audit.SpoAuditLevel AuditLevel { get; init; }

        /// <summary>The model-wide audit options (D-92, card P1.F15.1), stored by value so equal definitions stay equal.</summary>
        internal AuditSettings AuditOptions { get; init; } = AuditSettings.Default;

        /// <summary>The middle tier's request log (card P1.F26.9): the system table <c>spo_requests</c> and its stream; set by the internal <c>UseRemoteRequestLog</c>.</summary>
        internal bool RemoteRequestLog { get; init; }

        /// <summary>
        /// Puts the key table <c>spo_keys</c> into the schema of a model without protected fields (card P1.F16.3a); set by the internal
        /// <c>UseKeyTable</c>, for the tests of the key store until a model with protected fields activates.
        /// </summary>
        internal bool WithKeyTable { get; init; }

        /// <summary>The provider of tenant root keys (card P1.F16.3c), or null; a data layer sets it with <c>UseTenantKeys</c>.</summary>
        internal ISpoTenantKeyProvider? TenantKeyProvider { get; init; }

        /// <summary>How long an unwrapped key stays cached (card P1.F16.3c); null takes <c>KeyChain.DefaultCacheTime</c>.</summary>
        internal TimeSpan? TenantKeyCacheTime { get; init; }

        /// <summary>How often a cache hit compares the key version in the database (card P1.F16.3c); null takes <c>KeyChain.DefaultCheckInterval</c>.</summary>
        internal TimeSpan? TenantKeyCheckInterval { get; init; }

        /// <summary>The security package's check that a context was sealed by this model's security service (card P1.F14.2, D-177), or null without <c>UseSecurity</c>.</summary>
        internal ISpoContextAdmission? ContextAdmission { get; init; }

        /// <summary>The name of the data layer the model is bound for; null for the default layer (card P1.F14.5).</summary>
        internal string? DataLayerName { get; init; }

        /// <summary>
        /// The query filters of the data layer (card P1.F10.7), ANDed; a definition has none (one shared empty list, so equal settings stay
        /// equal), and a data layer sets its own from <see cref="SpoDataLayerOptions.UseQueryFilter"/>.
        /// </summary>
        internal IReadOnlyList<Frelis.SPO.Abstractions.ObjectSpace.ISpoQueryFilter> QueryFilters { get; init; } = NoQueryFilters;

        internal static readonly Frelis.SPO.Abstractions.ObjectSpace.ISpoQueryFilter[] NoQueryFilters = [];

        /// <summary>
        /// The write gates of the data layer (card P1.F10.8), which all have to allow; a definition has none (one shared empty list), and
        /// a data layer sets its own from <see cref="SpoDataLayerOptions.UseWriteGate"/>.
        /// </summary>
        internal IReadOnlyList<Frelis.SPO.Abstractions.ObjectSpace.ISpoWriteGate> WriteGates { get; init; } = NoWriteGates;

        internal static readonly Frelis.SPO.Abstractions.ObjectSpace.ISpoWriteGate[] NoWriteGates = [];

        /// <summary>The sources of non-persistent classes by class name (card P1.F5b.11).</summary>
        internal IReadOnlyDictionary<string, ObjectSpace.NonPersistentSource> NonPersistentSources { get; init; } = NoNonPersistentSources;

        internal static readonly IReadOnlyDictionary<string, ObjectSpace.NonPersistentSource> NoNonPersistentSources =
            new Dictionary<string, ObjectSpace.NonPersistentSource>();

        /// <summary>The field accesses of the data layer (card P1.F10.9), which all have to grant; a definition has none.</summary>
        internal IReadOnlyList<Frelis.SPO.Abstractions.ObjectSpace.ISpoFieldAccess> FieldAccess { get; init; } = NoFieldAccess;

        internal static readonly Frelis.SPO.Abstractions.ObjectSpace.ISpoFieldAccess[] NoFieldAccess = [];

        /// <summary>The audit permission check of the data layer (card P1.F15.6); null fails closed for non-system callers.</summary>
        internal Frelis.SPO.Abstractions.Audit.ISpoAuditAccess? AuditAccess { get; init; }

        /// <summary>The security-change sinks of the data layer (card P1.F10.10); a definition has none.</summary>
        internal IReadOnlyList<Frelis.SPO.Abstractions.ObjectSpace.ISpoSecurityChangeSink> SecurityChangeSinks { get; init; } = NoSecurityChangeSinks;

        internal static readonly Frelis.SPO.Abstractions.ObjectSpace.ISpoSecurityChangeSink[] NoSecurityChangeSinks = [];

        internal IReadOnlyList<Frelis.SPO.Abstractions.ObjectSpace.ISpoServerChangeSink> ServerChangeSinks { get; init; } = NoServerChangeSinks;

        internal static readonly Frelis.SPO.Abstractions.ObjectSpace.ISpoServerChangeSink[] NoServerChangeSinks = [];

        /// <summary>The observers of raw SQL reads (card P1.F21.3a); a definition has none.</summary>
        internal IReadOnlyList<Sql.IRawReadObserver> RawReadObservers { get; init; } = NoRawReadObservers;

        internal static readonly Sql.IRawReadObserver[] NoRawReadObservers = [];
    }

    internal readonly record struct AuditSettings(
        Frelis.SPO.Abstractions.Audit.SpoAuditFailure FailureMode,
        int ReadKeyCapValue,
        TimeSpan SealLagValue,
        bool CapturesClientInfo,
        bool SealsDisabled,
        TimeSpan SealIntervalValue,
        int SealBatchSizeValue)
    {
        // One extra key proves truncation. No list can hold more than Int32.MaxValue keys.
        internal int ReadKeyProbeLimit => ReadKeyCapValue == int.MaxValue ? int.MaxValue : ReadKeyCapValue + 1;

        internal static readonly AuditSettings Default = new(
            Frelis.SPO.Abstractions.Audit.SpoAuditFailure.Block,
            Frelis.SPO.Abstractions.Audit.SpoAuditOptions.DefaultReadKeyCap,
            Frelis.SPO.Abstractions.Audit.SpoAuditOptions.DefaultSealLag,
            false,
            false,
            Frelis.SPO.Abstractions.Audit.SpoAuditOptions.DefaultSealInterval,
            Frelis.SPO.Abstractions.Audit.SpoAuditOptions.DefaultSealBatchSize);

        internal static AuditSettings From(Frelis.SPO.Abstractions.Audit.SpoAuditOptions options) =>
            new(options.FailureMode, options.ReadKeyCapValue, options.SealLagValue, options.CapturesClientInfo,
                options.SealsDisabled, options.SealIntervalValue, options.SealBatchSizeValue);
    }

    internal Settings Options { get; }

    /// <summary>False for a subset: the application's stream <c>app</c> (its migrations, baseline and squash point) belongs to the full definition, and <see cref="Bind(ISpoProvider)"/> leaves it out of the history.</summary>
    internal bool IncludesApplicationStream { get; }

    /// <summary>The update scripts and seeders of the modules, checked (D-187).</summary>
    internal Frelis.SPO.Core.Updates.UpdatePlan UpdatePlan { get; }

    /// <summary>The modules, in registration order.</summary>
    internal IReadOnlyList<ISpoModule> Modules => modules;

    /// <summary>The non-persistent classes of the modules, in module order (card P1.F5b.4).</summary>
    internal IReadOnlyList<EntityMetadata> NonPersistentEntities => nonPersistentEntities;

    /// <summary>The persistent entities of the modules, in module order.</summary>
    internal IReadOnlyList<EntityMetadata> Entities => entities;

    /// <summary>Every personal and confidential field of the definition's entities, for a record of processing activities (D-94, card P1.F17.1).</summary>
    /// <returns>The inventory; confidential fields are listed too.</returns>
    /// <exception cref="SpoModelException">A personal-data field has no single path to its data subject (SPO1312).</exception>
    public SpoPersonalDataInventory PersonalDataInventory() => Frelis.SPO.Core.PersonalData.PersonalDataInventoryBuilder.Build(entities, Options.SubjectRequired);

    /// <summary>The view declarations contributed by the modules.</summary>
    internal IReadOnlyList<ViewMetadata> Views { get; }

    /// <summary>The model-wide switches and names of the base classes (D-52, D-77), a copy of the builder's.</summary>
    internal SpoBaseObjectOptions BaseObjectOptions => baseObjectOptions;

    /// <summary>The registered migrations of the definition's streams.</summary>
    internal IReadOnlyList<SpoMigrationRegistration> Migrations => migrations;

    /// <summary>The registered baselines of the definition's streams.</summary>
    internal IReadOnlyList<SpoBaselineRegistration> Baselines => baselines;

    /// <summary>A definition with only the entities and migration streams of one module (D-113).</summary>
    /// <typeparam name="TModule">A module registered in this definition.</typeparam>
    /// <returns>The subset; its options are this definition's.</returns>
    /// <exception cref="ArgumentException">The module is not registered in this definition.</exception>
    /// <exception cref="SpoModelException">A class of the subset points at a class of this definition that the subset leaves out (SPO1128).</exception>
    public SpoModelDefinition Subset<TModule>() where TModule : ISpoModule => Subset(typeof(TModule));

    /// <summary>A definition with only the entities and migration streams of the given modules (D-113).</summary>
    /// <param name="moduleTypes">Modules registered in this definition, at least one; their order in this definition is kept.</param>
    /// <returns>The subset; its options are this definition's.</returns>
    /// <remarks>
    /// The subset is closed: every reference target, collection target and many-to-many partner of its classes that is a class of this
    /// definition must be in the subset too. The application's own migrations (stream <c>app</c>), its baseline and its squash point stay
    /// with the full definition.
    /// </remarks>
    /// <exception cref="ArgumentException"><paramref name="moduleTypes"/> is empty or names a module that is not registered in this definition.</exception>
    /// <exception cref="SpoModelException">A class of the subset points at a class of this definition that the subset leaves out (SPO1128).</exception>
    public SpoModelDefinition Subset(params Type[] moduleTypes)
    {
        ArgumentNullException.ThrowIfNull(moduleTypes);
        if (moduleTypes.Length == 0)
            throw new ArgumentException("A subset needs at least one module.", nameof(moduleTypes));
        foreach (var type in moduleTypes)
        {
            ArgumentNullException.ThrowIfNull(type, nameof(moduleTypes));
            if (!Array.Exists(modules, module => module.GetType() == type))
                throw new ArgumentException($"The module '{type.FullName}' is not registered in this definition.", nameof(moduleTypes));
        }

        var chosen = modules.Where(module => moduleTypes.Contains(module.GetType())).ToArray();
        var streams = chosen.Select(static module => module.Stream).ToHashSet(StringComparer.Ordinal);
        var subset = new SpoModelDefinition(
            chosen,
            migrations.Where(m => streams.Contains(m.Stream)),
            baselines.Where(b => streams.Contains(b.Stream)),
            squashPoints.Where(p => streams.Contains(p.Key)),
            Options, storageFormats, baseObjectOptions, includesApplicationStream: false);
        RequireClosed(subset);
        return subset;
    }

    // A class of the subset may point at a class that is in no module at all (as in a full model), but not at one this definition has
    // and the subset leaves out: its table would not be in the subset's schema. A hierarchy is all or nothing (D-84, card P1.F2b.2): a subset that
    // has a root has every derived class of this definition, and one that has a derived class has its ancestors (the constructor checks those).
    private void RequireClosed(SpoModelDefinition subset)
    {
        var inSubset = subset.entities.Select(static e => e.Id).ToHashSet();
        var here = entities.ToDictionary(static e => e.Id);
        foreach (var derived in entities)
            if (derived.Hierarchy is { } hierarchy && !inSubset.Contains(derived.Id) && inSubset.Contains(hierarchy.RootId))
                throw new SpoModelException(SpoModelException.HierarchyIncomplete,
                    CoreMessages.ModelHierarchyIncomplete(here[hierarchy.RootId].ClrName, "its derived class " + derived.ClrName));
        foreach (var entity in subset.entities)
            foreach (var end in entity.Associations)
                if (!inSubset.Contains(end.TargetEntityId) && here.TryGetValue(end.TargetEntityId, out var target))
                    throw new SpoModelException(SpoModelException.SubsetNotClosed,
                        CoreMessages.ModelSubsetNotClosed(entity.ClrName, end.Name, target.ClrName));
    }

    /// <summary>Whether any persistent entity resolves to <see cref="Frelis.SPO.Abstractions.Audit.SpoAuditLevel.Changes"/> or higher (card P1.F15.1).</summary>
    internal bool HasAuditTables => Array.Exists(entities, e => Audit.AuditResolution.ResolveLevel(e, Options.AuditLevel) >= Frelis.SPO.Abstractions.Audit.SpoAuditLevel.Changes);

    /// <summary>Whether any persistent entity resolves to <see cref="Frelis.SPO.Abstractions.Audit.SpoAuditLevel.Reads"/> (card P1.F15.1).</summary>
    internal bool HasReadAuditTables => Array.Exists(entities, e => Audit.AuditResolution.ResolveLevel(e, Options.AuditLevel) >= Frelis.SPO.Abstractions.Audit.SpoAuditLevel.Reads);

    // The streams of system tables this model does not need, each at its latest version: a database that has one is not newer than the
    // application. Only streams whose tables hold nothing that has to stay guarded are listed; see GuardedStreams for the others.
    private static Dictionary<string, long> DormantStreams(SpoStorageFormats formats, bool hasType, bool hasSequence, bool hasRequests)
    {
        var dormant = new Dictionary<string, long>(StringComparer.Ordinal);
        if (!hasType)
            dormant[TypeTable.Stream] = TypeTable.Migration(formats).Version;
        if (!hasSequence)
            dormant[SequenceTable.Stream] = SequenceTable.Migration(formats).Version;
        if (!hasRequests)
            dormant[RequestTable.Stream] = RequestTable.Migration(formats).Version;
        return dormant;
    }

    // The streams whose tables must stay guarded although this model does not need them, each at its latest version and with the message
    // that names the feature. In the order a database with several of them is told about.
    private static List<SchemaHistoryGuardedStream> GuardedStreams(SpoStorageFormats formats, int maxIdentifierLength, bool tenantMode,
        bool companyMode, bool hasAudit, bool hasAuditReads, bool hasPersonalData, bool hasKeys)
    {
        var guarded = new List<SchemaHistoryGuardedStream>();
        if (!hasAudit)
            guarded.Add(new(Audit.AuditTables.Stream,
                Audit.AuditTables.Migration(formats, maxIdentifierLength, tenantMode, companyMode).Version, SpoGuardedFeature.Audit));
        if (!hasAuditReads)
            guarded.Add(new(Audit.AuditTables.ReadStream,
                Audit.AuditTables.ReadMigration(formats, maxIdentifierLength, tenantMode, companyMode).Version, SpoGuardedFeature.AuditReads));
        if (!hasPersonalData)
            guarded.Add(new(PersonalData.PersonalDataTables.Stream,
                PersonalData.PersonalDataTables.Migration(formats, maxIdentifierLength).Version, SpoGuardedFeature.PersonalData));
        if (!hasKeys)
        {
            guarded.Add(new(KeyTable.Stream, KeyTable.Migration(formats, maxIdentifierLength).Version, SpoGuardedFeature.Keys));
            guarded.Add(new(TenantKeyTable.Stream, TenantKeyTable.Migration(formats).Version, SpoGuardedFeature.Keys));
        }
        return guarded;
    }

    /// <summary>Binds the definition to a provider: the provider checks, the schema and the migration plan (D-36, D-43).</summary>
    /// <remarks>What <see cref="SpoModelBuilder.Build"/> did before the definition existed, unchanged.</remarks>
    internal SpoModel Bind(ISpoProvider provider) => Bind(provider, Options);

    /// <summary>
    /// The same definition with the middle tier's request log (card P1.F26.9); for the remote conformance fixture (card P1.F26.12a), which serves
    /// a suite's model from a test server. The fingerprint does not change: it covers the entities only.
    /// </summary>
    internal SpoModelDefinition WithRemoteRequestLog() => Options.RemoteRequestLog
        ? this
        : new(modules, migrations, baselines, squashPoints, Options with { RemoteRequestLog = true }, storageFormats, baseObjectOptions, IncludesApplicationStream);

    /// <summary>
    /// The operations of the built-in migration that creates the request log in this definition's storage formats (card P1.F26.24b): for the remote
    /// conformance fixture, which adds the served model's request log to a database a suite made by hand before the test server checks it.
    /// </summary>
    internal IReadOnlyList<SpoMigrationOperation> RequestLogOperations() => RequestTable.Migration(storageFormats).Migration.GetOperations();

    /// <summary>Binds the definition for a remote client (D-164):the same metadata and schema shape, with no provider and no database.</summary>
    internal SpoModel BindRemote() => Bind(Remote.SpoRemoteProvider.Instance, Options);

    /// <summary>Binds the definition with the settings of a data layer: its schema mode, lock wait, loading mode and per-open check (P1.F9.1b).</summary>
    internal SpoModel Bind(ISpoProvider provider, Settings options, bool tokenizeViewPrefix = false)
    {
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentNullException.ThrowIfNull(options);
        // The middle-tier client has logical registrations only. Each real provider binds its own trusted templates.
        var queryFunctions = options.QueryFunctions.Count == 0 || provider is Remote.SpoRemoteProvider
            ? SpoModel.NoQueryFunctions
            : options.QueryFunctions.ToDictionary(pair => pair.Key, pair => pair.Value.Bind(provider.Name), StringComparer.OrdinalIgnoreCase);
        var tablePrefix = options.TablePrefix;
        var namingConvention = options.NamingConvention;
        // D-86: a class whose server saving hook asks for a row lock needs a provider that can give one; a declared lock the
        // provider cannot take is an error here, at activation, never a silent no-op at the commit.
        var required = new HashSet<SpoCapability>(RequiredCapabilities);
        if (Array.Exists(entities, static entity => entity.ServerHookLock != Frelis.SPO.Abstractions.ObjectSpace.SpoLockMode.None))
            required.Add(SpoCapability.RowLocks);
        // D-33 rule 10, D-88, card P1.F10.10: a mode or a seam the provider cannot enforce is an error here, never a silent no-op.
        if (options.TenantMode || options.CompanyMode)
            required.Add(SpoCapability.TenantPolicy);
        if (options.QueryFilters.Count > 0 || Array.Exists(entities, static entity => entity.GlobalFilters.Count > 0))
            required.Add(SpoCapability.RowPolicy);
        if (options.FieldAccess.Count > 0)
            required.Add(SpoCapability.FieldPolicy);
        // D-88, P1.F10.3b-1: the migrations that switch tenant mode run in the application's stream on a provider that can switch.
        // A module's migrations take the tenant shape when they are planned (card P1.F10.15); a module's baseline cannot (its snapshot is
        // plain), and a provider that cannot switch runs no tenant migration: all refused here, before anything is opened (SPO1148).
        if (options.TenantMode
            && (baselines.Any(static b => b.Stream != ApplicationStream)
                || (provider is not Frelis.SPO.Core.Migrations.ITenantSwitchProvider
                    && (migrations.Length > 0 || baselines.Length > 0 || options.SchemaMode is SpoSchemaMode.Migrate or SpoSchemaMode.RequireCurrent))))
            throw new SpoModelException(SpoModelException.TenantModeWithMigrations, CoreMessages.ModelTenantModeWithMigrations());
        // Before the company checks, so a shared owner of files in a company model gets the file error and not a reference error (card P1.F5d.12).
        // D-90, card P1.F5d.8: what restricts an owner's rows and cannot restrict its files is refused, never silently left out.
        if (modules.OfType<Files.FilesModule>().Any())
            Files.FileOwners.CheckIsolation(entities, options.CompanyMode);
        CheckCompanyMode(options);
        // D-92, card P1.F15.1: SealLag must exceed the model's lock wait whenever audit tables exist, so an in-flight transaction cannot commit behind the sealer.
        if (HasAuditTables && options.AuditOptions.SealLagValue <= options.LockWait)
            throw new SpoModelException(SpoModelException.AuditSealLagTooShort, CoreMessages.ModelAuditSealLagTooShort(options.AuditOptions.SealLagValue, options.LockWait));
        // D-92, card P1.F15.13: tamper-evident sealing requires a tenant key provider, or an explicit NoSeals() opt-out.
        if (HasAuditTables && !options.AuditOptions.SealsDisabled && options.TenantKeyProvider is null && provider is not Remote.SpoRemoteProvider)
            throw new SpoModelException(SpoModelException.AuditSealKeysRequired, CoreMessages.ModelAuditSealKeysRequired());
        CheckSchemas(provider);
        // D-135, card P1.F20.1: a generated key the provider cannot create is an error here, never a plain column.
        if (Array.Find(entities, static entity => entity.KeyGeneratedByDatabase) is { } generated)
        {
            if (provider is not Frelis.SPO.Core.Data.IDatabaseKeyProvider keys)
                throw new SpoModelException(SpoModelException.DatabaseKeyNotSupported, CoreMessages.ModelDatabaseKeyNotSupported(generated.ClrName, provider.Name));
            if (options.TenantMode && !keys.GeneratesKeyInTenantMode)
                throw new SpoModelException(SpoModelException.DatabaseKeyInTenantMode, CoreMessages.ModelDatabaseKeyInTenantMode(generated.ClrName, provider.Name));
        }
        var compiled = CompiledModel.Build(entities, provider, required);
        // D-93, card P1.F16.3c: and no protected field without a provider of the tenants' root keys.
        // A client of a middle tier holds no keys: the server decrypts, and plain values travel (D-93).
        if (provider is not Remote.SpoRemoteProvider)
            compiled.RejectMissingTenantKeys(options.TenantKeyProvider is not null);
        CheckDeleteMarkers(compiled, provider);
        CheckLockCounters(compiled, provider);
        CheckDatabaseValues(compiled, provider);
        // A server keeps its own decimals: the scaled-integer setting changes no SQL there, only what SPO1040 asks of the model.
        var formats = Copy(storageFormats, nativeDecimals: provider is Frelis.SPO.Core.Sql.ISqlDialectProvider { Dialect.StoresScaledDecimals: false });
        var nonPersistent = BuildNonPersistent(provider, namingConvention);
        var built = SchemaBuilder.Build(compiled, out var links, namingConvention, formats, baseObjectOptions, tablePrefix, options.RequireTablePrefix, options.TenantMode,
            options.CompanyMode, options.DefaultCollation, options.Schema);
        // D-83: a link table belongs to one migration stream, so both of its end classes must come from one module.
        if (links.Count > 0)
        {
            var streamOf = new Dictionary<EntityId, string>();
            foreach (var module in modules)
                foreach (var entity in module.Entities)
                    streamOf.TryAdd(entity.Id, module.Stream);
            foreach (var link in links)
                if (streamOf.TryGetValue(link.First.Id, out var one) && streamOf.TryGetValue(link.Second.Id, out var two) && !string.Equals(one, two, StringComparison.Ordinal))
                    throw new SpoModelException(SpoModelException.LinkAcrossStreams,
                        CoreMessages.ModelLinkAcrossStreams(link.AssociationName, link.First.ClrName, link.Second.ClrName));
        }
        // MG-03: the application's stream is stamped with the hash of its snapshot (MG-02), with no application prefix in the names.
        var snapshot = StreamSnapshotBuilder.Build(ApplicationStream, compiled, namingConvention, storageFormats, baseObjectOptions, options.TenantMode, options.CompanyMode, options.Schema);
        // Streams in application order: modules as registered, the application's last (migrations.md). A subset has only its modules'
        // streams: a named data layer applies the streams of its modules, never the application's (D-113).
        var moduleStreams = modules.Select(module => module.Stream).Distinct(StringComparer.Ordinal).ToArray();
        var streams = IncludesApplicationStream
            ? moduleStreams.Append(ApplicationStream).Distinct(StringComparer.Ordinal).ToArray()
            : moduleStreams;
        // D-87: a model with a sequential property has the counter table. FrankenSPO's own stream creates it, in front of every
        // other stream, so no application migration has to. A model without one has neither the table nor the stream.
        var hasSequence = Array.Exists(entities, static entity => entity.Properties.Any(static property => property.Sequential is not null));
        IReadOnlyList<SpoMigrationRegistration> registrations = migrations;
        if (hasSequence)
        {
            // The stream name is FrankenSPO's: a module or a migration of the application that used it would meet the built-in
            // migration as a duplicate version (SPO1044).
            streams = [SequenceTable.Stream, .. streams.Where(static stream => stream != SequenceTable.Stream)];
            registrations = [SequenceTable.Migration(storageFormats), .. migrations];
        }
        // Card P1.F10.15: in tenant mode the plain migrations of a module stream are planned in the tenant shape. The application's own
        // stream writes that shape itself after its switch, and FrankenSPO's counter stream knows the mode.
        Func<string, Frelis.SPO.Core.Migrations.ModuleTenantLift?>? liftFor = options.TenantMode && built.TenantColumn is { } tenantColumn
            ? stream => moduleStreams.Contains(stream, StringComparer.Ordinal) && stream != ApplicationStream && stream != SequenceTable.Stream && stream != TypeTable.Stream
                ? new Frelis.SPO.Core.Migrations.ModuleTenantLift(tenantColumn, storageFormats.Guid.ToString(), provider.MaxIdentifierLength)
                : null
            : null;
        // D-84, card P1.F2b.3: a model with a hierarchy has the type table; FrankenSPO's own stream creates it, in front of every other stream.
        var typeRows = TypeTable.Rows(entities);
        if (typeRows.Count > 0)
        {
            streams = [TypeTable.Stream, .. streams.Where(static stream => stream != TypeTable.Stream)];
            registrations = [TypeTable.Migration(storageFormats), .. registrations];
        }
        // D-93, card P1.F16.3a: a model with a protected field (or audit sealing with a key provider) has the key table; FrankenSPO's own stream creates it, in front of every other
        // stream. Two first uses of one key meet at a savepoint, so the provider has to have them.
        var hasSecurityKeys = provider is not Remote.SpoRemoteProvider
            && options.ContextAdmission?.ConfigureSecurityKeys(options.TenantKeyProvider is not null, options.SchemaOnly) == true;
        var hasKeys = hasSecurityKeys || options.WithKeyTable || compiled.HasProtectedProperties
            || (HasAuditTables && !options.AuditOptions.SealsDisabled && options.TenantKeyProvider is not null);
        if (hasKeys)
        {
            if (!provider.Capabilities.Contains(SpoCapability.Savepoints))
                throw new SpoCapabilityMissingException(SpoCapability.Savepoints, provider.Name);
            streams = [KeyTable.Stream, .. streams.Where(static stream => stream != KeyTable.Stream)];
            registrations = [KeyTable.Migration(storageFormats, provider.MaxIdentifierLength), .. registrations];
            streams = [TenantKeyTable.Stream, .. streams.Where(static stream => stream != TenantKeyTable.Stream)];
            registrations = [TenantKeyTable.Migration(storageFormats), .. registrations];
        }
        // Card P1.F26.9: a middle-tier server's request log; FrankenSPO's own stream creates it, in front of every other stream. Only on opt-in.
        if (options.RemoteRequestLog)
        {
            streams = [RequestTable.Stream, .. streams.Where(static stream => stream != RequestTable.Stream)];
            registrations = [RequestTable.Migration(storageFormats), .. registrations];
        }
        // D-92, card P1.F15.2: audit trail tables in FrankenSPO-owned streams; only created when a persistent class resolves to Changes+ (or Reads).
        var hasAudit = HasAuditTables;
        var hasAuditReads = HasReadAuditTables;
        if (hasAudit)
        {
            streams = [Audit.AuditTables.Stream, .. streams.Where(static stream => stream != Audit.AuditTables.Stream)];
            registrations = [Audit.AuditTables.Migration(storageFormats, provider.MaxIdentifierLength, options.TenantMode, options.CompanyMode), .. registrations];
        }
        if (hasAuditReads)
        {
            streams = [Audit.AuditTables.ReadStream, .. streams.Where(static stream => stream != Audit.AuditTables.ReadStream)];
            registrations = [Audit.AuditTables.ReadMigration(storageFormats, provider.MaxIdentifierLength, options.TenantMode, options.CompanyMode), .. registrations];
        }
        // D-94, card P1.F17.2: personal data policy and subject state tables in a FrankenSPO-owned stream.
        var hasPersonalData = compiled.HasProtectedProperties || entities.Any(static e => e.IsDataSubject);
        if (hasPersonalData)
        {
            streams = [PersonalData.PersonalDataTables.Stream, .. streams.Where(static stream => stream != PersonalData.PersonalDataTables.Stream)];
            registrations = [PersonalData.PersonalDataTables.Migration(storageFormats, provider.MaxIdentifierLength), .. registrations];
        }
        var plan = MigrationPlan.Build(registrations, streams, tablePrefix, provider.MaxIdentifierLength, storageFormats.Guid, liftFor);
        var tenantSwitch = Frelis.SPO.Core.Migrations.ModuleTenantLift.WithSwitch(plan, ApplicationStream);
        // Card P1.F9.12: module streams run in company mode, written in the company shape. Two things stay refused: a company switch in a
        // module stream, and in tenant plus company mode an application switch that would also have to convert the modules' tables.
        if (options.CompanyMode)
        {
            if (plan.Migrations.Any(static m => m.Stream != ApplicationStream && m.Operations.Any(static o => o.Kind is SpoMigrationOperationKind.MarkCompanyOwned
                    or SpoMigrationOperationKind.UnmarkCompanyOwned or SpoMigrationOperationKind.EnableCompanyMode or SpoMigrationOperationKind.DisableCompanyMode)))
                throw new SpoModelException(SpoModelException.CompanyModeIncomplete, CoreMessages.ModelCompanyModeIncomplete());
            if (tenantSwitch.At is not null)
                throw new SpoModelException(SpoModelException.TenantModeWithMigrations, CoreMessages.ModelTenantModeWithMigrations());
        }
        // D-159, card P1.F10.5c-1: a company switch of a class that has rows runs on SQLite; any other provider refuses it here, before
        // anything is opened, until card P1.F10.5c-2 (SPO1159, temporary).
        if (provider is not ICompanySwitchProvider
            && plan.Migrations.Any(static m => m.Operations.Any(static o => o.Kind is SpoMigrationOperationKind.MarkCompanyOwned
                or SpoMigrationOperationKind.UnmarkCompanyOwned or SpoMigrationOperationKind.EnableCompanyMode
                or SpoMigrationOperationKind.DisableCompanyMode)))
            throw new SpoModelException(SpoModelException.CompanyModeIncomplete, CoreMessages.ModelCompanyModeIncomplete());
        // MG-07: until entities belong to streams, every stream that has migrations (and the application's) is stamped with the hash of the whole model.
        var hash = StreamSnapshotCodec.Hash(snapshot);
        var baselineModels = new List<SchemaHistoryBaseline>();
        foreach (var baseline in baselines.OrderBy(b => Array.IndexOf(streams, b.Stream)))
        {
            if (!streams.Contains(baseline.Stream, StringComparer.Ordinal))
                throw new SpoModelException(SpoModelException.MigrationUnknownStream, CoreMessages.ModelMigrationUnknownStream(baseline.Stream, baseline.Name));
            try
            {
                if (baselineModels.Any(b => b.Stream == baseline.Stream))
                    throw new FormatException();
                if (baseline.Source is { } source)
                    _ = new SqlIdentifier(source.ForeignTable, provider.MaxIdentifierLength);
                // Card P1.F10.21: a baseline in tenant or company mode is checked in that shape, with the hidden columns as the model names them.
                var (tables, snapshotHash) = BaselineSchema.Read(baseline.Snapshot, tablePrefix, () => (
                    built.TenantColumn ?? SchemaBuilder.TenantColumn(namingConvention, provider.MaxIdentifierLength),
                    built.CompanyColumn ?? SchemaBuilder.CompanyColumn(namingConvention, provider.MaxIdentifierLength),
                    storageFormats.Guid));
                baselineModels.Add(new SchemaHistoryBaseline(baseline.Stream, baseline.Version, baseline.Name, tables, snapshotHash, baseline.Source));
            }
            catch (Exception ex) when (ex is FormatException or ArgumentException)
            {
                throw new SpoModelException(SpoModelException.MigrationBaselineInvalid, CoreMessages.ModelMigrationBaselineInvalid(baseline.Name, baseline.Stream));
            }
        }
        // The stream that carries the model hash even without migrations: the application's in a full definition; in a subset, which has
        // no application stream, each of its modules' streams, so the history of a named layer still records the model it was made from.
        bool IsStamped(string stream) => IncludesApplicationStream ? stream == ApplicationStream : moduleStreams.Contains(stream, StringComparer.Ordinal);
        var squash = squashPoints.ToDictionary(static p => p.Key, static p => p.Value, StringComparer.Ordinal);
        var historyStreams = streams
            .Where(stream => IsStamped(stream) || plan.Migrations.Any(m => m.Stream == stream) || baselineModels.Any(b => b.Stream == stream))
            .Select(stream => new SchemaHistoryStream(stream,
                plan.Migrations.Where(m => m.Stream == stream).Select(m => m.Version).Concat(baselineModels.Where(b => b.Stream == stream).Select(b => b.Version)).DefaultIfEmpty(0).Max(), hash, squash.GetValueOrDefault(stream, 1))
            {
                ChecksHash = IsStamped(stream),
            })
            .ToArray();
        foreach (var (squashed, oldest) in squashPoints)
        {
            var declared = historyStreams.FirstOrDefault(s => s.Stream == squashed);
            if (declared is null || oldest > declared.LatestVersion)
                throw new InvalidOperationException($"The squash point of stream '{squashed}' is not a version of a stream with migrations.");
        }
        var typeTable = typeRows.Count > 0 ? TypeTable.Table(tablePrefix, storageFormats) : null;
        var requestTable = options.RemoteRequestLog ? RequestTable.Table(tablePrefix, storageFormats) : null;
        var keyTable = hasKeys ? KeyTable.Table(tablePrefix, storageFormats, provider.MaxIdentifierLength) : null;
        var tenantKeyTable = hasKeys ? TenantKeyTable.Table(tablePrefix, storageFormats) : null;
        var auditTable = hasAudit ? Audit.AuditTables.AuditTable(tablePrefix, storageFormats, provider.MaxIdentifierLength, options.TenantMode, options.CompanyMode) : null;
        var auditValueTable = hasAudit ? Audit.AuditTables.ValueTable(tablePrefix, storageFormats, provider.MaxIdentifierLength, options.TenantMode) : null;
        var auditSealTable = hasAudit ? Audit.AuditTables.SealTable(tablePrefix, storageFormats, provider.MaxIdentifierLength, options.TenantMode) : null;
        var auditReadTable = hasAuditReads ? Audit.AuditTables.ReadTable(tablePrefix, storageFormats, provider.MaxIdentifierLength, options.TenantMode, options.CompanyMode) : null;
        var auditReadKeyTable = hasAuditReads ? Audit.AuditTables.ReadKeyTable(tablePrefix, storageFormats, provider.MaxIdentifierLength, options.TenantMode) : null;
        var retentionPolicyTable = hasPersonalData ? PersonalData.PersonalDataTables.PolicyTable(tablePrefix, storageFormats, provider.MaxIdentifierLength) : null;
        var subjectStateTable = hasPersonalData ? PersonalData.PersonalDataTables.SubjectStateTable(tablePrefix, storageFormats) : null;
        var sequenceTable = hasSequence ? SequenceTable.Table(tablePrefix, storageFormats, built.TenantColumn, built.CompanyColumn) : null;
        // D-175: an adopted database may already hold FrankenSPO's own tables; adoption checks and stamps their streams with the baseline's.
        var builtIns = new List<SchemaHistoryBuiltIn>(10);
        if (sequenceTable is not null)
            builtIns.Add(new SchemaHistoryBuiltIn(SequenceTable.Stream, sequenceTable));
        if (typeTable is not null)
            builtIns.Add(new SchemaHistoryBuiltIn(TypeTable.Stream, typeTable));
        if (requestTable is not null)
            builtIns.Add(new SchemaHistoryBuiltIn(RequestTable.Stream, requestTable));
        if (keyTable is not null)
            builtIns.Add(new SchemaHistoryBuiltIn(KeyTable.Stream, keyTable));
        if (tenantKeyTable is not null)
            builtIns.Add(new SchemaHistoryBuiltIn(TenantKeyTable.Stream, tenantKeyTable));
        if (auditTable is not null)
        {
            builtIns.Add(new SchemaHistoryBuiltIn(Audit.AuditTables.Stream, auditTable));
            builtIns.Add(new SchemaHistoryBuiltIn(Audit.AuditTables.Stream, auditValueTable!));
            builtIns.Add(new SchemaHistoryBuiltIn(Audit.AuditTables.Stream, auditSealTable!));
        }
        if (auditReadTable is not null)
        {
            builtIns.Add(new SchemaHistoryBuiltIn(Audit.AuditTables.ReadStream, auditReadTable));
            builtIns.Add(new SchemaHistoryBuiltIn(Audit.AuditTables.ReadStream, auditReadKeyTable!));
        }
        if (retentionPolicyTable is not null)
        {
            builtIns.Add(new SchemaHistoryBuiltIn(PersonalData.PersonalDataTables.Stream, retentionPolicyTable));
            builtIns.Add(new SchemaHistoryBuiltIn(PersonalData.PersonalDataTables.Stream, subjectStateTable!));
        }
        var history = new SchemaHistory(
            HistoryTableName(provider, tablePrefix),
            historyStreams,
            options.TimeProvider.GetUtcNow(),
            typeof(SpoModelBuilder).Assembly.GetName().Version?.ToString() ?? "unknown")
        {
            // D-187: a database created from the model records the scripts as skipped; until it has, it is still a new one.
            RecordsScriptsAfterInstall = options.RunUpdateScripts && provider is not Remote.SpoRemoteProvider && UpdatePlan.Modules.Any(static m => m.Scripts.Count > 0),
            Baselines = baselineModels,
            BuiltInTables = builtIns,
            // Card P1.F10.15: with a switch in the history, a module migration replays as written (the switch converts its tables) and
            // runs its tenant shape only on a database already past the switch.
            Migrations = [.. tenantSwitch.Plan.Migrations.Select(m => tenantSwitch.At is not null && m.PlainOperations is { } plain
                ? new SchemaHistoryMigration(m.Stream, m.Version, m.Name, m.Checksum, IsAdditive(plain), plain) { TenantOperations = m.Operations }
                : new SchemaHistoryMigration(m.Stream, m.Version, m.Name, m.Checksum, IsAdditive(m.Operations), m.Operations))],
            TenantSwitch = tenantSwitch.At,
            DormantStreams = DormantStreams(storageFormats, hasType: typeTable is not null, hasSequence, hasRequests: requestTable is not null),
            GuardedStreams = GuardedStreams(storageFormats, provider.MaxIdentifierLength, options.TenantMode, options.CompanyMode, hasAudit,
                hasAuditReads, hasPersonalData, hasKeys),
        };
        var systemTables = new List<SchemaTable>(built.Tables);
        if (typeTable is not null)
            systemTables.Add(typeTable);
        if (keyTable is not null)
            systemTables.Add(keyTable);
        if (tenantKeyTable is not null)
            systemTables.Add(tenantKeyTable);
        // In front of the counter table, which SpoModel finds as the last table.
        if (requestTable is not null)
            systemTables.Add(requestTable);
        if (auditTable is not null)
        {
            systemTables.Add(auditTable);
            systemTables.Add(auditValueTable!);
            systemTables.Add(auditSealTable!);
        }
        if (auditReadTable is not null)
        {
            systemTables.Add(auditReadTable);
            systemTables.Add(auditReadKeyTable!);
        }
        if (retentionPolicyTable is not null)
        {
            systemTables.Add(retentionPolicyTable);
            systemTables.Add(subjectStateTable!);
        }
        if (sequenceTable is not null)
            systemTables.Add(sequenceTable);
        SchemaBuilder.ValidateViewNames(Views, systemTables, history.TableName,
            namingConvention, compiled.MaxIdentifierLength, tablePrefix, options.RequireTablePrefix);
        var schema = new SchemaModel(systemTables)
        {
            History = history,
            MigrationAudit = auditTable is null ? null : (auditTable, auditValueTable!, auditSealTable!, options.TimeProvider),
            TenantColumn = built.TenantColumn,
            CompanyColumn = built.CompanyColumn,
            SoftDeleteOff = built.SoftDeleteOff,
        };
        // A client orders nothing itself, and its runtime may lack the collations (browser ICU subsets): the server checks them.
        var orderingCollations = provider is Remote.SpoRemoteProvider ? Text.OrderingCollations.None : Text.CollationCheck.Check(built.Tables, provider);
        var model = new SpoModel(compiled, schema, provider, options.TimeProvider, options.SchemaMode, namingConvention, baseObjectOptions, storageFormats.DateTime, nonPersistent)
        {
            Definition = this,
            FileStorage = modules.OfType<Files.FilesModule>().FirstOrDefault()?.Storage,
            FileTablePrefix = tablePrefix,
            OrderingCollations = orderingCollations,
            MigrationPlan = tenantSwitch.Plan,
            TypeTable = typeTable,
            TypeRows = typeRows,
            UpdateTable = !UpdatePlan.IsEmpty && provider is not Remote.SpoRemoteProvider ? UpdateScriptTable.Table(tablePrefix, storageFormats) : null,
            UpdatePlan = UpdatePlan,
            RunUpdateScripts = options.RunUpdateScripts,
            ApplicationVersionSetting = options.ApplicationVersion,
            UpdateScopes = options.UpdateScopes,
            UpdateTargetKey = options.UpdateTargetKey,
            RequestTable = requestTable,
            KeyTable = keyTable,
            TenantKeyTable = tenantKeyTable,
            RetentionPolicyTable = retentionPolicyTable,
            SubjectStateTable = subjectStateTable,
            SubjectRequired = options.SubjectRequired,
            AuditLevel = options.AuditLevel,
            AuditOptions = options.AuditOptions,
            AuditTable = auditTable,
            AuditValueTable = auditValueTable,
            AuditSealTable = auditSealTable,
            AuditReadTable = auditReadTable,
            AuditReadKeyTable = auditReadKeyTable,
            TenantKeys = keyTable is not null && tenantKeyTable is not null && options.TenantKeyProvider is { } keyProvider
                ? new Frelis.SPO.Core.Protection.KeyChain(keyProvider, keyTable, tenantKeyTable, options.TimeProvider,
                    options.TenantKeyCacheTime ?? Frelis.SPO.Core.Protection.KeyChain.DefaultCacheTime,
                    options.TenantKeyCheckInterval ?? Frelis.SPO.Core.Protection.KeyChain.DefaultCheckInterval)
                : null,
            Snapshot = snapshot,
            Links = links,
            Streams = historyStreams.Select(h => h.Stream).ToArray(),
            CheckSchemaOnEveryOpen = options.CheckSchemaOnEveryOpen,
            ExplicitLoading = options.ExplicitLoading,
            TenantMode = options.TenantMode,
            CompanyMode = options.CompanyMode,
            ContextAdmission = options.ContextAdmission,
            DataLayerName = options.DataLayerName,
            QueryFilters = options.QueryFilters,
            QueryFunctions = queryFunctions,
            WriteGates = options.WriteGates,
            SystemWriteGates = options.WriteGates.Count == 0 ? Settings.NoWriteGates
                : [.. options.WriteGates.Where(gate => gate is ObjectSpace.ISpoSpaceWriteGate { CheckSystemWrites: true })],
            NonPersistentSources = options.NonPersistentSources,
            FieldAccess = options.FieldAccess,
            AuditAccess = options.AuditAccess,
            SecurityChangeSinks = options.SecurityChangeSinks,
            ServerChangeSinks = options.ServerChangeSinks,
            RawReadObservers = options.RawReadObservers,
            LockWait = options.LockWait,
            BulkAuditRowLimit = options.BulkAuditRowLimit,
            MaxPageSize = options.MaxPageSize,
            CursorKeys = options.CursorKeys ?? Frelis.SPO.Core.Query.CursorKeyRing.Process,
            StatementCacheSize = options.StatementCacheSize,
            BatchSize = options.BatchSize,
            TransientRetry = options.TransientRetry,
            StatementSpans = options.StatementSpans,
            LogsParameterValues = options.LogParameterValues,
            Trace = options.Trace is null ? null : new SpoTraceSink(options.Trace, options.LogRuntimeSqlText, options.RepeatedStatementThreshold, options.SlowStatementThreshold, options.Clock),
        };
        model.AttachQueryFunctions();
        // Card P1.F19.2: each view's definition becomes its one SELECT now, so a definition the model cannot render fails here, naming the view.
        var compiledViews = Frelis.SPO.Core.Query.ViewDefinitionCompiler.Compile(model, Views, namingConvention, baseObjectOptions, storageFormats, tablePrefix, compiled.MaxIdentifierLength, tokenizeViewPrefix);
        schema.Views = [.. compiledViews.Where(static view => !view.IsExisting)];
        schema.ExistingViews = [.. compiledViews.Where(static view => view.IsExisting)];
        // Card P1.F19.5a/5b: validate cross-stream view dependencies and record only the owned views in the stream snapshot.
        if (compiledViews.Count > 0)
            CheckViewStreams(model, compiledViews);
        if (schema.Views.Count > 0)
        {
            var viewSnapshots = schema.Views.Select(static v => new ViewSnapshot(
                v.Id.Value,
                v.UnprefixedName,
                v.DefinitionHash,
                [.. v.Table.Columns.Select(static c => new ViewColumnSnapshot(c.Name, c.StorageType.ToString()))],
                v.SourceTables,
                v.UnprefixedDependsOn)).ToArray();
            model.Snapshot = new StreamSnapshot(snapshot.Stream, snapshot.Entities, snapshot.Links)
            {
                TenantMode = snapshot.TenantMode,
                CompanyMode = snapshot.CompanyMode,
                Views = viewSnapshots,
            };
        }
        return model;
    }

    // Card P1.F19.5b: a view belongs to the migration stream of the module that declares it; reading a source from another stream requires
    // declaring that stream in ISpoModule.DependsOnStreams (SPO1392).
    private void CheckViewStreams(SpoModel model, IReadOnlyList<SchemaView> views)
    {
        var streamOf = new Dictionary<EntityId, string>();
        var depsOf = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var module in modules)
        {
            if (!depsOf.TryGetValue(module.Stream, out var deps))
                depsOf[module.Stream] = deps = new HashSet<string>(StringComparer.Ordinal);
            foreach (var dep in module.DependsOnStreams)
                if (!string.IsNullOrWhiteSpace(dep))
                    deps.Add(dep);
            foreach (var entity in module.Entities)
                streamOf.TryAdd(entity.Id, module.Stream);
            foreach (var v in module.Views)
                streamOf.TryAdd(v.Id, module.Stream);
        }
        foreach (var view in views)
        {
            if (!streamOf.TryGetValue(view.Id, out var viewStream))
                continue;
            var allowed = depsOf.GetValueOrDefault(viewStream);
            if (model.FindEntity(view.ClrName) is not { ViewSourceEntities: { } sources })
                continue;
            foreach (var src in sources)
            {
                if (streamOf.TryGetValue(src.Metadata.Id, out var srcStream)
                    && !string.Equals(viewStream, srcStream, StringComparison.Ordinal)
                    && (allowed is null || !allowed.Contains(srcStream)))
                {
                    throw new SpoModelException(SpoModelException.ViewCrossStreamWithoutDependency,
                        CoreMessages.ViewCrossStreamWithoutDependency(view.ClrName, viewStream, srcStream));
                }
            }
        }
    }

    // Card P1.F5b.4: a non-persistent class gets a table of its own that only describes its slots to the ObjectSpace: built apart from the
    // model's schema, in no snapshot, no migration and no statement, with no soft delete, no version and no tenant or company column.
    private List<ObjectSpace.EntityInfo> BuildNonPersistent(ISpoProvider provider, SpoNamingConvention namingConvention)
    {
        var infos = new List<ObjectSpace.EntityInfo>(nonPersistentEntities.Length);
        if (nonPersistentEntities.Length == 0)
            return infos;
        var options = Copy(baseObjectOptions);
        options.SoftDelete = false;
        options.SoftDeleteMarker = null;
        options.LockCounter = null;
        options.Versioning = false;
        options.ActorIds = false;
        var compiled = CompiledModel.Build(nonPersistentEntities, provider, new HashSet<SpoCapability>());
        var built = SchemaBuilder.Build(compiled, out _, namingConvention, storageFormats, options);
        var map = SchemaBuilder.TableMap.Of(compiled.Entities);
        for (var i = 0; i < compiled.Entities.Count; i++)
            infos.Add(new ObjectSpace.EntityInfo(compiled.Entities[i], ObjectSpace.RowScope.View(built.Tables[map.Own[i]]), options, namingConvention));
        return infos;
    }

    // D-157: the rules of company mode that hold before any table is built. The generator reports the first two when it sees both classes
    // (SPO0069, SPO0070); a class from another assembly, or hand-written metadata, is caught here. A target outside the model is not known.
    private void CheckCompanyMode(Settings options)
    {
        if (!options.CompanyMode)
        {
            if (Array.Find(entities, static e => e.CompanyOwned) is { } owned)
                throw new SpoModelException(SpoModelException.CompanyOwnedWithoutCompanyMode, CoreMessages.ModelCompanyOwnedWithoutCompanyMode(owned.ClrName));
            return;
        }
        var byId = new Dictionary<EntityId, EntityMetadata>();
        foreach (var entity in entities)
            byId.TryAdd(entity.Id, entity);
        foreach (var entity in entities)
        {
            foreach (var association in entity.Associations)
            {
                if (!byId.TryGetValue(association.TargetEntityId, out var target))
                    continue;
                if (association.Kind == AssociationKind.Reference && target.CompanyOwned && !entity.CompanyOwned)
                    throw new SpoModelException(SpoModelException.ReferenceToCompanyOwned,
                        CoreMessages.ModelReferenceToCompanyOwned(entity.ClrName, association.Name, target.ClrName));
                // Only the composite foreign key holds a row and its target in one company, so it cannot be left out here.
                if (association.Kind == AssociationKind.Reference && !association.HasForeignKeyConstraint && target.CompanyOwned && entity.CompanyOwned)
                    throw new SpoModelException(SpoModelException.CompanyReferenceWithoutForeignKey,
                        CoreMessages.ModelCompanyReferenceWithoutForeignKey(entity.ClrName, association.Name, target.ClrName));
                if (association.Kind == AssociationKind.Collection && association.ForeignKeyFieldNumbers.Count == 0 && target.CompanyOwned != entity.CompanyOwned)
                    throw new SpoModelException(SpoModelException.LinkAcrossCompanyOwnership,
                        CoreMessages.ModelLinkAcrossCompanyOwnership(entity.ClrName, association.Name, target.ClrName));
            }
        }
        // D-157 (5), card P1.F10.5b: migrations create company-owned tables, the application's and, since card P1.F9.12, a module's: company
        // ownership is declared on the module's classes, so its migrations carry the company shape. The application's baseline describes
        // that shape too (card P1.F10.21); a module's baseline stays refused (SPO1159, temporary; card P1.F10.18).
        if (baselines.Any(static b => b.Stream != ApplicationStream))
            throw new SpoModelException(SpoModelException.CompanyModeIncomplete, CoreMessages.ModelCompanyModeIncomplete());
    }

    // Only creating tables, adding nullable or defaulted columns and non-unique indexes: an older application keeps working (migrations.md).
    private static bool IsAdditive(IReadOnlyList<SpoMigrationOperation> operations) => operations.All(o => o.Kind is
        SpoMigrationOperationKind.CreateTable or SpoMigrationOperationKind.AddColumn or SpoMigrationOperationKind.CreateIndex);

    // <application prefix>spo_migrations: the name is fixed so tools can find it, and it is validated like any other identifier (D-60).
    private static string HistoryTableName(ISpoProvider provider, string? tablePrefix)
    {
        var name = (tablePrefix ?? string.Empty) + SchemaHistory.TableNameSuffix;
        try
        {
            _ = new SqlIdentifier(name, provider.MaxIdentifierLength);
        }
        catch (ArgumentException)
        {
            throw new SpoModelException(SpoModelException.InvalidName, CoreMessages.ModelInvalidName(name));
        }
        return name;
    }

    private static SpoStorageFormats Copy(SpoStorageFormats formats, bool nativeDecimals = false) => new()
    {
        NativeDecimals = nativeDecimals,
        Guid = formats.Guid,
        DateTimeOffset = formats.DateTimeOffset,
        DateTime = formats.DateTime,
        Enum = formats.Enum,
        Decimal = formats.Decimal,
    };

    // D-135, card P1.F20.5: a schema name is an identifier before anything else sees it, and a provider without schemas refuses the
    // model, naming the first class or migrated table that asks for one (fail closed).
    private void CheckSchemas(ISpoProvider provider)
    {
        string? asks = null;
        var modelSchema = Options.Schema;
        foreach (var entity in entities)
            if ((entity.Schema ?? modelSchema) is { } schema)
            {
                RequireSchemaName(schema, provider.MaxIdentifierLength);
                asks ??= entity.ClrName;
            }
        if (modelSchema is not null)
            RequireSchemaName(modelSchema, provider.MaxIdentifierLength);
        if (!provider.Capabilities.Contains(SpoCapability.Schemas))
        {
            asks ??= migrations.SelectMany(static m => m.Migration.GetOperations())
                .FirstOrDefault(static o => o.Schema is not null || o.ForeignKeys.Any(static k => k.ReferencedTable.Contains('.', StringComparison.Ordinal)))?.Table;
            asks ??= modelSchema;
            if (asks is not null)
                throw new SpoCapabilityMissingException(SpoCapability.Schemas, provider.Name, asks);
        }
    }

    private static void RequireSchemaName(string schema, int maxLength)
    {
        try
        {
            _ = new Sql.SqlIdentifier(schema, maxLength);
        }
        catch (ArgumentException)
        {
            throw new SpoModelException(SpoModelException.InvalidName, CoreMessages.ModelInvalidName(schema));
        }
    }

    // D-135, card P1.F20.6: a column the database fills needs a provider whose inserts leave it out (fail closed).
    private static void CheckDatabaseValues(CompiledModel compiled, ISpoProvider provider)
    {
        if (provider is not Frelis.SPO.Core.Data.IDatabaseValueProvider
            && compiled.Entities.FirstOrDefault(static e => e.Properties.Any(static p => p.DatabaseValue is not null)) is { } filled)
            throw new SpoModelException(SpoModelException.DatabaseValueNotSupported, CoreMessages.ModelDatabaseValueNotSupported(filled.ClrName, provider.Name));
    }

    // D-135, card P1.F20.3a: a marker needs a provider that reads and writes it; and an owner and what it owns by an aggregated association
    // keep their deletes in one form, because a restore finds the owned rows by the marker value or by the time of the owner, not both.
    private void CheckDeleteMarkers(CompiledModel compiled, ISpoProvider provider)
    {
        var byId = compiled.Entities.ToDictionary(static e => e.Id);
        EntityMetadata Root(EntityMetadata entity) => entity.Hierarchy is { } hierarchy ? byId[hierarchy.RootId] : entity;
        string? Marker(EntityMetadata entity) => PropertyColumns.DeleteMarkerOf(Root(entity), baseObjectOptions);
        if (compiled.Entities.FirstOrDefault(e => Marker(e) is not null) is not { } marked)
            return;
        if (provider is not Frelis.SPO.Core.Data.ILegacyColumnProvider)
            throw new SpoModelException(SpoModelException.DeleteMarkerNotSupported, CoreMessages.ModelDeleteMarkerNotSupported(marked.ClrName, provider.Name));
        foreach (var owner in compiled.Entities)
            foreach (var association in owner.Associations)
            {
                if (!association.IsAggregated || !byId.TryGetValue(association.TargetEntityId, out var owned))
                    continue;
                if (SchemaBuilder.HasSoftDelete(Root(owner), baseObjectOptions) && SchemaBuilder.HasSoftDelete(Root(owned), baseObjectOptions)
                    && (Marker(owner) is null) != (Marker(owned) is null))
                    throw new SpoModelException(SpoModelException.DeleteMarkerMixedAggregation,
                        CoreMessages.ModelDeleteMarkerMixedAggregation(owner.ClrName, association.Name, owned.ClrName));
            }
    }

    // D-135, card P1.F20.3b: a counter needs a provider that reads NULL as 0 and checks it so.
    private void CheckLockCounters(CompiledModel compiled, ISpoProvider provider)
    {
        if (provider is Frelis.SPO.Core.Data.ILegacyColumnProvider)
            return;
        var byId = compiled.Entities.ToDictionary(static e => e.Id);
        if (compiled.Entities.FirstOrDefault(e => PropertyColumns.LockCounterOf(e.Hierarchy is { } h ? byId[h.RootId] : e, baseObjectOptions) is not null) is { } counted)
            throw new SpoModelException(SpoModelException.LockCounterNotSupported, CoreMessages.ModelLockCounterNotSupported(counted.ClrName, provider.Name));
    }

    // SpoBaseObjectOptions is mutable; the definition keeps its own copy so a later change to the builder's options does not reach it.
    private static SpoBaseObjectOptions Copy(SpoBaseObjectOptions options)
    {
        var copy = new SpoBaseObjectOptions { SoftDelete = options.SoftDelete, Versioning = options.Versioning, ActorIds = options.ActorIds, SoftDeleteMarker = options.SoftDeleteMarker, LockCounter = options.LockCounter };
        if (options.KeepsSuppliedAuditTimes)
            copy.KeepSuppliedAuditTimes();
        foreach (var (column, name) in options.ColumnNames)
            copy.Column(column, name);
        return copy;
    }

    /// <summary>Whether <paramref name="other"/> was defined from the same modules, entities, views, migrations and options.</summary>
    /// <param name="other">The definition to compare with.</param>
    /// <returns>True when both have the same module types, entities and views (by ID and class name) in the same order, the same migrations
    /// and baselines (by stream, version and name), and equal options; the clock and the trace are compared by reference.</returns>
    public bool Equals(SpoModelDefinition? other)
    {
        if (other is null)
            return false;
        if (ReferenceEquals(this, other))
            return true;
        return Options == other.Options
            && IncludesApplicationStream == other.IncludesApplicationStream
            && modules.Select(static m => m.GetType()).SequenceEqual(other.modules.Select(static m => m.GetType()))
            && entities.Select(static e => (e.Id, e.ClrName)).SequenceEqual(other.entities.Select(static e => (e.Id, e.ClrName)))
            && Views.Select(static v => (v.Id, v.ClrName)).SequenceEqual(other.Views.Select(static v => (v.Id, v.ClrName)))
            && migrations.Select(MigrationKey).SequenceEqual(other.migrations.Select(MigrationKey))
            && baselines.Select(BaselineKey).SequenceEqual(other.baselines.Select(BaselineKey))
            && squashPoints.SequenceEqual(other.squashPoints)
            && FormatsKey(storageFormats) == FormatsKey(other.storageFormats)
            && BaseObjectEquals(baseObjectOptions, other.baseObjectOptions);
    }

    /// <inheritdoc />
    public override bool Equals(object? obj) => Equals(obj as SpoModelDefinition);

    /// <inheritdoc />
    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Options);
        foreach (var entity in entities)
            hash.Add(entity.Id);
        foreach (var view in Views)
            hash.Add(view.Id);
        hash.Add(migrations.Length);
        return hash.ToHashCode();
    }

    private static (string, long, string, bool, string?, Type) MigrationKey(SpoMigrationRegistration m) =>
        (m.Stream, m.Version, m.Name, m.AllowDataLoss, m.After, m.Migration.GetType());

    private static (string, long, string, string, SpoAdoptionSource?) BaselineKey(SpoBaselineRegistration b) =>
        (b.Stream, b.Version, b.Name, b.Snapshot, b.Source);

    private static (SpoGuidFormat, SpoDateTimeOffsetFormat, SpoDateTimeFormat, SpoEnumFormat, SpoDecimalFormat) FormatsKey(SpoStorageFormats f) =>
        (f.Guid, f.DateTimeOffset, f.DateTime, f.Enum, f.Decimal);

    private static bool BaseObjectEquals(SpoBaseObjectOptions a, SpoBaseObjectOptions b) =>
        a.SoftDelete == b.SoftDelete && a.Versioning == b.Versioning && a.ActorIds == b.ActorIds && a.KeepsSuppliedAuditTimes == b.KeepsSuppliedAuditTimes
        && a.ColumnNames.Count == b.ColumnNames.Count
        && a.ColumnNames.All(p => b.ColumnNames.TryGetValue(p.Key, out var name) && name == p.Value);
}
