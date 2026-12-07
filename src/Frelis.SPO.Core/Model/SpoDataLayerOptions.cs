using Frelis.SPO.Abstractions.Availability;
using Frelis.SPO.Core.Sql;
using Frelis.SPO.Abstractions.ObjectSpace;
using Frelis.SPO.Abstractions.Providers;
using Frelis.SPO.Abstractions.Schema;

namespace Frelis.SPO.Core.Model;

/// <summary>How a data layer applies the rules of its model definition: schema mode, lock wait, loading and checks (D-85, D-113).</summary>
/// <remarks>
/// Experimental (D-64). A data layer owns enforcement, never columns: an option that adds or shapes columns belongs to the definition
/// (<see cref="SpoModelBuilder"/>). A value left null takes the definition's setting.
/// With the <c>Default(definition, configure)</c> and <c>Add(name, definition, configure)</c> forms the options also choose the
/// layer's provider, exactly once: with a <c>UseProvider</c> overload or a provider package's extension (<c>UseSqlite</c>,
/// <c>UsePostgreSql</c>, <c>UseSqlServer</c>; card P1.F9.2).
/// </remarks>
public sealed class SpoDataLayerOptions
{
    /// <summary>How an existing database is treated when the layer activates; null takes the definition's mode.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is not a defined mode.</exception>
    public SpoSchemaMode? SchemaMode
    {
        get;
        set
        {
            if (value is { } mode && !Enum.IsDefined(mode))
                throw new ArgumentOutOfRangeException(nameof(value));
            field = value;
        }
    }

    /// <summary>How long a transaction waits for a lock another connection holds (D-86); null takes the definition's wait.</summary>
    /// <exception cref="ArgumentException">The wait is infinite, negative or longer than <see cref="int.MaxValue"/> milliseconds.</exception>
    public TimeSpan? LockWait
    {
        get;
        set
        {
            if (value is { } wait)
                SpoTransactionOptions.ThrowIfUnbounded(wait, nameof(value));
            field = value;
        }
    }

    /// <summary>
    /// The most rows one <c>ExecuteUpdate</c> or <c>ExecuteDelete</c> may change (D-137, card P1.F22.3); null takes the default of 10 000. A call
    /// that changes more rows is rolled back with <c>SPO1178</c>, which names how many rows matched; the application narrows the call or raises the limit on purpose.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The limit is less than 1.</exception>
    public int? BulkAuditRowLimit
    {
        get;
        set
        {
            if (value is < 1)
                throw new ArgumentOutOfRangeException(nameof(value));
            field = value;
        }
    }

    /// <summary>
    /// How many statement shapes the layer keeps in its statement cache, per partition (D-118, card P1.F6b.1); null takes the default of
    /// 1 024 and 0 switches the cache off. The cache holds the SQL text of get-by-key and simple filters by shape, never a value; it is
    /// cleared by a migration run.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The size is negative.</exception>
    public int? StatementCacheSize
    {
        get;
        set
        {
            if (value is < 0)
                throw new ArgumentOutOfRangeException(nameof(value));
            field = value;
        }
    }

    /// <summary>
    /// The most rows of one entity a commit sends in one multi-row <c>INSERT</c> (card P1.F6.9); null takes the provider's default (100 on
    /// PostgreSQL and SQL Server; 1 on SQLite, where there is no round trip to save) and 1 writes row by row, as before. The commit sends a run of new rows of one entity in statements of 1, 2, 4, 8, 16, 32, 64 or 100 rows (never
    /// more than this size), capped by the provider's parameter limit, so the number of statement texts stays small.
    /// </summary>
    /// <remarks>
    /// The rows, versions, numbers and audit entries of a commit are the same for every size; only the number of statements differs.
    /// Applies to classes that are stored in one table without a company column; other classes are written row by row.
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">The size is less than 1.</exception>
    public int? BatchSize
    {
        get;
        set
        {
            if (value is < 1)
                throw new ArgumentOutOfRangeException(nameof(value));
            field = value;
        }
    }

    /// <summary>The retry of whole reads and whole commits after a transient error; null is off (card P1.F23.6).</summary>
    internal Frelis.SPO.Core.ObjectSpace.TransientRetryPolicy? TransientRetry { get; private set; }

    /// <summary>
    /// Switches on the retry of a whole read and of a whole commit that failed with a transient error (card P1.F23.6); off by default.
    /// </summary>
    /// <param name="maxRetries">How often one call is tried again after the first attempt; 1 or more.</param>
    /// <param name="baseDelay">The first pause; later pauses double, with jitter, up to 5 seconds. Default 200 ms.</param>
    /// <returns>These options.</returns>
    /// <remarks>
    /// A read is tried again when the error came before a row reached the caller. A commit outside a transaction block is tried again only when
    /// it is certain that nothing was committed; a commit of unknown outcome stays <c>SPO1014</c>. Nothing is tried again inside
    /// <c>ExecuteInTransaction</c>, on a connection or transaction of the application, for bulk calls, for raw writes or after a cancel.
    /// The per-call timeout covers all attempts together.
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">The count is less than 1 or the delay is negative.</exception>
    public SpoDataLayerOptions RetryOnTransientError(int maxRetries = 3, TimeSpan? baseDelay = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxRetries, 1);
        if (baseDelay is { } d && d < TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(baseDelay));
        TransientRetry = new Frelis.SPO.Core.ObjectSpace.TransientRetryPolicy(maxRetries, baseDelay ?? Frelis.SPO.Core.ObjectSpace.TransientRetryPolicy.DefaultBaseDelay);
        return this;
    }

    /// <summary>
    /// How often one ObjectSpace of the layer may run the same reading statement before the trace warns about it, once (card P1.F5e.3,
    /// <see cref="Diagnostics.SpoTraceEvent.RepeatedStatement"/>); null takes the definition's (10 by default), 0 switches the warning off.
    /// </summary>
    /// <remarks>
    /// A loop that loads related objects or delayed values one at a time runs one statement text again and again; the warning names the entity, the
    /// association or delayed property when it is known, the count and the statement text without values. It is a warning only: it never fails or slows
    /// a call, and without a trace nothing is counted. Experimental (D-64).
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">The threshold is less than 0.</exception>
    public int? RepeatedStatementThreshold
    {
        get;
        set
        {
            if (value is < 0)
                throw new ArgumentOutOfRangeException(nameof(value));
            field = value;
        }
    }

    /// <summary>
    /// Whether each statement of the layer gets its own span under the operation's span (card P1.F23.2); null takes the definition's (<see cref="Diagnostics.SpoStatementSpans.Auto"/>
    /// by default: on for SQLite, off for PostgreSQL and SQL Server, whose drivers emit their own).
    /// </summary>
    /// <remarks>Experimental (D-64). Same as <c>SpoModelBuilder.UseStatementSpans</c>. Operation spans are not affected. See <see cref="Diagnostics.SpoActivities"/>.</remarks>
    public Diagnostics.SpoStatementSpans? StatementSpans
    {
        get;
        set
        {
            if (value is { } mode && !Enum.IsDefined(mode))
                throw new ArgumentOutOfRangeException(nameof(value));
            field = value;
        }
    }

    /// <summary>
    /// How long a statement of the layer may take before the trace warns about it (card P1.F23.3, <see cref="Diagnostics.SpoTraceEvent.SlowStatement"/>); null takes the
    /// definition's (1 second by default), <see cref="TimeSpan.Zero"/> switches the warning off.
    /// </summary>
    /// <remarks>
    /// A slow statement is warned about once, and then at every tenth run of the same statement text, so one bad query cannot flood the log. The warning names the
    /// duration, the operation, the entity and the SQL text without values; the text of a raw <c>string</c> statement is withheld unless <see cref="LogRuntimeSqlText"/> is
    /// on. Without a trace nothing is timed. Experimental (D-64).
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">The threshold is less than zero.</exception>
    public TimeSpan? SlowStatementThreshold
    {
        get;
        set
        {
            if (value is { } limit && limit < TimeSpan.Zero)
                throw new ArgumentOutOfRangeException(nameof(value));
            field = value;
        }
    }

    /// <summary>The largest page size <c>ToPage</c> and <c>ToPageAfter</c> accept in the layer's ObjectSpaces; null takes the definition's (1000 by default). Configuration key <c>Spo:MaxPageSize</c>.</summary>
    /// <remarks>Experimental (D-64). Same as <c>SpoModelBuilder.UseMaxPageSize</c>.</remarks>
    /// <exception cref="ArgumentOutOfRangeException">The size is less than 1.</exception>
    public int? MaxPageSize
    {
        get;
        set
        {
            if (value is < 1)
                throw new ArgumentOutOfRangeException(nameof(value));
            field = value;
        }
    }

    // The ring of the layer's cursor keys (card P1.F18.10); null takes the definition's.
    internal Frelis.SPO.Core.Query.CursorKeyRing? CursorKeys { get; private set; }

    /// <summary>Sets the keys that sign the cursors of <c>ToPageAfter</c> for the layer; the first signs, every one verifies, so keys can be rotated. Configuration key <c>Spo:Cursor:Keys</c> (a list of base64 keys).</summary>
    /// <param name="keys">One to 8 secrets of 32 to 1 024 bytes each, no two the same; copied. Keep them as secret as a password.</param>
    /// <remarks>Experimental (D-64). Same rules as <c>SpoModelBuilder.UseCursorKeys</c>; the message of a refusal never shows a key.</remarks>
    /// <exception cref="ArgumentNullException"><paramref name="keys"/> is null.</exception>
    /// <exception cref="ArgumentException">There are no keys, more than 8, a key shorter than 32 or longer than 1 024 bytes, or two equal keys.</exception>
    public void UseCursorKeys(IEnumerable<ReadOnlyMemory<byte>> keys)
    {
        ArgumentNullException.ThrowIfNull(keys);
        CursorKeys = Frelis.SPO.Core.Query.CursorKeyRing.TryCreate(keys) ?? throw new ArgumentException(Frelis.SPO.Core.Resources.CoreMessages.CursorKeysInvalid, nameof(keys));
    }

    // Card P1.F26.24b: the remote conformance fixture's test server signs with the ring of the suite's model, so the suite's key checks see the
    // server's signatures (the model's ring may be the per-process one, whose secret is never read out).
    internal void UseCursorKeyRing(Frelis.SPO.Core.Query.CursorKeyRing ring) => CursorKeys = ring;

    // Card P1.F16.3c: the provider of tenant root keys and its cache settings; null without UseTenantKeys.
    internal ISpoTenantKeyProvider? TenantKeyProvider { get; private set; }

    internal TimeSpan? TenantKeyCacheTime { get; private set; }

    internal TimeSpan? TenantKeyCheckInterval { get; private set; }

    /// <summary>Sets where the layer gets the root keys of its tenants, which protect fields marked <c>[SpoGdpr]</c> or <c>[SpoPrivacy]</c> (D-93, card P1.F16.3c). Configuration key <c>Keys</c> (hosting package).</summary>
    /// <param name="provider">The provider: <c>SpoTenantKeys.FromConfiguration</c>, <c>SpoTenantKeys.StoredInDatabase</c>, or the application's own.</param>
    /// <param name="cacheTime">How long an unwrapped key stays in memory; null takes 5 minutes. Keys are zeroed when they leave the cache.</param>
    /// <param name="checkInterval">How often at most a cache hit compares the tenant's key version in the database, so that a key destroyed through another instance is dropped; null takes 10 seconds. Zero compares at every use.</param>
    /// <remarks>
    /// Experimental (D-64). A model with a protected field and no provider on the layer is refused at activation (SPO1333). <b>A lost root key means lost data.</b>
    /// Cloud key services come as separate packages (D-102).
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="provider"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="cacheTime"/> is not between one second and one day, or <paramref name="checkInterval"/> is negative or longer than a day.</exception>
    public void UseTenantKeys(ISpoTenantKeyProvider provider, TimeSpan? cacheTime = null, TimeSpan? checkInterval = null)
    {
        ArgumentNullException.ThrowIfNull(provider);
        if (cacheTime is { } time && (time < TimeSpan.FromSeconds(1) || time > TimeSpan.FromDays(1)))
            throw new ArgumentOutOfRangeException(nameof(cacheTime));
        if (checkInterval is { } interval && (interval < TimeSpan.Zero || interval > TimeSpan.FromDays(1)))
            throw new ArgumentOutOfRangeException(nameof(checkInterval));
        TenantKeyProvider = provider;
        TenantKeyCacheTime = cacheTime;
        TenantKeyCheckInterval = checkInterval;
    }

    /// <summary>True turns lazy loading off for the layer's ObjectSpaces (D-83); null takes the definition's loading mode.</summary>
    /// <remarks>An ObjectSpace may override it again with <see cref="SpoObjectSpaceOptions.ExplicitLoading"/>.</remarks>
    public bool? ExplicitLoading { get; set; }

    /// <summary>True checks the schema at every open of an ObjectSpace, not only at activation (D-122); null takes the definition's setting.</summary>
    public bool? CheckSchemaOnEveryOpen { get; set; }

    /// <summary>False skips the update scripts and seeders in <c>Migrate</c> for this layer (D-187, a debugging session); null takes the definition's setting, which is on.</summary>
    public bool? RunUpdateScripts { get; set; }

    /// <summary>The application version written into the run record of update scripts (D-187); null takes the definition's, then the entry assembly's version.</summary>
    public string? ApplicationVersion { get; set; }

    /// <summary>The tenants or companies update scripts run for (D-187); set with <see cref="UseUpdateScopes"/>.</summary>
    public Func<string?, IReadOnlyList<Frelis.SPO.Abstractions.Updates.SpoUpdateUnit>>? UpdateScopes { get; private set; }

    /// <summary>Tells the update which tenants or companies exist in a database of this layer (D-187); see <c>SpoModelBuilder.UseUpdateScopes</c>.</summary>
    /// <param name="scopes">Called with the layer's target key (null for a fixed layer); returns the units.</param>
    /// <returns>These options, for chaining.</returns>
    public SpoDataLayerOptions UseUpdateScopes(Func<string?, IReadOnlyList<Frelis.SPO.Abstractions.Updates.SpoUpdateUnit>> scopes)
    {
        ArgumentNullException.ThrowIfNull(scopes);
        UpdateScopes = scopes;
        return this;
    }

    /// <summary>
    /// The most databases a layer resolved at run time keeps activated at once (card P1.F10.13); 256 by default. Ignored by a fixed layer.
    /// </summary>
    /// <remarks>
    /// When a new target key would pass the limit, the least recently used target without an open ObjectSpace is closed and disposed
    /// (the providers and connection sources the layer created, never the application's); a key seen again is activated again. When
    /// every active target has an open ObjectSpace, the new key is refused with <c>SPO1174</c>.
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">The value is less than 1.</exception>
    public int MaxResolvedLayers
    {
        get;
        set
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 1);
            field = value;
        }
    } = 256;

    /// <summary>Whether <c>CreateSystemObjectSpace</c> may create a system ObjectSpace on this layer; false by default (D-166, card P1.F10.20).</summary>
    /// <remarks>
    /// A system ObjectSpace reads across the tenant and company scope, so a host opts in per layer (fail closed). False makes it the typed
    /// error SPO1131. Breaking change of 0.1.0-alpha.4: the default was true before; set it to true on a layer that creates system
    /// ObjectSpaces. See <see cref="UseSystemObjectSpaceSink"/> to be told of each creation.
    /// </remarks>
    public bool AllowSystemObjectSpace { get; set; }

    /// <summary>How the layer's database is checked and watched (D-185, card P1.F9.6): interval, retry delays, timeout, on or off, clock.</summary>
    /// <remarks>Experimental (D-64). It matters for a layer on PostgreSQL or SQL Server only; SQLite is never watched. Read when the layer is created.</remarks>
    public SpoAvailabilityOptions Availability { get; } = new();

    /// <summary>
    /// Adds a sink that is told each time a system ObjectSpace is created on this layer (D-166, card P1.F10.20): the layer name, the kind
    /// of scope and the cleaned reason, never an id or a value. See <see cref="ISpoSystemObjectSpaceSink"/>.
    /// </summary>
    /// <param name="sink">The sink.</param>
    /// <returns>These options, for chaining.</returns>
    /// <remarks>It is told only of a creation that succeeded, never of a refusal. A sink that throws fails the creation and the new ObjectSpace is disposed.</remarks>
    public SpoDataLayerOptions UseSystemObjectSpaceSink(ISpoSystemObjectSpaceSink sink)
    {
        ArgumentNullException.ThrowIfNull(sink);
        systemObjectSpaceSinks.Add(sink);
        return this;
    }

    private readonly List<ISpoSystemObjectSpaceSink> systemObjectSpaceSinks = [];

    internal IReadOnlyList<ISpoSystemObjectSpaceSink> SystemObjectSpaceSinks => systemObjectSpaceSinks;

    /// <summary>
    /// Adds a query filter (the query-filter seam, D-88, card P1.F10.7): every statement of the layer's ObjectSpaces on an entity's rows
    /// is restricted to the rows the filter lets through. Several filters are ANDed.
    /// </summary>
    /// <param name="filter">The filter; it is asked once per ObjectSpace, entity type and operation, and a null answer adds nothing.</param>
    /// <returns>These options, for chaining.</returns>
    /// <remarks>
    /// The filter joins the one filter pipeline behind the tenant and company scope, so it covers queries, counts and aggregates,
    /// reads by key, loads of related rows, reloads, row locks, updates and deletes. See <see cref="ISpoQueryFilter"/> for what it does
    /// not filter. A filter is rendered to SQL with parameters, never evaluated in memory.
    /// </remarks>
    public SpoDataLayerOptions UseQueryFilter(ISpoQueryFilter filter)
    {
        ArgumentNullException.ThrowIfNull(filter);
        queryFilters.Add(filter);
        return this;
    }

    private readonly List<ISpoQueryFilter> queryFilters = [];

    /// <summary>The query filters added with <see cref="UseQueryFilter"/>, in order.</summary>
    internal IReadOnlyList<ISpoQueryFilter> QueryFilters => queryFilters;

    /// <summary>
    /// Adds a write gate (D-88, card P1.F10.8): every commit of the layer's ObjectSpaces asks it once per object it inserts, updates,
    /// deletes, restores or purges. Several gates all have to allow.
    /// </summary>
    /// <param name="gate">The gate; it sees each change with its original and its new values.</param>
    /// <returns>These options, for chaining.</returns>
    /// <remarks>
    /// The gates run inside the commit's transaction, after the sequential numbers and <c>OnSavingServer</c> and before the first
    /// statement; a denial is <c>SpoAccessDeniedException</c> (<c>SPO1168</c>) and rolls the commit back. See <see cref="ISpoWriteGate"/>.
    /// A system ObjectSpace does not ask them.
    /// </remarks>
    public SpoDataLayerOptions UseWriteGate(ISpoWriteGate gate)
    {
        ArgumentNullException.ThrowIfNull(gate);
        writeGates.Add(gate);
        return this;
    }

    private readonly List<ISpoWriteGate> writeGates = [];

    /// <summary>The write gates added with <see cref="UseWriteGate"/>, in order.</summary>
    internal IReadOnlyList<ISpoWriteGate> WriteGates => writeGates;

    /// <summary>
    /// Adds a security-change sink (card P1.F10.10): it is told after every commit of the layer's ObjectSpaces that changed rows of a type
    /// marked <c>[SpoSecurityRelevant]</c>. See <see cref="ISpoSecurityChangeSink"/>.
    /// </summary>
    /// <param name="sink">The sink.</param>
    /// <returns>These options, for chaining.</returns>
    public SpoDataLayerOptions UseSecurityChangeSink(ISpoSecurityChangeSink sink)
    {
        ArgumentNullException.ThrowIfNull(sink);
        securityChangeSinks.Add(sink);
        return this;
    }

    private readonly List<ISpoSecurityChangeSink> securityChangeSinks = [];

    /// <summary>
    /// Adds a server-change sink (D-80, card P1.F11.2a): it receives, after every commit of the layer's ObjectSpaces that changed
    /// something, the values the server side of the commit set. Without one nothing is captured. See <see cref="ISpoServerChangeSink"/>.
    /// </summary>
    /// <param name="sink">The sink.</param>
    /// <returns>These options, for chaining.</returns>
    public SpoDataLayerOptions UseServerChangeSink(ISpoServerChangeSink sink)
    {
        ArgumentNullException.ThrowIfNull(sink);
        serverChangeSinks.Add(sink);
        return this;
    }

    private readonly List<ISpoServerChangeSink> serverChangeSinks = [];

    /// <summary>The sinks added with <see cref="UseServerChangeSink"/>, in order.</summary>
    internal IReadOnlyList<ISpoServerChangeSink> ServerChangeSinks => serverChangeSinks;

    private readonly List<IRawReadObserver> rawReadObservers = [];

    /// <summary>Adds an observer of raw SQL reads (card P1.F21.3a); internal until the audit step needs it outside the repository.</summary>
    internal SpoDataLayerOptions UseRawReadObserver(IRawReadObserver observer)
    {
        ArgumentNullException.ThrowIfNull(observer);
        rawReadObservers.Add(observer);
        return this;
    }

    internal IReadOnlyList<IRawReadObserver> RawReadObservers => rawReadObservers;

    /// <summary>The sinks added with <see cref="UseSecurityChangeSink"/>, in order.</summary>
    internal IReadOnlyList<ISpoSecurityChangeSink> SecurityChangeSinks => securityChangeSinks;

    /// <summary>
    /// Adds a field access (D-88, card P1.F10.9): the layer's ObjectSpaces ask it per entity type, field and operation (read or write)
    /// and keep the answers per type. With several, every one has to grant.
    /// </summary>
    /// <param name="access">The field access.</param>
    /// <returns>These options, for chaining.</returns>
    /// <remarks>
    /// A field not granted for read is left out of every select list and its property throws <c>SpoFieldNotGrantedException</c>
    /// (<c>SPO1169</c>); a query over it is refused before it runs. A commit that writes a field not granted for write fails with
    /// <c>SpoAccessDeniedException</c> (<c>SPO1168</c>) before any statement. See <see cref="ISpoFieldAccess"/>. A system ObjectSpace does
    /// not ask it.
    /// </remarks>
    public SpoDataLayerOptions UseFieldAccess(ISpoFieldAccess access)
    {
        ArgumentNullException.ThrowIfNull(access);
        fieldAccess.Add(access);
        return this;
    }

    private readonly List<ISpoFieldAccess> fieldAccess = [];

    /// <summary>The field accesses added with <see cref="UseFieldAccess"/>, in order.</summary>
    internal IReadOnlyList<ISpoFieldAccess> FieldAccess => fieldAccess;

    /// <summary>
    /// Registers the audit permission check for this data layer (D-92, card P1.F15.6): controls impersonation (<c>WithOnBehalf</c>),
    /// audit reading, and audit decryption. Without one, non-system callers fail closed.
    /// </summary>
    /// <param name="access">The audit access implementation.</param>
    /// <returns>These options, for chaining.</returns>
    public SpoDataLayerOptions UseAuditAccess(Frelis.SPO.Abstractions.Audit.ISpoAuditAccess access)
    {
        ArgumentNullException.ThrowIfNull(access);
        AuditAccess = access;
        return this;
    }

    internal Frelis.SPO.Abstractions.Audit.ISpoAuditAccess? AuditAccess { get; private set; }

    /// <summary>Chooses the layer's provider by key, from the factories the provider packages registered (<see cref="SpoProviderRegistry"/>).</summary>
    /// <param name="key">The provider key, for example <c>sqlite</c>.</param>
    /// <param name="settings">The connection string and the provider's options.</param>
    /// <returns>These options, for chaining.</returns>
    /// <remarks>The key is looked up when the factory of ObjectSpaces is created; an unknown key is SPO1133. The provider belongs to the layer and is disposed with the factory.</remarks>
    public SpoDataLayerOptions UseProvider(string key, SpoProviderSettings settings)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(settings);
        return Choose(new ProviderChoice(null, null, key, null, settings, Owned: true));
    }

    /// <summary>Chooses the layer's provider through a factory; works without the generated registration.</summary>
    /// <param name="factory">The provider factory.</param>
    /// <param name="settings">The connection string and the provider's options.</param>
    /// <returns>These options, for chaining.</returns>
    /// <remarks>The provider the factory creates belongs to the layer and is disposed with the factory of ObjectSpaces.</remarks>
    public SpoDataLayerOptions UseProvider(ISpoProviderFactory factory, SpoProviderSettings settings)
    {
        ArgumentNullException.ThrowIfNull(factory);
        ArgumentNullException.ThrowIfNull(settings);
        return Choose(new ProviderChoice(null, null, null, factory, settings, Owned: true));
    }

    /// <summary>Chooses a provider the application created; the provider packages' <c>Use…</c> extensions call it.</summary>
    /// <param name="provider">The provider; it stays owned by the application and is never disposed with the factory (D-59).</param>
    /// <param name="connectionString">The connection string, or null for a provider that owns its connection source. It never appears in a FrankenSPO message.</param>
    /// <returns>These options, for chaining.</returns>
    public SpoDataLayerOptions UseProvider(ISpoProvider provider, string? connectionString)
    {
        ArgumentNullException.ThrowIfNull(provider);
        return Choose(new ProviderChoice(provider, null, null, null, connectionString is null ? null : SpoProviderSettings.FromConnectionString(connectionString), Owned: false));
    }

    // A provider a provider package makes for the layer, for example from a connection string. It is made when the factory of
    // ObjectSpaces is created, only for the one choice that stands, and the layer releases what it made (D-59).
    internal SpoDataLayerOptions UseOwnedProvider(Func<ISpoProvider> make, string? connectionString)
    {
        ArgumentNullException.ThrowIfNull(make);
        return Choose(new ProviderChoice(null, make, null, null, connectionString is null ? null : SpoProviderSettings.FromConnectionString(connectionString), Owned: true));
    }

    // A copy for one factory (P1.F9.3a): the hosting registration keeps its options, and every factory built from it starts from them.
    internal SpoDataLayerOptions Copy()
    {
        var copy = new SpoDataLayerOptions
        {
            SchemaMode = SchemaMode,
            LockWait = LockWait,
            BulkAuditRowLimit = BulkAuditRowLimit,
            StatementCacheSize = StatementCacheSize,
            BatchSize = BatchSize,
            TransientRetry = TransientRetry,
            RepeatedStatementThreshold = RepeatedStatementThreshold,
            StatementSpans = StatementSpans,
            SlowStatementThreshold = SlowStatementThreshold,
            ExplicitLoading = ExplicitLoading,
            MaxPageSize = MaxPageSize,
            CursorKeys = CursorKeys,
            CheckSchemaOnEveryOpen = CheckSchemaOnEveryOpen,
            RunUpdateScripts = RunUpdateScripts,
            ApplicationVersion = ApplicationVersion,
            UpdateScopes = UpdateScopes,
            AllowSystemObjectSpace = AllowSystemObjectSpace,
            MaxResolvedLayers = MaxResolvedLayers,
            Provider = Provider,
            Choices = Choices,
            Trace = Trace,
            LogsRuntimeSqlText = LogsRuntimeSqlText,
            LogsParameterValues = LogsParameterValues,
            TenantKeyProvider = TenantKeyProvider,
            TenantKeyCacheTime = TenantKeyCacheTime,
            TenantKeyCheckInterval = TenantKeyCheckInterval,
        };
        copy.Availability.CheckInterval = Availability.CheckInterval;
        copy.Availability.CheckTimeout = Availability.CheckTimeout;
        copy.Availability.RetryDelays = Availability.RetryDelays;
        copy.Availability.Enabled = Availability.Enabled;
        copy.Availability.TimeProvider = Availability.TimeProvider;
        copy.queryFilters.AddRange(queryFilters);
        copy.writeGates.AddRange(writeGates);
        copy.rawReadObservers.AddRange(rawReadObservers);
        copy.fieldAccess.AddRange(fieldAccess);
        copy.systemObjectSpaceSinks.AddRange(systemObjectSpaceSinks);
        return copy;
    }

    /// <summary>
    /// Lets the trace show the text of a raw SQL statement that was given as a <c>string</c> (card P1.F23.1). Off by default.
    /// </summary>
    /// <returns>These options, for chaining.</returns>
    /// <remarks>
    /// The text of a <c>string</c> statement was built by the application at run time and may hold values, so without this switch the
    /// trace, and with it every logger line, shows only the statement's hash and length. The literal text of an interpolated statement
    /// is always shown: its values are parameters. This does not show parameter values.
    /// </remarks>
    public SpoDataLayerOptions LogRuntimeSqlText()
    {
        LogsRuntimeSqlText = true;
        return this;
    }

    internal bool LogsRuntimeSqlText { get; private set; }

    /// <summary>
    /// Shows parameter values in command events, on statement spans (<c>db.query.parameter.&lt;name&gt;</c>) and from
    /// <c>ToSqlString(includeValues: true)</c> (card P1.F23.4, D-190). Off by default; switching it on logs one warning
    /// (<see cref="Diagnostics.SpoTraceEvent.ParameterValuesLogged"/>) at the layer's first connection.
    /// </summary>
    /// <returns>These options, for chaining.</returns>
    /// <remarks>
    /// <para>
    /// Redaction is decided per statement and fails closed: if any class the statement touches has a protected (personal or confidential)
    /// field, a field excluded or masked in the audit, or is security relevant, or the statement touches a table of FrankenSPO's own (keys, audit
    /// and the like), every string and binary value of it shows as <c>&lt;redacted&gt;</c>. In every statement binary values are redacted,
    /// numbers, booleans, <c>Guid</c>, dates and enums are shown, and a string longer than 256 characters is cut. A value of raw SQL is redacted
    /// unless it is wrapped in <c>SpoSql.Loggable</c>.
    /// </para>
    /// <para>
    /// Numbers, dates and <c>Guid</c>s are shown even for a sensitive class, and the strings of a class with nothing sensitive are shown as they
    /// are, so treat the logs of such a layer as holding data. Meant for finding a fault, not for normal operation. Experimental (D-64).
    /// </para>
    /// </remarks>
    public SpoDataLayerOptions LogParameterValues()
    {
        LogsParameterValues = true;
        return this;
    }

    internal bool LogsParameterValues { get; private set; }

    // The layer's trace in place of the definition's (P1.F9.3b: the hosting logger bridge, which forwards to the definition's trace too).
    internal Diagnostics.ISpoTrace? Trace { get; set; }

    private SpoDataLayerOptions Choose(ProviderChoice choice)
    {
        Choices++;
        Provider = choice;
        return this;
    }

    /// <summary>The last provider chosen; null when none was.</summary>
    internal ProviderChoice? Provider { get; private set; }

    /// <summary>How many times a provider was chosen: exactly one is valid.</summary>
    internal int Choices { get; private set; }

    /// <summary>One way of choosing a provider: a ready one, one a provider package makes, a key, or a factory with settings.</summary>
    internal sealed record ProviderChoice(ISpoProvider? Ready, Func<ISpoProvider>? Make, string? Key, ISpoProviderFactory? Factory, SpoProviderSettings? Settings, bool Owned);
}
